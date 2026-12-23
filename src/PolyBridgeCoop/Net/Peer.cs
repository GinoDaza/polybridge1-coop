using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace PolyBridgeCoop.Net
{
    public enum PeerEventKind
    {
        Connected,
        Disconnected,
        Message,
        Error
    }

    public sealed class PeerEvent
    {
        public PeerEventKind Kind;
        public MsgType Type;
        public byte[] Payload;
        public string Text;
    }

    /// <summary>
    /// One-to-one TCP link. The host listens and accepts a single partner; the client connects.
    /// Socket work happens on background threads; the game thread calls <see cref="Poll"/> and <see cref="Send"/>.
    /// Frame layout: int32 length (little endian, counts the type byte) + byte type + payload.
    /// </summary>
    public sealed class Peer : IDisposable
    {
        private const int MaxFrameBytes = 32 * 1024 * 1024;

        private readonly object _lock = new object();
        private readonly Queue<PeerEvent> _inbox = new Queue<PeerEvent>();
        private readonly Queue<byte[]> _outbox = new Queue<byte[]>();
        private readonly AutoResetEvent _outboxSignal = new AutoResetEvent(false);

        private TcpListener _listener;
        private TcpClient _client;
        /// <summary>The outgoing attempt still in progress, if any.</summary>
        private TcpClient _pending;
        private Thread _acceptThread;
        private volatile bool _disposed;
        private int _generation;

        public bool IsHost { get; private set; }
        public bool IsConnected { get; private set; }
        public bool IsConnecting => _pending != null;
        /// <summary>How long one attempt may take. The system default is over 20 s, too slow to notice a host that just opened.</summary>
        public int ConnectTimeoutMs { get; set; } = 6000;
        public bool IsActive => _listener != null || _client != null || IsConnected;

        public void StartHost(int port)
        {
            Stop();
            IsHost = true;
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "coop-accept" };
            _acceptThread.Start();
        }

        /// <summary>Starts one attempt, cancelling any earlier one: a late success would replace the good link on the host.</summary>
        public void Connect(string host, int port)
        {
            Stop();
            IsHost = false;
            var client = new TcpClient();
            int startGeneration;
            lock (_lock)
            {
                startGeneration = _generation;
                _pending = client;
            }
            var thread = new Thread(() =>
            {
                try
                {
                    var attempt = client.BeginConnect(host, port, null, null);
                    if (!attempt.AsyncWaitHandle.WaitOne(ConnectTimeoutMs))
                    {
                        throw new TimeoutException("No answer from " + host);
                    }
                    client.EndConnect(attempt);
                    Attach(client, startGeneration);
                }
                catch (Exception e)
                {
                    try { client.Close(); } catch { }
                    lock (_lock)
                    {
                        // Cancelled attempts are not worth reporting.
                        if (_pending == client)
                        {
                            _pending = null;
                            _inbox.Enqueue(new PeerEvent { Kind = PeerEventKind.Error, Text = e.Message });
                        }
                    }
                }
            }) { IsBackground = true, Name = "coop-connect" };
            thread.Start();
        }

        public void Stop()
        {
            lock (_lock)
            {
                _generation++;
                if (_listener != null)
                {
                    try { _listener.Stop(); } catch { }
                    _listener = null;
                }
                if (_pending != null)
                {
                    try { _pending.Close(); } catch { }
                    _pending = null;
                }
                CloseClientLocked();
                _outbox.Clear();
            }
        }

        /// <summary>Closes the current link but keeps listening (host). Reported as Disconnected.</summary>
        public void Kick()
        {
            TcpClient client;
            lock (_lock)
            {
                client = _client;
            }
            if (client != null)
            {
                try { client.Close(); } catch { }
            }
        }

        public void Send(MsgType type, byte[] payload)
        {
            if (!IsConnected)
            {
                return;
            }
            payload = payload ?? new byte[0];
            var frame = new byte[4 + 1 + payload.Length];
            var length = payload.Length + 1;
            frame[0] = (byte)length;
            frame[1] = (byte)(length >> 8);
            frame[2] = (byte)(length >> 16);
            frame[3] = (byte)(length >> 24);
            frame[4] = (byte)type;
            Buffer.BlockCopy(payload, 0, frame, 5, payload.Length);
            lock (_lock)
            {
                _outbox.Enqueue(frame);
            }
            _outboxSignal.Set();
        }

        public List<PeerEvent> Poll()
        {
            var events = new List<PeerEvent>();
            lock (_lock)
            {
                while (_inbox.Count > 0)
                {
                    events.Add(_inbox.Dequeue());
                }
            }
            return events;
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
            _outboxSignal.Set();
        }

        private void AcceptLoop()
        {
            var listener = _listener;
            while (!_disposed && listener != null)
            {
                try
                {
                    var client = listener.AcceptTcpClient();
                    Attach(client);
                }
                catch (Exception e)
                {
                    if (_listener == listener && !_disposed)
                    {
                        Enqueue(new PeerEvent { Kind = PeerEventKind.Error, Text = e.Message });
                    }
                    return;
                }
            }
        }

        /// <param name="expectedGeneration">Set for outgoing links: discard the client if Stop() or Connect() ran meanwhile.</param>
        private void Attach(TcpClient client, int? expectedGeneration = null)
        {
            int generation;
            lock (_lock)
            {
                if (expectedGeneration.HasValue && expectedGeneration.Value != _generation)
                {
                    client.Close();
                    return;
                }
                _pending = null;
                // A new partner replaces any previous one.
                CloseClientLocked();
                client.NoDelay = true;
                _client = client;
                _outbox.Clear();
                IsConnected = true;
                generation = ++_generation;
            }
            Enqueue(new PeerEvent { Kind = PeerEventKind.Connected, Text = client.Client.RemoteEndPoint?.ToString() });
            var stream = client.GetStream();
            new Thread(() => ReadLoop(client, stream, generation)) { IsBackground = true, Name = "coop-read" }.Start();
            new Thread(() => WriteLoop(client, stream, generation)) { IsBackground = true, Name = "coop-write" }.Start();
        }

        private void ReadLoop(TcpClient client, NetworkStream stream, int generation)
        {
            var header = new byte[4];
            try
            {
                while (true)
                {
                    if (!ReadExactly(stream, header, 4))
                    {
                        break;
                    }
                    var length = header[0] | (header[1] << 8) | (header[2] << 16) | (header[3] << 24);
                    if (length < 1 || length > MaxFrameBytes)
                    {
                        throw new IOException("Invalid frame length " + length);
                    }
                    var body = new byte[length];
                    if (!ReadExactly(stream, body, length))
                    {
                        break;
                    }
                    var payload = new byte[length - 1];
                    Buffer.BlockCopy(body, 1, payload, 0, payload.Length);
                    Enqueue(new PeerEvent { Kind = PeerEventKind.Message, Type = (MsgType)body[0], Payload = payload });
                }
            }
            catch (Exception e)
            {
                if (IsCurrent(generation))
                {
                    Enqueue(new PeerEvent { Kind = PeerEventKind.Error, Text = e.Message });
                }
            }
            Drop(client, generation);
        }

        private void WriteLoop(TcpClient client, NetworkStream stream, int generation)
        {
            try
            {
                while (IsCurrent(generation) && !_disposed)
                {
                    byte[] frame = null;
                    lock (_lock)
                    {
                        if (_outbox.Count > 0)
                        {
                            frame = _outbox.Dequeue();
                        }
                    }
                    if (frame == null)
                    {
                        _outboxSignal.WaitOne(500);
                        continue;
                    }
                    stream.Write(frame, 0, frame.Length);
                }
            }
            catch (Exception)
            {
                // The read loop reports the failure.
            }
            Drop(client, generation);
        }

        private void Drop(TcpClient client, int generation)
        {
            var wasCurrent = false;
            lock (_lock)
            {
                if (_client == client && _generation == generation)
                {
                    CloseClientLocked();
                    _generation++;
                    wasCurrent = true;
                }
            }
            if (wasCurrent)
            {
                Enqueue(new PeerEvent { Kind = PeerEventKind.Disconnected });
            }
        }

        private bool IsCurrent(int generation)
        {
            lock (_lock)
            {
                return _generation == generation;
            }
        }

        private void CloseClientLocked()
        {
            if (_client != null)
            {
                try { _client.Close(); } catch { }
                _client = null;
            }
            IsConnected = false;
        }

        private void Enqueue(PeerEvent e)
        {
            lock (_lock)
            {
                _inbox.Enqueue(e);
            }
        }

        private static bool ReadExactly(Stream stream, byte[] buffer, int count)
        {
            var offset = 0;
            while (offset < count)
            {
                var read = stream.Read(buffer, offset, count - offset);
                if (read <= 0)
                {
                    return false;
                }
                offset += read;
            }
            return true;
        }
    }
}
