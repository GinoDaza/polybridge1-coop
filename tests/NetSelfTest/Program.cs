using System;
using System.Collections.Generic;
using System.Threading;
using PolyBridgeCoop.Coop;
using PolyBridgeCoop.Net;

internal static class Program
{
    private static int _failures;

    private static int Main()
    {
        TestStoreConvergence();
        TestStoreStaleIsIgnored();
        TestPeerRoundTrip();
        Console.WriteLine(_failures == 0 ? "ALL PASSED" : _failures + " FAILED");
        return _failures == 0 ? 0 : 1;
    }

    private static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
        if (!ok) _failures++;
    }

    // Both players edit slot 0 at once: they must end with the same bridge.
    private static void TestStoreConvergence()
    {
        Console.WriteLine("store: simultaneous edits converge");
        var host = new BridgeStore();
        var guest = new BridgeStore();
        var h = host.CommitLocal("L", 0, 0, "host-edit");
        var g = guest.CommitLocal("L", 0, 1, "guest-edit");
        var hostTook = host.AcceptRemote("L", 0, g);
        var guestTook = guest.AcceptRemote("L", 0, h);
        Check(hostTook && !guestTook, "exactly one side yields");
        Check(host.Get("L", 0).Save == guest.Get("L", 0).Save, "same bridge on both sides");
    }

    private static void TestStoreStaleIsIgnored()
    {
        Console.WriteLine("store: stale copies are ignored, rebase keeps version");
        var s = new BridgeStore();
        s.CommitLocal("L", 1, 1, "v1");
        s.CommitLocal("L", 1, 1, "v2");
        Check(!s.AcceptRemote("L", 1, new BridgeCopy { Save = "old", Version = 1, Author = 0 }), "older version rejected");
        s.Rebase("L", 1, "v2-reserialized");
        Check(s.Get("L", 1).Version == 2 && s.Get("L", 1).Save == "v2-reserialized", "rebase keeps version");
        Check(s.CommitLocal("L", 1, 1, "v3").Version == 3, "next edit bumps version");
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
        guest.Send(MsgType.Bridge, Protocol.Bridge("Campaign/Scene/level1", 1, 7, 1, big));
        var msg = WaitFor(host, PeerEventKind.Message);
        Check(msg != null && msg.Type == MsgType.Bridge, "bridge message arrives");
        if (msg != null)
        {
            using var r = Protocol.Read(msg.Payload);
            Check(r.ReadString() == "Campaign/Scene/level1" && r.ReadInt32() == 1 && r.ReadInt32() == 7 && r.ReadInt32() == 1 && r.ReadString() == big,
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
