using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Orbit.Core;
using static System.Buffers.Binary.BinaryPrimitives;

// Only synthetic geometry. These checks can run without Windows SQLite or a tracker.
internal static class MapSnapshotTests
{
    private const int Header = 60, Digest = 32;

    public static void Run()
    {
        Check(MapSnapshot.Extension == ".orbitmap");
        string root = Directory.CreateTempSubdirectory("OrbitSnapshotTest-").FullName;
        string path = Path.Combine(root, "saved.ORBITMAP");
        try
        {
            // Demo maps have no explicit basis, even when gravity alignment is enabled.
            var demo = new MapGeometry([new(1.25f, -2.5f, 3.75f, 0)], [new(-4, 5, -6)], true);
            RoundTrip(root, demo);

            // The viewer displays at most 40,000 points. Export must keep every original point.
            var points = Enumerable.Range(0, 40_003)
                .Select(i => new MapPoint(i / 37f, -i / 11f, MathF.BitIncrement(1f), int.MaxValue - i)).ToArray();
            var full = new MapGeometry(points, [], false, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
            RoundTrip(root, full);

            var canceled = new CancellationToken(true);
            Throws<OperationCanceledException>(() => MapSnapshot.Save(path, demo, canceled));
            Check(!File.Exists(path));
            Throws<ArgumentException>(() => MapSnapshot.Save(Path.Combine(root, "map_1.db"), demo));
            Throws<ArgumentNullException>(() => MapSnapshot.Save(path, null!));

            MapSnapshot.Save(path, demo);
            byte[] saved = File.ReadAllBytes(path);
            Throws<OperationCanceledException>(() => MapArchive.Read(path, canceled));
            Throws<OperationCanceledException>(() => MapSnapshot.Save(path, full, canceled));
            Check(saved.SequenceEqual(File.ReadAllBytes(path)));
            foreach (var invalid in new[]
            {
                demo with { Points = [] },
                demo with { Points = new MapPoint[250_001] },
                demo with { Cameras = new MapCamera[50_001] },
                demo with { Points = null! },
                demo with { Cameras = null! },
                demo with { Points = [null!] },
                demo with { Cameras = [null!] },
                demo with { Up = new Vector3(0, float.NaN, 0) },
                demo with { Points = [new(0, 0, 0, -1)] },
                demo with { Points = [new(0, float.PositiveInfinity, 0, 1)] },
                demo with { Cameras = [new(0, 0, float.NaN)] }
            })
            {
                Throws<InvalidDataException>(() => MapSnapshot.Save(path, invalid));
                Check(saved.SequenceEqual(File.ReadAllBytes(path)));
            }
            Check(Directory.GetFileSystemEntries(root).Single() == path);
            MapSnapshot.Save(path, full);
            SameGeometry(full, MapArchive.Read(path));
            Check(Directory.GetFileSystemEntries(root).Single() == path);
            CheckInvalidFiles(path, saved);
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(root);
        }
    }

    internal static void RoundTrip(string root, MapGeometry map)
    {
        string path = Path.Combine(root, "roundtrip" + MapSnapshot.Extension);
        try
        {
            MapSnapshot.Save(path, map);
            SameGeometry(map, MapArchive.Read(path));
            Check(new FileInfo(path).Length == Header + 16 * map.Points.Length + 12 * map.Cameras.Length + Digest);
        }
        finally { File.Delete(path); }
    }

    private static void SameGeometry(MapGeometry expected, MapGeometry actual)
    {
        Check(actual.GravityAligned == expected.GravityAligned);
        Check(actual.Right == expected.Right && actual.Up == expected.Up && actual.Back == expected.Back);
        Check(actual.Points.SequenceEqual(expected.Points));
        Check(actual.Cameras.SequenceEqual(expected.Cameras));
    }

    private static void CheckInvalidFiles(string path, byte[] saved)
    {
        // The fixture has one point and one camera. Validate the v1 layout independently.
        Check(saved.AsSpan(0, 8).SequenceEqual("ORBITMAP"u8));
        Check(ReadInt32LittleEndian(saved.AsSpan(8)) == 1 && ReadInt32LittleEndian(saved.AsSpan(12)) == 1);
        Check(ReadInt32LittleEndian(saved.AsSpan(16)) == 1 && ReadInt32LittleEndian(saved.AsSpan(20)) == 1);
        Check(ReadSingleLittleEndian(saved.AsSpan(Header)) == 1.25f);
        Check(ReadSingleLittleEndian(saved.AsSpan(Header + 16)) == -4f);
        Check(SHA256.HashData(saved.AsSpan(..^Digest)).AsSpan().SequenceEqual(saved.AsSpan(^Digest..)));

        void Reject(byte[] bytes)
        {
            File.WriteAllBytes(path, bytes);
            Throws<InvalidDataException>(() => MapArchive.Read(path));
        }

        foreach (int size in new[] { 0, 7, Header - 1, Header + 5, saved.Length - Digest, saved.Length - 1 })
            Reject(saved[..size]);
        Reject([.. saved, 0]);
        var corrupt = saved.ToArray();
        corrupt[Header] ^= 1;
        Reject(corrupt);

        // Construct malformed records with a matching digest to exercise structural checks.
        foreach (var (offset, value) in new[]
        {
            (0, 0), (8, 2), (12, 2), (16, 0), (16, 250_001), (16, 2), (20, -1), (20, 50_001),
            (24, BitConverter.SingleToInt32Bits(float.NaN)),
            (Header, BitConverter.SingleToInt32Bits(float.PositiveInfinity)),
            (Header + 12, -1), (Header + 16, BitConverter.SingleToInt32Bits(float.NaN))
        })
        {
            var bytes = saved.ToArray();
            WriteInt32LittleEndian(bytes.AsSpan(offset), value);
            SHA256.HashData(bytes.AsSpan(..^Digest), bytes.AsSpan(^Digest..));
            Reject(bytes);
        }
    }

    private static void Check(bool ok, [CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"MapSnapshotTests failed on line {line}.");
    }

    private static void Throws<T>(Action action, [CallerLineNumber] int line = 0) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"MapSnapshotTests expected {typeof(T).Name} on line {line}.");
    }
}
