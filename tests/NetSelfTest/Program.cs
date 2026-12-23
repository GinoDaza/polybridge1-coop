using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using PolyBridgeCoop.Coop;
using PolyBridgeCoop.Net;

internal static class Program
{
    private static int _failures;

    private static int Main()
    {
        TestSaveRoundTrip();
        TestBothBuildAtOnce();
        TestSamePieceConflict();
        TestOverlappingJoints();
        TestLoadNoiseIsNotAnEdit();
        TestPieceIds();
        TestRandomSessionsConverge();
        TestPeerRoundTrip();
        TestSingleConnectAttempt();
        Console.WriteLine(_failures == 0 ? "ALL PASSED" : _failures + " FAILED");
        return _failures == 0 ? 0 : 1;
    }

    private static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
        if (!ok) _failures++;
    }

    private static string Joint(int id, float x, float y, bool fixedJoint = false) =>
        "{\"type\":0,\"x\":" + F(x) + ",\"y\":" + F(y) + ",\"id\":" + id + ",\"anchorAID\":0,\"anchorBID\":0,\"splitForDrawBridge\":0,\"rate\":0"
        + (fixedJoint ? ",\"isKinematic\":true" : "") + "}";

    private static string Piece(int id, int a, int b, int type = 2, string rate = "0", float x = 0) =>
        "{\"type\":" + type + ",\"x\":" + F(x) + ",\"y\":0,\"id\":" + id + ",\"anchorAID\":" + a + ",\"anchorBID\":" + b
        + ",\"splitForDrawBridge\":0,\"rate\":" + rate + "}";

    private static string F(float n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static BridgeScene Scene(params string[] items)
    {
        var scene = new BridgeScene();
        foreach (var item in items) scene.Add(BridgeItem.Parse(item));
        return scene;
    }

    private static BridgeScene With(BridgeScene scene, params string[] items)
    {
        var copy = new BridgeScene();
        foreach (var item in scene.Items.Values) copy.Add(item);
        foreach (var item in items) copy.Add(BridgeItem.Parse(item));
        return copy;
    }

    private static BridgeScene Without(BridgeScene scene, params int[] ids)
    {
        var copy = With(scene);
        foreach (var id in ids) copy.Items.Remove(BridgeItem.PieceKey(id));
        return copy;
    }

    private static bool Same(BridgeScene a, BridgeScene b) => a.Diff(b, false).Count == 0 && b.Diff(a, false).Count == 0;

    /// <summary>Two copies of a bridge with two fixed joints.</summary>
    private static (BridgeState host, BridgeState guest, BridgeScene start) SharedBridge()
    {
        var start = Scene(Joint(1, 0, 0, true), Joint(2, 8, 0, true));
        var host = new BridgeState(1);
        var guest = new BridgeState(1);
        guest.Merge(host.CommitLocal(0, new BridgeScene(), start, false));
        return (host, guest, start);
    }

    private static void TestSaveRoundTrip()
    {
        Console.WriteLine("scene: reads and writes the game's save format");
        var json = "{\"DisplayName\":\"\",\"Objects\":[" + Joint(1, 0, 0, true) + "," + Joint(5, 1, 1.5f) + "," + Piece(6, 1, 5, 4, "0.75")
            + "],\"hc\":[\"{\"pairs\":[{\"eventGroup\":0,\"segmentId\":6},{\"eventGroup\":1,\"segmentId\":6}]}\"]}";
        var scene = BridgeScene.Parse(json);
        Check(scene.Items.Count == 5 && scene.PieceCount == 2, "finds joints, pieces and hydraulics");
        Check(scene.ToJson() == json, "writes back the same text");
        Check(BridgeScene.Parse("{\"DisplayName\":\"\",\"Objects\":[]}").Items.Count == 0 && BridgeScene.Parse(null).Items.Count == 0, "empty bridge");
    }

    // Edits to different pieces must all survive, not just the last player's version of the bridge.
    private static void TestBothBuildAtOnce()
    {
        Console.WriteLine("merge: both build on the same bridge at once");
        var (host, guest, start) = SharedBridge();
        var h = host.CommitLocal(0, start, With(start, Joint(3, 1, 1), Piece(5, 1, 3)), false);
        var g = guest.CommitLocal(1, start, With(start, Joint(4, 7, 1), Piece(6, 2, 4)), false);
        host.Merge(g);
        guest.Merge(h);
        Check(host.Compose().PieceCount == 4, "nobody's pieces are lost");
        Check(Same(host.Compose(), guest.Compose()), "same bridge on both sides");
        var before = host.Compose();
        guest.Merge(host.CommitLocal(0, before, Without(before, 4, 6), false));
        Check(guest.Compose().PieceCount == 2, "a player can delete the other's pieces");
    }

    private static void TestSamePieceConflict()
    {
        Console.WriteLine("merge: edits to the same joint pick one winner");
        var (host, guest, start) = SharedBridge();
        var built = With(start, Joint(3, 1, 1), Piece(5, 1, 3));
        guest.Merge(host.CommitLocal(0, start, built, false));
        var h = host.CommitLocal(0, built, With(built, Joint(3, 2, 2)), false);
        var g = guest.CommitLocal(1, built, With(built, Joint(3, 3, 3)), false);
        host.Merge(g);
        guest.Merge(h);
        Check(Same(host.Compose(), guest.Compose()), "both moved it: same place on both sides");

        var now = host.Compose();
        h = host.CommitLocal(0, now, Without(now, 3, 5), false);
        g = guest.CommitLocal(1, now, With(now, Joint(4, 4, 4), Piece(6, 3, 4)), false);
        host.Merge(g);
        guest.Merge(h);
        Check(Same(host.Compose(), guest.Compose()) && !host.Compose().Items.ContainsKey("p6"), "piece on a joint the other deleted: gone on both");
        Check(host.Merge(h) == 0, "old changes are ignored");
    }

    private static void TestOverlappingJoints()
    {
        Console.WriteLine("merge: joints created at the same spot become one");
        var (host, guest, start) = SharedBridge();
        var h = host.CommitLocal(0, start, With(start, Joint(3, 4, 1), Piece(5, 1, 3)), false);
        var guestScene = With(start, Joint(4, 4, 1), Piece(6, 2, 4));
        var g = guest.CommitLocal(1, start, guestScene, false);
        guest.Merge(h);
        var known = host.Keys();
        host.Merge(g);
        guest.Merge(host.JoinOverlaps(0, g, known));
        Check(host.Compose().PieceCount == 3 && host.Compose().Items["p6"].AnchorB == 3, "guest's piece hangs from the host's joint");
        Check(Same(host.Compose(), guest.Compose()), "same bridge on both sides");
        // The guest was still drawing from its own joint when it was replaced.
        host.Merge(guest.CommitLocal(1, guestScene, With(guestScene, Joint(8, 5, 2), Piece(10, 4, 8)), false));
        Check(host.Compose().Items.TryGetValue("p10", out var late) && late.AnchorA == 3, "a later piece on the replaced joint still connects");
    }

    private static void TestLoadNoiseIsNotAnEdit()
    {
        Console.WriteLine("merge: values the game recomputes on load are not edits");
        var a = Scene(Joint(1, 0, 0, true), Joint(3, 1, 1), Piece(5, 1, 3, 4, "0.75"));
        var b = Scene(Joint(1, 0, 0, true), Joint(3, 1.00001f, 1), Piece(5, 1, 3, 4, "0.76", 0.5f));
        Check(a.Diff(b, true).Count == 0, "ignored right after loading");
        Check(a.Diff(b, false).Count == 1, "a piston rate change counts later");
    }

    private static void TestPieceIds()
    {
        Console.WriteLine("ids: players never pick the same one");
        Check(PieceIds.Next(5, 0, 0) == 5 && PieceIds.Next(5, 0, 1) == 6, "host odd, guest even");
        Check(PieceIds.Next(5, 9, 0) == 11 && PieceIds.Next(5, 9, 1) == 10, "ids of deleted pieces are not reused");
    }

    // Two players with delayed messages, adding, moving and deleting at random on one bridge.
    private static void TestRandomSessionsConverge()
    {
        Console.WriteLine("merge: random simultaneous sessions converge");
        var failed = 0;
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var (host, guest, start) = SharedBridge();
            var state = new[] { host, guest };
            var scene = new[] { start, start };
            var inbox = new[] { new Queue<List<Change>>(), new Queue<List<Change>>() };

            void Edit(int me, BridgeScene to)
            {
                var known = state[me].Keys();
                var changes = state[me].CommitLocal(me, scene[me], to, false);
                scene[me] = to;
                if (changes.Count == 0) return;
                inbox[1 - me].Enqueue(changes);
                Join(me, changes, known);
            }

            void Join(int me, List<Change> changes, HashSet<string> known)
            {
                if (me != 0) return;
                var joined = state[0].JoinOverlaps(0, changes, known);
                if (joined.Count > 0) inbox[1].Enqueue(joined);
            }

            void Receive(int me)
            {
                var changes = inbox[me].Dequeue();
                var known = state[me].Keys();
                state[me].Merge(changes);
                Join(me, changes, known);
            }

            for (var step = 0; step < 120; step++)
            {
                var me = random.Next(2);
                switch (random.Next(6))
                {
                    case 0:
                    case 1:
                        if (inbox[me].Count > 0) Receive(me);
                        break;
                    case 2: // the merged bridge gets loaded on screen
                        scene[me] = state[me].Compose();
                        break;
                    default:
                        var joints = new List<BridgeItem>();
                        var top = 0;
                        foreach (var item in scene[me].Items.Values)
                        {
                            if (item.IsAnchor) joints.Add(item);
                            top = Math.Max(top, item.Id);
                        }
                        var from = joints[random.Next(joints.Count)];
                        var action = random.Next(5);
                        if (action < 3)
                        {
                            var joint = PieceIds.Next(top + 1, state[me].MaxId, me);
                            Edit(me, With(scene[me], Joint(joint, random.Next(6), random.Next(1, 4)), Piece(joint + 2, from.Id, joint)));
                        }
                        else if (!from.IsStatic && action == 3)
                        {
                            Edit(me, With(scene[me], Joint(from.Id, random.Next(6), random.Next(1, 4))));
                        }
                        else if (!from.IsStatic)
                        {
                            var gone = new List<int> { from.Id };
                            foreach (var item in scene[me].Items.Values)
                            {
                                if (item.IsConnector && (item.AnchorA == from.Id || item.AnchorB == from.Id)) gone.Add(item.Id);
                            }
                            Edit(me, Without(scene[me], gone.ToArray()));
                        }
                        break;
                }
            }
            while (inbox[0].Count + inbox[1].Count > 0)
            {
                Receive(inbox[0].Count > 0 ? 0 : 1);
            }
            if (!Same(host.Compose(), guest.Compose())) failed++;
        }
        Check(failed == 0, "300 sessions end with the same bridge on both sides (" + failed + " differ)");
    }

    private static void TestPeerRoundTrip()
    {
        Console.WriteLine("peer: loopback host/guest exchange");
        const int port = 47771;
        using var host = new Peer();
        using var guest = new Peer();
        host.StartHost(port);
        guest.Connect("127.0.0.1", port);
        Check(WaitFor(host, PeerEventKind.Connected) != null, "host sees guest");
        Check(WaitFor(guest, PeerEventKind.Connected) != null, "guest connects");

        var big = new string('x', 2 * 1024 * 1024) + "ñ";
        guest.Send(MsgType.Bridge, Protocol.Bridge("Campaign/Scene/level1", 1, 7L, true,
            new List<Change> { new Change { Key = "p3", Version = 9, Author = 1, Data = big } }));
        var msg = WaitFor(host, PeerEventKind.Message);
        Check(msg != null && msg.Type == MsgType.Bridge, "bridge message arrives");
        if (msg != null)
        {
            using var r = Protocol.Read(msg.Payload);
            Check(r.ReadString() == "Campaign/Scene/level1" && r.ReadInt32() == 1 && r.ReadInt64() == 7 && r.ReadBoolean()
                && Protocol.ReadChanges(r) is { Count: 1 } list && list[0].Key == "p3" && list[0].Version == 9 && list[0].Author == 1 && list[0].Data == big,
                "2 MB payload intact (UTF-8)");
        }

        for (var i = 0; i < 200; i++) host.Send(MsgType.Cursor, Protocol.Cursor(0, i, -i));
        var received = 0;
        var inOrder = true;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (received < 200 && DateTime.UtcNow < deadline)
        {
            foreach (var e in guest.Poll())
            {
                if (e.Kind != PeerEventKind.Message) continue;
                using var r = Protocol.Read(e.Payload);
                r.ReadInt32();
                inOrder &= (int)r.ReadSingle() == received;
                received++;
            }
            Thread.Sleep(5);
        }
        Check(received == 200 && inOrder, "200 messages in order");

        guest.Send(MsgType.Color, Protocol.Color(255, 140, 26));
        var color = WaitFor(host, PeerEventKind.Message);
        Check(color != null && color.Type == MsgType.Color && color.Payload.Length == 3
            && color.Payload[0] == 255 && color.Payload[1] == 140 && color.Payload[2] == 26, "color message intact");

        guest.Stop();
        Check(WaitFor(host, PeerEventKind.Disconnected) != null, "host notices the guest leaving");

        guest.Connect("127.0.0.1", port);
        Check(WaitFor(host, PeerEventKind.Connected) != null, "guest can reconnect to the same host");
    }

    // Retries made while the host is closed must not pile up and land at once, dropping the good link.
    private static void TestSingleConnectAttempt()
    {
        Console.WriteLine("peer: only one connection attempt at a time");
        // A listener with a full backlog leaves further attempts unanswered, like a host behind a firewall.
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(1);
        var port = ((IPEndPoint)listener.LocalEndPoint).Port;
        var fillers = new List<TcpClient>();
        for (var i = 0; i < 8; i++)
        {
            var filler = new TcpClient();
            fillers.Add(filler);
            if (!filler.ConnectAsync(IPAddress.Loopback, port).Wait(300)) break;
        }
        var queued = fillers.Count - 1;
        fillers[queued].Close();

        using var guest = new Peer { ConnectTimeoutMs = 500 };
        guest.Connect("127.0.0.1", port);
        Check(guest.IsConnecting, "reports the attempt in progress");
        Check(WaitFor(guest, PeerEventKind.Error, 3000) != null && !guest.IsConnecting, "gives up on an unanswered attempt");

        guest.ConnectTimeoutMs = 10000;
        for (var i = 0; i < 4; i++)
        {
            guest.Connect("127.0.0.1", port);
            Thread.Sleep(200);
        }
        for (var i = 0; i < queued; i++) listener.Accept().Close();
        var arrived = new List<Socket>();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (listener.Poll(50000, SelectMode.SelectRead)) arrived.Add(listener.Accept());
        }
        Check(arrived.Count == 1, "only the latest attempt reaches the host (" + arrived.Count + ")");
        Check(guest.IsConnected && !guest.IsConnecting, "and it stays connected");
        foreach (var socket in arrived) socket.Close();
        foreach (var filler in fillers) filler.Close();
    }

    private static PeerEvent WaitFor(Peer peer, PeerEventKind kind, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            foreach (var e in peer.Poll())
            {
                if (e.Kind == kind) return e;
                if (e.Kind == PeerEventKind.Error) Console.WriteLine("    (error: " + e.Text + ")");
            }
            Thread.Sleep(10);
        }
        return null;
    }
}
