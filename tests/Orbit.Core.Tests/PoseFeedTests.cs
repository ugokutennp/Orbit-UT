using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Orbit.Core;
using static System.Buffers.Binary.BinaryPrimitives;

internal static class PoseFeedTests
{
    // Exercise the decoder in memory only. No service, named pipe, or device is opened.
    public static void Run()
    {
        CheckLiveFloor();
        var feed = new PoseStream(7);
        const ulong first = 0x12345678_abcdef12, second = 0x100000001;
        byte[] list = feed.Enumerate();
        Check(list.Length == 20 && ReadUInt32LittleEndian(list) == 0x22222222);
        Check(ReadInt32LittleEndian(list.AsSpan(4)) == 0x17 &&
            ReadInt32LittleEndian(list.AsSpan(8)) == Environment.ProcessId &&
            ReadUInt64LittleEndian(list.AsSpan(12)) == 0);
        Check(feed.Snapshot(0).Session == 0);
        byte[] two = Enumeration("TRACKER-A", "TRACKER-B");
        Check(Feed(feed, two[..3]).Length == 0);
        Check(Feed(feed, two[3..20]).Length == 0);
        Check(Feed(feed, two[20..24]).Length == 0);
        var subscribe = Feed(feed, two[24..]);
        Check(subscribe.Length == 2 && feed.Connected);
        foreach (byte[] req in subscribe)
        {
            Check(req.Length == 60 && ReadUInt32LittleEndian(req) == 0x22222222);
            Check(ReadInt32LittleEndian(req.AsSpan(4)) == 0x15 &&
                ReadInt32LittleEndian(req.AsSpan(8)) == Environment.ProcessId &&
                ReadInt32LittleEndian(req.AsSpan(12)) == 0);
            Check(ReadInt32LittleEndian(req.AsSpan(16)) == 17 &&
                ReadInt32LittleEndian(req.AsSpan(20)) == 1 && ReadInt32LittleEndian(req.AsSpan(24)) == 11);
            Check(Encoding.ASCII.GetString(req, 28, 9) is "TRACKER-A" or "TRACKER-B");
            Check(req[37..].All(b => b == 0));
        }
        byte[] burst = [.. Ack("TRACKER-B", second), .. Pose(second, 1), .. Frame(9, new byte[4]),
            .. Ack("TRACKER-A", first), .. Pose(99, 5), .. Pose(first, -4), .. Pose(second, 2)];
        for (int i = 0; i < burst.Length; i += 57)
            Check(Feed(feed, burst[i..Math.Min(i + 57, burst.Length)], 100).Length == 0);
        var sample = feed.Snapshot(850);
        Check(sample.Session == 7 && sample.Tick == 100 && sample.Poses.Length == 2);
        Check(sample.Poses.Contains(new LivePose("TRACKER-B", new(2, 3, 4))));
        Check(sample.Poses.Contains(new LivePose("TRACKER-A", new(-4, 3, 4))));
        Check(feed.Snapshot(851).Poses.Length == 0);

        // Non-unit values with distinct signs catch reordered axes, sign changes and
        // accidental application of the 3D model's local rotation to a raw pose.
        Feed(feed, Pose(first, -2, w: -.8f, qx: .2f, qy: -.4f, qz: .6f));
        var tilted = feed.Snapshot(1000).Poses.Single();
        Check(tilted.Position == new Vector3(-2, 3, 4));
        var expected = Quaternion.Normalize(new Quaternion(.2f, -.4f, .6f, -.8f));
        Check((tilted.Orientation - expected).LengthSquared() < 1e-10f);
        Check(MathF.Abs(tilted.Orientation.Length() - 1) < 1e-6f);
        Check(sample.Poses.All(p => p.Orientation == Quaternion.Identity));
        Feed(feed, Pose(first, 1, w: 0, qx: 1));
        Check(feed.Snapshot(1750).Poses.Single().Orientation == new Quaternion(1, 0, 0, 0));
        Check(feed.Snapshot(1751).Poses.Length == 0);

        feed.Enumerate();
        Check(Feed(feed, Enumeration("TRACKER-B", "TRACKER-A")).Length == 0);
        foreach (var bad in new[] { Pose(first, 0, 0, 0), Pose(first, float.NaN), Pose(first, float.PositiveInfinity),
            Pose(first, 1, w: 0), Pose(first, 1, w: float.NaN), Pose(first, 1, qy: float.NegativeInfinity),
            Pose(first, 1, w: .1f), Pose(first, 1, w: 3) })
        {
            Feed(feed, Pose(first, 3));
            Check(feed.Snapshot(1000).Poses.Length == 1);
            Feed(feed, bad);
            Check(feed.Snapshot(1000).Poses.Length == 0);
        }

        feed.Enumerate();
        subscribe = Feed(feed, [.. Pose(second, 2), .. Enumeration("TRACKER-B", "TRACKER-C")]);
        Check(subscribe.Length == 1 && Encoding.ASCII.GetString(subscribe[0], 28, 9) == "TRACKER-C");
        Feed(feed, [.. Pose(first, 9), .. Ack("TRACKER-C", 17), .. Pose(17, 1)]);
        var changed = feed.Snapshot(1000);
        Check(changed.Poses.Length == 2 && changed.Poses.All(p => p.Serial != "TRACKER-A"));
        feed.Enumerate();
        Check(Feed(feed, Enumeration()).Length == 0 && feed.Snapshot(1000).Poses.Length == 0);
        feed.Enumerate();
        Check(Feed(feed, Enumeration("TRACKER-A")).Length == 1);
        Feed(feed, Pose(first, 1));
        Check(feed.Snapshot(1000).Poses.Length == 0);
        try { feed.Enumerate(); throw new Exception("Expected subscription timeout."); }
        catch (TimeoutException) { }

        var wrongMarker = Enumeration();
        wrongMarker[0] = 0;
        Reject(wrongMarker);
        Reject(Frame(17, new byte[4097]));
        Reject(Enumeration("A", "B", "C", "D", "E", "F"));
        Reject(Enumeration("A", "A"));
        Reject(Enumeration("A\nB"));
        Reject(Enumeration(new string('X', 32)));
        Reject(Enumeration("A", "B", "C", "D", "E", "F", ""));
        // A live connection on 1.2.7 can report a two-slot payload with one
        // real serial and a 40-byte zero record. Keep only identified devices.
        var sparse = new PoseStream(9);
        sparse.Enumerate();
        var withEmpty = Enumeration("TRACKER-A", "");
        Check(withEmpty.Length == 108);
        Check(Feed(sparse, withEmpty[..78]).Length == 0);
        var requests = Feed(sparse, withEmpty[78..]);
        Check(requests.Length == 1 && Encoding.ASCII.GetString(requests[0],28,9) == "TRACKER-A");
        Feed(sparse, [.. Ack("TRACKER-A", first), .. Pose(first, 2)]);
        Check(sparse.Snapshot(1000).Poses is [{ Serial:"TRACKER-A" }]);
        sparse.Enumerate();
        Check(Feed(sparse, Enumeration("", "TRACKER-A", "")).Length == 0);
        Check(sparse.Snapshot(1000).Poses.Length == 1);
        sparse.Enumerate();
        Check(Feed(sparse, Enumeration("", "TRACKER-A", "TRACKER-B")).Length == 1);
        Feed(sparse, [.. Ack("TRACKER-B", second), .. Pose(second, -3)]);
        Check(sparse.Snapshot(1000).Poses.Length == 2);
        sparse.Enumerate();
        Check(Feed(sparse, Enumeration("", "")).Length == 0);
        Feed(sparse, Pose(first, 4));
        Check(sparse.Snapshot(1000).Poses.Length == 0);
        sparse.Enumerate();
        Check(Feed(sparse, Enumeration("A", "", "B", "C", "D", "E")).Length == 5);
        Reject(Frame(0x17, new byte[3]));
        Reject([.. Enumeration("A", "B"), .. Ack("A", first), .. Ack("B", first)]);
    }

    private static void CheckLiveFloor()
    {
        var floor = new LiveFloor();
        var started = new DateTime(2026, 1, 1);
        var session = new TrackerSnapshot(false, true, true, [], null) { ServerStarted = started };
        Check(!floor.ObserveServer(session));
        Span<Vector3> positions = stackalloc Vector3[]
        {
            new(1, .7f, 0), new(2, -5, 0), new(3, -.2f, 0), new(4, float.NaN, 0), new(5, -.2f, 0)
        };
        Check(!floor.TryCapture(positions, 0));
        Check(!floor.TryCapture(positions, 0b01000));
        Check(floor.TrackerNumber == 0 && floor.GridHeight(.3f) == .3f);
        // Slot 2 is stale, slots 3 and 5 tie. Use the lowest valid label without offsets.
        Check(floor.TryCapture(positions, 0b11101));
        Check(floor.TrackerNumber == 3 && floor.GridHeight(.1f) == -.2f);
        positions[2].Y = 1;
        Check(!floor.TryCapture(positions, 0));
        Check(!floor.ObserveServer(null) && !floor.ObserveServer(session));
        // Fit all and tab re-entry may both reframe, changing only the reference height.
        Check(floor.GridHeight(1.1f) == -.2f && floor.GridHeight(-1.1f) == -.2f);
        Check(floor.TryCapture(positions, 0b00101));
        Check(floor.TrackerNumber == 1 && floor.GridHeight(0) == .7f);
        Check(floor.ObserveServer(session with { ServerStarted = started.AddSeconds(1) }));
        Check(floor.TrackerNumber == 0 && floor.GridHeight(-1) == -1);
        Check(floor.TryCapture(positions, 0b10000));
        floor.Clear();
        Check(floor.TrackerNumber == 0 && floor.GridHeight(1) == 1);
    }

    private static byte[] Frame(int command, byte[] data)
    {
        var frame = new byte[20 + data.Length];
        WriteUInt32LittleEndian(frame, 0x11111111);
        WriteInt32LittleEndian(frame.AsSpan(4), command);
        WriteInt32LittleEndian(frame.AsSpan(16), data.Length);
        data.CopyTo(frame, 20);
        return frame;
    }

    private static byte[] Enumeration(params string[] serials)
    {
        byte[] payload = new byte[8 + 40 * serials.Length];
        WriteInt32LittleEndian(payload, serials.Length);
        for (int i = 0; i < serials.Length; i++)
            Encoding.ASCII.GetBytes(serials[i], payload.AsSpan(4 + 40 * i));
        return Frame(0x17, payload);
    }

    private static byte[] Ack(string serial, ulong id)
    {
        byte[] data = new byte[44];
        Encoding.ASCII.GetBytes(serial, data);
        WriteUInt64LittleEndian(data.AsSpan(32), id);
        return Frame(0x15, data);
    }

    private static byte[] Pose(ulong id, float x, float y = 3, float z = 4, float w = 1,
        float qx = 0, float qy = 0, float qz = 0)
    {
        byte[] data = new byte[85];
        WriteUInt64LittleEndian(data, id);
        WriteSingleLittleEndian(data.AsSpan(14), x);
        WriteSingleLittleEndian(data.AsSpan(18), y);
        WriteSingleLittleEndian(data.AsSpan(22), z);
        WriteSingleLittleEndian(data.AsSpan(26), qx);
        WriteSingleLittleEndian(data.AsSpan(30), qy);
        WriteSingleLittleEndian(data.AsSpan(34), qz);
        WriteSingleLittleEndian(data.AsSpan(38), w);
        return Frame(3, data);
    }

    private static byte[][] Feed(PoseStream stream, byte[] packet, long tick = 1000)
    {
        packet.AsSpan().CopyTo(stream.Free.Span);
        return stream.Receive(packet.Length, tick);
    }

    private static void Reject(byte[] packet)
    {
        var stream = new PoseStream(1);
        stream.Enumerate();
        try { Feed(stream, packet); }
        catch (InvalidDataException) { return; }
        throw new Exception("Expected invalid pose data.");
    }

    private static void Check(bool value, [CallerLineNumber] int line = 0)
    {
        if (!value) throw new Exception($"PoseFeedTests failed on line {line}.");
    }
}
