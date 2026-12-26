using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Orbit.Core;
using static System.Buffers.Binary.BinaryPrimitives;

internal static class OscSenderTests
{
    public static void Run()
    {
        foreach (string ip in new[] { "127.0.0.1", "10.1.2.3", "192.168.1.23", "172.16.4.5", "172.31.255.254" })
            Check(OscSender.IsValidDestination(ip, 1) && OscSender.IsValidDestination(ip, 65535));
        foreach (string ip in new[] { "localhost", "::1", "::ffff:127.0.0.1", "127.1", "0177.0.0.1",
            "2130706433", "0.0.0.0", "255.255.255.255", "224.0.0.1", "192.168.1.255", "10.10.10.0",
            "172.15.1.1", "172.32.1.1", "8.8.8.8", "192.168.1.256", "" })
            Check(!OscSender.IsValidDestination(ip, 9000));
        Check(!OscSender.IsValidDestination("127.0.0.1", 0));
        Check(!OscSender.IsValidDestination("127.0.0.1", 65536));

        // The only destination opened by this suite is an ephemeral listener on this computer.
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        receiver.Client.ReceiveTimeout = 1500;
        using var sender = new OscSender("127.0.0.1", ((IPEndPoint)receiver.Client.LocalEndPoint!).Port);
        var a = new LivePose("SERIAL-TEST-A", new(1.25f, .75f, -2.5f));
        var b = new LivePose("SERIAL-TEST-B", new(-2.5f, -.5f, 3.75f));
        var first = new TrackerState("serial-test-a", "Private name", 4, true, true, 87, false, null);
        var second = first with { Serial = b.Serial, DisplayIndex = 1 };
        var state = new TrackerSnapshot(false, true, true, [second, first], null);
        static PositionFrame Frame(params LivePose[] poses) => new(poses, "test", 1, Environment.TickCount64);

        Check(sender.Send(Frame(a, a, b, b), state, -.25f) == 2 && sender.SentMask == 0b10010);
        Check(Receive(5, "position") == new Vector3(1.25f, 1f, 2.5f));
        Check(Receive(5, "rotation") == Vector3.Zero);
        Check(Receive(2, "position") == new Vector3(-2.5f, -.25f, -3.75f));
        Check(Receive(2, "rotation") == Vector3.Zero);
        Check(sender.Send(Frame(a) with { Tick = Environment.TickCount64 - 751 }, state) == 0);
        Check(sender.SentMask == 0);
        Check(sender.Send(Frame(a) with { Tick = Environment.TickCount64 + 60_000 }, state) == 0);
        Check(sender.Send(Frame(a), null) == 0);
        Check(sender.Send(Frame(a), state with { ServerRunning = false }) == 0);
        Check(sender.Send(Frame(a), state with { DongleConnected = false }) == 0);
        Check(sender.Send(Frame(a), state, float.NaN) == 0);
        Check(sender.Send(Frame(a with { Serial = "missing" }, a with { Position = new(float.NaN) },
            b with { Orientation = default }, b with { Orientation = new(1, 1, 1, float.NaN) }), state) == 0);
        foreach (var bad in new[] { first with { Tracking = false }, first with { Tracking = null },
            first with { Connected = false }, first with { DisplayIndex = -1 }, first with { DisplayIndex = 5 } })
            Check(sender.Send(Frame(a), state with { Trackers = [bad] }) == 0);
        Check(sender.SentMask == 0);
        var duplicates = state with { Trackers = [first, first with { DisplayIndex = 0 }, second with { DisplayIndex = 4 }] };
        Check(sender.Send(Frame(a, a, b), duplicates) == 1 && sender.SentMask == 16);
        Check(Receive(5, "position") == new Vector3(1.25f, .75f, 2.5f));
        Check(Receive(5, "rotation") == Vector3.Zero);

        // Recreate the Unity rotation from the received degrees and compare orientations,
        // including the two pitch singularities where many Euler triples are equivalent.
        foreach (float pitch in new[] { 0f, .54f, -2.45f, MathF.PI / 2, -MathF.PI / 2,
            MathF.PI / 2 - .0001f, -MathF.PI / 2 + .0001f, MathF.PI })
        {
            var expected = Quaternion.CreateFromYawPitchRoll(-1.42f, pitch, .92f);
            var raw = new Quaternion(-expected.X, -expected.Y, expected.Z, expected.W);
            Check(sender.Send(Frame(b with { Orientation = raw }), state) == 1 && sender.SentMask == 2);
            Check(Receive(2, "position") == new Vector3(-2.5f, -.5f, -3.75f));
            var angles = Receive(2, "rotation") * (MathF.PI / 180f);
            var actual = Quaternion.CreateFromYawPitchRoll(angles.Y, angles.X, angles.Z);
            Check(MathF.Abs(Quaternion.Dot(actual, expected)) > .999999f);
        }
        Check(!receiver.Client.Poll(25_000, SelectMode.SelectRead));

        Vector3 Receive(int index, string property)
        {
            IPEndPoint? source = null;
            byte[] wire = receiver.Receive(ref source);
            Check(source != null && IPAddress.IsLoopback(source.Address));
            // Exact header, zero padding and length exclude names, serials and other metadata.
            var address = Encoding.ASCII.GetBytes($"/tracking/trackers/{index}/{property}");
            Check(wire.Length == 52 && wire.AsSpan(0, address.Length).SequenceEqual(address));
            Check(wire.AsSpan(address.Length, 32 - address.Length).IndexOfAnyExcept((byte)0) < 0);
            Check(wire.AsSpan(32, 8).SequenceEqual(",fff\0\0\0\0"u8));
            return new(ReadSingleBigEndian(wire.AsSpan(40)), ReadSingleBigEndian(wire.AsSpan(44)),
                ReadSingleBigEndian(wire.AsSpan(48)));
        }
    }

    private static void Check(bool ok, [CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException($"OSC sender check failed at line {line}.");
    }
}
