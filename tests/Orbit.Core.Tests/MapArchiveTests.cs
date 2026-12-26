using System.Formats.Tar;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Orbit.Core;

internal static class MapArchiveTests
{
    // All data is synthetic. No device, installed HTC software, or user map is used.
    public static void Run()
    {
        if (!OperatingSystem.IsWindows()) return;
        string root = Directory.CreateTempSubdirectory("OrbitMapTest-").FullName;
        string path = Path.Combine(root, "map_12.db");
        string archive = Path.Combine(root, "hdlog.tgz");
        try
        {
            Execute(path, $"""
                CREATE TABLE MapPoint_main(deviceId, mnId, mbBad, nObs);
                CREATE TABLE MapPoint_mat(deviceId, mnId, name, type, rows, cols, data);
                CREATE TABLE KeyFrame_main(deviceId, mnId, mbBad);
                CREATE TABLE KeyFrame_container(deviceId, mnId, name, data);
                INSERT INTO MapPoint_main VALUES(1,1,0,7),(2,1,0,3),(1,2,1,99),(2,2,0,42);
                INSERT INTO MapPoint_mat VALUES
                    (1,1,'mWorldPos',5,3,1,{Floats(1,2,3)}),
                    (2,1,'mWorldPos',5,3,1,{Floats(4,5,6)}),
                    (1,2,'mWorldPos',5,3,1,{Floats(9,9,9)}),
                    (2,2,'mWorldPos',5,3,1,{Floats(float.NaN,1,2)}),
                    (1,1,'mNormalVector',5,3,1,{Floats(1,0,0)});
                INSERT INTO KeyFrame_main VALUES(1,5,0),(2,5,1);
                INSERT INTO KeyFrame_container VALUES
                    (1,5,'mTcw_0',{Floats(0,0,.70710677f,.70710677f,2,3,4)}),
                    (1,5,'mTcw_1',{Floats(0,0,0,1,0,0,0)}),
                    (2,5,'mTcw_0',{Floats(0,0,0,1,5,5,5)});
                """);
            var raw = MapArchive.Read(path);
            Check(!raw.GravityAligned && raw.Right == Vector3.UnitX && raw.Up == Vector3.UnitY && raw.Back == Vector3.UnitZ);
            Check(raw.Points.Length == 2 && raw.Points.Contains(new MapPoint(1, 2, 3, 7)) &&
                raw.Points.Contains(new MapPoint(4, 5, 6, 3)));
            var camera = raw.Cameras.Single();
            Check(Vector3.Distance(new(camera.X, camera.Y, camera.Z), new(-3, 2, -4)) < 1e-5f);

            Execute(path, $"""
                CREATE TABLE Map_mat(name,type,rows,cols,data);
                INSERT INTO Map_mat VALUES('IMU_INFO_gravity_C0',5,3,1,{Floats(0,9.81f,0)});
                """);
            var data = File.ReadAllBytes(path);
            var original = MapArchive.Read(path);
            Check(original.GravityAligned && original.Up == -Vector3.UnitY);
            Check(original.Points.Contains(new MapPoint(1, -2, -3, 7)));
            Check(File.ReadAllBytes(path).SequenceEqual(data));
            const string member = "data/hdlog/mapdata/map_12.db";
            Pack("data/hdlog/mapdata/kf_12.db", "../mapdata/map_34.db", member, "unrelated.log");
            var loaded = MapArchive.Read(archive);
            Check(loaded.Points.SequenceEqual(original.Points) && loaded.Cameras.SequenceEqual(original.Cameras));
            Check(Directory.GetFiles(root).Length == 2);
            // Save the decoded diagnostic, without carrying along its SQLite tables or unrelated members.
            MapSnapshotTests.RoundTrip(root, loaded);
            Check(File.ReadAllBytes(path).SequenceEqual(data));
            Throws<OperationCanceledException>(() => MapArchive.Read(archive, new CancellationToken(true)));
            Pack(member, "data/hdlog/mapdata/map_13.db");
            Throws<InvalidDataException>(() => MapArchive.Read(archive));
            Pack("data/hdlog/mapdata/kf_12.db", "../mapdata/map_12.db", "mapdata/../map_12.db");
            Throws<InvalidDataException>(() => MapArchive.Read(archive));
            // Some firmware emits a 64-bit gravity vector. The usual horizontal reference
            // is degenerate when gravity is parallel to the camera's optical axis.
            double[] vertical = [0, 0, 9.81];
            string hex = Convert.ToHexString(MemoryMarshal.AsBytes(vertical.AsSpan()));
            Execute(path, $"UPDATE Map_mat SET type=6, data=X'{hex}';");
            var tilted = MapArchive.Read(path);
            Check(tilted.GravityAligned && tilted.Up == -Vector3.UnitZ);
            Check(MathF.Abs(Vector3.Dot(Vector3.Cross(tilted.Right, tilted.Up), tilted.Back) - 1) < 1e-5f);
            Check(tilted.Points.Any(p => p.Y == -3 && p.Observations == 7));
            MapSnapshotTests.RoundTrip(root, tilted);
            Execute(path, "UPDATE Map_mat SET data=zeroblob(24);");
            Check(!MapArchive.Read(path).GravityAligned);
            Execute(path, "UPDATE MapPoint_main SET mbBad=1;");
            Throws<InvalidDataException>(() => MapArchive.Read(path));
            File.WriteAllBytes(path, new byte[1024]);
            Throws<InvalidDataException>(() => MapArchive.Read(path));

            void Pack(params string[] names)
            {
                using var stream = File.Create(archive);
                using var gzip = new GZipStream(stream, CompressionLevel.Fastest);
                using var writer = new TarWriter(gzip, TarEntryFormat.Gnu);
                foreach (string name in names)
                {
                    using var input = new MemoryStream(name.Contains("kf_") ? new byte[130_100] : data);
                    writer.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, name) { DataStream = input });
                }
            }
        }
        finally
        {
            File.Delete(path);
            File.Delete(archive);
            Directory.Delete(root);
        }
    }

    private static string Floats(params float[] values) =>
        "X'" + Convert.ToHexString(MemoryMarshal.AsBytes(values.AsSpan())) + "'";

    private static void Check(bool value, [CallerLineNumber] int line = 0)
    {
        if (!value) throw new Exception($"MapArchiveTests failed on line {line}.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private static void Execute(string path, string sql)
    {
        int rc = sqlite3_open_v2(path, out nint db, 6, 0);
        try
        {
            Check(rc == 0);
            Check(sqlite3_exec(db, sql, 0, 0, 0) == 0);
        }
        finally { if (db != 0) sqlite3_close_v2(db); }
    }

    [DllImport("winsqlite3.dll")] private static extern int sqlite3_open_v2(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, out nint db, int flags, nint vfs);
    [DllImport("winsqlite3.dll")] private static extern int sqlite3_exec(
        nint db, string sql, nint callback, nint arg, nint error);
    [DllImport("winsqlite3.dll")] private static extern int sqlite3_close_v2(nint db);
}
