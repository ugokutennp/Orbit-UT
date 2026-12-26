using System.Formats.Tar;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Orbit.Core;

public sealed record MapPoint(float X, float Y, float Z, int Observations);
public sealed record MapCamera(float X, float Y, float Z);
public sealed record MapGeometry(MapPoint[] Points, MapCamera[] Cameras, bool GravityAligned,
    Vector3 Right = default, Vector3 Up = default, Vector3 Back = default);

/// <summary>Read local Orbit snapshots and geometry from HTC map diagnostics.</summary>
public static class MapArchive
{
    internal const int MaxPoints = 250_000;
    internal const int MaxCameras = 50_000;
    private const int MaxDatabase = 256 * 1024 * 1024;
    private const string InvalidMap = "This file does not contain a supported VIVE tracking map.";
    private const string TooLarge = "This tracking map exceeds the viewer's size limit.";

    public static MapGeometry Read(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        if (Path.GetExtension(path).Equals(MapSnapshot.Extension, StringComparison.OrdinalIgnoreCase))
            return MapSnapshot.Read(file, token);
        if (file.Length > 1024L * 1024 * 1024) throw new InvalidDataException(TooLarge);
        byte[] bytes;
        try
        {
            if (Path.GetExtension(path).Equals(".db", StringComparison.OrdinalIgnoreCase))
            {
                if (!MapName(Path.GetFileName(path))) throw new InvalidDataException("Select a map_<number>.db file.");
                bytes = ReadDatabase(file, file.Length, token);
            }
            else bytes = ReadDiagnostic(file, token);
        }
        catch (EndOfStreamException)
        {
            throw new InvalidDataException("The diagnostic is incomplete. Copy the file again.");
        }

        try { return Decode(bytes, token); }
        catch (EntryPointNotFoundException)
        {
            throw new NotSupportedException("This version of Windows SQLite cannot open a map in memory.");
        }
        finally { Array.Clear(bytes); }
    }

    private static bool MapName(string name) =>
        name.Length <= 27 && Regex.IsMatch(name, @"\Amap_[0-9]{1,20}\.db\z", RegexOptions.CultureInvariant);

    private static byte[] ReadDiagnostic(Stream file, CancellationToken token)
    {
        using var gzip = new GZipStream(file, CompressionMode.Decompress, leaveOpen: true);
        using var bounded = new BoundedStream(gzip, token);
        using var tar = new TarReader(bounded);
        byte[]? db = null;
        int count = 0;
        while (tar.GetNextEntry(copyData: false) is { } entry)
        {
            if (++count > 65_536) throw new InvalidDataException(TooLarge);
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
            // Never use an archive member name as a filesystem path. Skip images, other logs and links.
            string name = entry.Name;
            if (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
            if (name.StartsWith('/')) name = name[1..];
            if (name.StartsWith("data/hdlog/", StringComparison.Ordinal)) name = name["data/hdlog/".Length..];
            if (!name.StartsWith("mapdata/", StringComparison.Ordinal) || !MapName(name["mapdata/".Length..])) continue;
            if (db != null) throw new InvalidDataException("Multiple maps found. Open one map_<number>.db file at a time.");
            db = ReadDatabase(entry.DataStream ?? throw new InvalidDataException(InvalidMap), entry.Length, token);
        }
        return db ?? throw new InvalidDataException("No saved map found. Use a tracker diagnostic that includes a map.");
    }

    // TarReader skips unselected entries by reading through the non-seekable gzip stream.
    // Apply cancellation and the expanded size limit to these reads too.
    private sealed class BoundedStream(Stream source, CancellationToken token) : Stream
    {
        private long _total;
        public override int Read(Span<byte> buffer)
        {
            token.ThrowIfCancellationRequested();
            int size = source.Read(buffer[..Math.Min(buffer.Length, 65536)]);
            if ((_total += size) > 2L * 1024 * 1024 * 1024) throw new InvalidDataException(TooLarge);
            return size;
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private static byte[] ReadDatabase(Stream data, long length, CancellationToken token)
    {
        if (length > MaxDatabase) throw new InvalidDataException(TooLarge);
        if (length < 512) throw new InvalidDataException(InvalidMap);
        Span<byte> header = stackalloc byte[16];
        data.ReadExactly(header);
        if (!header.SequenceEqual("SQLite format 3\0"u8)) throw new InvalidDataException(InvalidMap);
        byte[] bytes = new byte[(int)length];
        header.CopyTo(bytes);
        for (int start = header.Length; start < bytes.Length; start += 65536)
        {
            token.ThrowIfCancellationRequested();
            data.ReadExactly(bytes.AsSpan(start, Math.Min(65536, bytes.Length - start)));
        }
        return bytes;
    }

    private static MapGeometry Decode(byte[] bytes, CancellationToken token)
    {
        // The in-memory handle never receives the user's path. SQLite borrows the pinned buffer
        // until the final statement and connection are closed, with no database or journal on disk.
        const int OpenReadOnly = 1, DeserializeReadOnly = 4;
        long deadline = Environment.TickCount64 + 15_000;
        Progress callback = _ => token.IsCancellationRequested || Environment.TickCount64 > deadline ? 1 : 0;
        nint db = 0;
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            Check(sqlite3_open_v2(":memory:", out db, OpenReadOnly, 0));
            Check(sqlite3_deserialize(db, "main", pin.AddrOfPinnedObject(), bytes.Length, bytes.Length, DeserializeReadOnly));
            sqlite3_limit(db, 0, 8 * 1024 * 1024); // SQLITE_LIMIT_LENGTH. Geometry blobs are 12–28 bytes.
            sqlite3_progress_handler(db, 4096, callback, 0);
            Check(sqlite3_exec(db, "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON; PRAGMA temp_store=MEMORY;", 0, 0, 0));
            return Geometry(db, token);
        }
        finally
        {
            if (db != 0) sqlite3_close_v2(db);
            GC.KeepAlive(callback);
            pin.Free();
        }

        void Check(int rc)
        {
            token.ThrowIfCancellationRequested();
            if (rc != 0) throw new InvalidDataException(InvalidMap);
        }
    }

    private static MapGeometry Geometry(nint db, CancellationToken token)
    {
        var right = Vector3.UnitX;
        var up = Vector3.UnitY;
        var back = Vector3.UnitZ;
        bool aligned = false;
        bool gravityTable = false;
        // Only ordinary HTC tables. Do not execute views or query virtual tables from a file.
        Query("""
            SELECT count(*), sum(name='Map_mat') FROM sqlite_master
            WHERE type='table' AND sql LIKE 'CREATE TABLE %'
            AND name IN ('Map_mat','MapPoint_main','MapPoint_mat','KeyFrame_container','KeyFrame_main')
            """, row =>
        {
            gravityTable = sqlite3_column_int64(row, 1) == 1;
            if (sqlite3_column_int64(row, 0) != (gravityTable ? 5 : 4)) throw new InvalidDataException(InvalidMap);
        });

        if (gravityTable)
            Query("""
                SELECT data FROM Map_mat WHERE name='IMU_INFO_gravity_C0' AND rows*cols=3
                AND ((type=5 AND length(data)=12) OR (type=6 AND length(data)=24)) LIMIT 1
                """, row =>
            {
                Vector3 gravity = Vector(row);
                if (gravity.Length() is not (> 9 and < 11)) return;
                up = -Vector3.Normalize(gravity);
                right = Vector3.Normalize(Vector3.Cross(up, MathF.Abs(up.Z) < .999f ? -Vector3.UnitZ : Vector3.UnitX));
                back = Vector3.Cross(right, up);
                aligned = true;
            });

        var points = new List<MapPoint>();
        Query("""
            SELECT w.data, p.nObs FROM MapPoint_main p JOIN MapPoint_mat w
            ON w.deviceId=p.deviceId AND w.mnId=p.mnId
            WHERE p.mbBad=0 AND w.name='mWorldPos' AND w.type=5 AND w.rows*w.cols=3 AND length(w.data)=12
            """, row =>
        {
            if (points.Count == MaxPoints) throw new InvalidDataException(TooLarge);
            Vector3 p = Project(Vector(row));
            long obs = sqlite3_column_int64(row, 1);
            if (Finite(p) && obs is >= 0 and <= int.MaxValue)
                points.Add(new(p.X, p.Y, p.Z, (int)obs));
        });
        if (points.Count == 0) throw new InvalidDataException("No active landmarks found in this tracking map.");

        var cameras = new List<MapCamera>();
        var pose = new float[7];
        Query("""
            SELECT p.data FROM KeyFrame_container p JOIN KeyFrame_main k
            ON k.deviceId=p.deviceId AND k.mnId=p.mnId
            WHERE k.mbBad=0 AND p.name='mTcw_0' AND length(p.data)=28
            """, row =>
        {
            if (cameras.Count == MaxCameras) throw new InvalidDataException(TooLarge);
            Marshal.Copy(Blob(row, 28), pose, 0, pose.Length);
            var rotation = new Quaternion(pose[0], pose[1], pose[2], pose[3]);
            if (rotation.LengthSquared() is not (> .5f and < 1.5f)) return;
            // mTcw is world -> camera. Camera center in world coordinates is -R^T t.
            var translation = new Vector3(pose[4], pose[5], pose[6]);
            Vector3 p = Project(Vector3.Transform(-translation, Quaternion.Conjugate(Quaternion.Normalize(rotation))));
            if (Finite(p)) cameras.Add(new(p.X, p.Y, p.Z));
        });
        return new(points.ToArray(), cameras.ToArray(), aligned, right, up, back);

        Vector3 Project(Vector3 v) => new(Vector3.Dot(v, right), Vector3.Dot(v, up), Vector3.Dot(v, back));
        static bool Finite(Vector3 v) => float.IsFinite(v.LengthSquared());

        void Query(string sql, Action<nint> read)
        {
            token.ThrowIfCancellationRequested();
            int rc = sqlite3_prepare_v2(db, sql, -1, out nint statement, 0);
            try
            {
                if (rc != 0 || statement == 0) throw new InvalidDataException(InvalidMap);
                while ((rc = sqlite3_step(statement)) == 100) // SQLITE_ROW
                {
                    token.ThrowIfCancellationRequested();
                    read(statement);
                }
                token.ThrowIfCancellationRequested();
                if (rc != 101) throw new InvalidDataException(InvalidMap); // SQLITE_DONE
            }
            finally { if (statement != 0) sqlite3_finalize(statement); }
        }
    }

    private static nint Blob(nint row, int length)
    {
        if (sqlite3_column_type(row, 0) != 4 || sqlite3_column_bytes(row, 0) != length)
            throw new InvalidDataException(InvalidMap);
        nint data = sqlite3_column_blob(row, 0);
        return data == 0 ? throw new InvalidDataException(InvalidMap) : data;
    }

    private static Vector3 Vector(nint row)
    {
        if (sqlite3_column_bytes(row, 0) == 24)
        {
            nint doubles = Blob(row, 24);
            float DoubleAt(int i) => (float)BitConverter.Int64BitsToDouble(Marshal.ReadInt64(doubles, i));
            return new(DoubleAt(0), DoubleAt(8), DoubleAt(16));
        }
        nint floats = Blob(row, 12);
        float FloatAt(int i) => BitConverter.Int32BitsToSingle(Marshal.ReadInt32(floats, i));
        return new(FloatAt(0), FloatAt(4), FloatAt(8));
    }

    private const string Library = "winsqlite3.dll";
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Progress(nint context);
    [DllImport(Library)] private static extern int sqlite3_open_v2(string name, out nint db, int flags, nint vfs);
    [DllImport(Library)] private static extern int sqlite3_deserialize(nint db, string schema, nint data, long length, long size, int flags);
    [DllImport(Library)] private static extern int sqlite3_close_v2(nint db);
    [DllImport(Library)] private static extern int sqlite3_limit(nint db, int id, int value);
    [DllImport(Library)] private static extern void sqlite3_progress_handler(nint db, int interval, Progress progress, nint context);
    [DllImport(Library)] private static extern int sqlite3_exec(nint db, string sql, nint callback, nint arg, nint error);
    [DllImport(Library)] private static extern int sqlite3_prepare_v2(nint db, string sql, int bytes, out nint statement, nint tail);
    [DllImport(Library)] private static extern int sqlite3_step(nint statement);
    [DllImport(Library)] private static extern int sqlite3_finalize(nint statement);
    [DllImport(Library)] private static extern int sqlite3_column_type(nint statement, int i);
    [DllImport(Library)] private static extern int sqlite3_column_bytes(nint statement, int i);
    [DllImport(Library)] private static extern nint sqlite3_column_blob(nint statement, int i);
    [DllImport(Library)] private static extern long sqlite3_column_int64(nint statement, int i);
}
