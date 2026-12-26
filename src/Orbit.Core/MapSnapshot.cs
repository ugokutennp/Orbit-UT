using System.Numerics;
using System.Security.Cryptography;

namespace Orbit.Core;

/// <summary>Geometry only. Snapshots contain no tracker IDs, images or HTC files.</summary>
public static class MapSnapshot
{
    public const string Extension = ".orbitmap";

    // Little-endian v1: magic, four Int32s (version, flags, counts), three XYZ axes,
    // XYZ landmarks with Int32 observations, XYZ camera centers, then a SHA-256 checksum.
    private static ReadOnlySpan<byte> Magic => "ORBITMAP"u8;
    private const int Version = 1, HeaderSize = 60, DigestSize = SHA256.HashSizeInBytes;
    private const int ChunkSize = 64 * 1024;

    public static void Save(string path, MapGeometry map, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(map);
        string destination = Path.GetFullPath(path);
        if (!Path.GetExtension(destination).Equals(Extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a file name ending in .orbitmap.", nameof(path));
        if (map.Points == null || map.Cameras == null) throw Invalid();

        var bytes = new byte[Size(map.Points.Length, map.Cameras.Length)];
        try
        {
            using (var writer = new BinaryWriter(new MemoryStream(bytes)))
            {
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write(map.GravityAligned ? 1 : 0);
                writer.Write(map.Points.Length);
                writer.Write(map.Cameras.Length);
                WriteVector(map.Right);
                WriteVector(map.Up);
                WriteVector(map.Back);
                foreach (var point in map.Points)
                {
                    token.ThrowIfCancellationRequested();
                    if (point == null || point.Observations < 0) throw Invalid();
                    WriteVector(new(point.X, point.Y, point.Z));
                    writer.Write(point.Observations);
                }
                foreach (var camera in map.Cameras)
                {
                    token.ThrowIfCancellationRequested();
                    if (camera == null) throw Invalid();
                    WriteVector(new(camera.X, camera.Y, camera.Z));
                }

                void WriteVector(Vector3 v)
                {
                    Validate(v);
                    writer.Write(v.X);
                    writer.Write(v.Y);
                    writer.Write(v.Z);
                }
            }
            SHA256.HashData(bytes.AsSpan(..^DigestSize), bytes.AsSpan(^DigestSize..));
            Commit(destination, bytes, token);
        }
        finally { Array.Clear(bytes); }
    }

    private static void Commit(string destination, byte[] bytes, CancellationToken token)
    {
        // A sibling allows one rename after the complete file has reached disk.
        string temp = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetRandomFileName());
        bool created = false;
        try
        {
            token.ThrowIfCancellationRequested();
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                for (int offset = 0; offset < bytes.Length; offset += ChunkSize)
                {
                    token.ThrowIfCancellationRequested();
                    output.Write(bytes, offset, Math.Min(ChunkSize, bytes.Length - offset));
                }
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite: true);
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }

    internal static MapGeometry Read(Stream file, CancellationToken token)
    {
        long length = file.Length;
        if (length < Size(1, 0) || length > Size(MapArchive.MaxPoints, MapArchive.MaxCameras))
            throw Invalid();
        var bytes = new byte[(int)length];
        try
        {
            for (int offset = 0; offset < bytes.Length; offset += ChunkSize)
            {
                token.ThrowIfCancellationRequested();
                file.ReadExactly(bytes, offset, Math.Min(ChunkSize, bytes.Length - offset));
            }
            if (file.ReadByte() != -1 || !bytes.AsSpan(0, Magic.Length).SequenceEqual(Magic)) throw Invalid();
            var checksum = SHA256.HashData(bytes.AsSpan(..^DigestSize));
            if (!bytes.AsSpan(^DigestSize..).SequenceEqual(checksum)) throw Invalid();

            using var reader = new BinaryReader(new MemoryStream(bytes, writable: false));
            reader.BaseStream.Position = Magic.Length;
            if (reader.ReadInt32() != Version)
                throw new InvalidDataException("This Orbit UT map version is unsupported.");
            int flags = reader.ReadInt32(), pointCount = reader.ReadInt32(), cameraCount = reader.ReadInt32();
            if (flags is not (0 or 1) || Size(pointCount, cameraCount) != length) throw Invalid();

            Vector3 right = ReadVector(), up = ReadVector(), back = ReadVector();
            var points = new MapPoint[pointCount];
            for (int i = 0; i < points.Length; i++)
            {
                Vector3 p = ReadVector();
                int observations = reader.ReadInt32();
                if (observations < 0) throw Invalid();
                points[i] = new(p.X, p.Y, p.Z, observations);
            }
            var cameras = new MapCamera[cameraCount];
            for (int i = 0; i < cameras.Length; i++)
            {
                Vector3 p = ReadVector();
                cameras[i] = new(p.X, p.Y, p.Z);
            }
            return new(points, cameras, flags == 1, right, up, back);

            Vector3 ReadVector()
            {
                token.ThrowIfCancellationRequested();
                Vector3 v = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                Validate(v);
                return v;
            }
        }
        catch (EndOfStreamException) { throw Invalid(); }
        finally { Array.Clear(bytes); }
    }

    private static int Size(int points, int cameras)
    {
        if (points is < 1 or > MapArchive.MaxPoints || cameras is < 0 or > MapArchive.MaxCameras)
            throw Invalid();
        return HeaderSize + points * 16 + cameras * 12 + DigestSize;
    }

    private static void Validate(Vector3 vector)
    {
        if (!float.IsFinite(vector.LengthSquared())) throw Invalid();
    }

    private static InvalidDataException Invalid() => new("Invalid or incomplete Orbit UT map snapshot.");
}
