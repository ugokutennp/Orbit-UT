using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Orbit.Core;

// Synthetic OBJ only. Tests never depend on an installed driver or a real tracker.
internal static class TrackerMeshTests
{
    public static void Run()
    {
        const string attrs = """
            # Test model
            mtllib not-an-actual-file.mtl
            g frame
            o face
            s off
            usemtl blank
            v  0 0 0
            v  0.05 0 0
            v  5e-2 0.025 0
            v  0 0.025 0
            vt 0.2 0.75
            vt 0.7 0.75
            vt 0.7 0.25
            vt 0.2 0.25
            vn 0 0 1
            vn 0 0.6 0.8
            """;
        const string tri = "f 1/1/1 2/2/1 3/3/1";
        string path = Path.GetTempFileName();
        try
        {
            TrackerVertex[] Read(string body)
            {
                File.WriteAllText(path, body);
                return TrackerMesh.Load(path);
            }

            void Reject(string text, [CallerLineNumber] int line = 0)
            {
                try { Read(text); }
                catch (InvalidDataException) { return; }
                throw new Exception($"Expected invalid tracker mesh on test line {line}");
            }

            var quad = Read(attrs + "\n\t" + tri + " 4/4/2 # two faces");
            Check(quad.Length == 6 && Marshal.SizeOf<TrackerVertex>() == 32);
            Check(quad[0] == quad[3] && quad[2] == quad[4]);
            Check(quad[0].UV == new Vector2(.2f, .25f));
            Check(quad[2].Position == new Vector3(.05f, .025f, 0f));
            Check(quad[5].Normal == new Vector3(0f, .6f, .8f));
            Check(MemoryMarshal.Cast<TrackerVertex, float>(quad.AsSpan(5, 1))
                .SequenceEqual([0, .025f, 0, 0, .6f, .8f, .2f, .75f]));
            for (int i = 0; i < quad.Length; i += 3)
            {
                Vector3 edge = quad[i + 1].Position - quad[i].Position;
                Vector3 other = quad[i + 2].Position - quad[i].Position;
                Check(Vector3.Dot(Vector3.Cross(edge, other), quad[i].Normal) > 0);
            }
            var relative = Read(attrs + "\nf -4/-4/-2 -3/-3/-2 -2/-2/-2");
            Check(relative.SequenceEqual(quad.Take(3)));
            Check(Read(attrs + "\nf 1/4/2 2/2/1 3/3/1")[0].UV == quad[5].UV);

            Reject("");
            Reject(attrs);
            Reject(attrs + "\nf 0/1/1 2/2/1 3/3/1");
            Reject(attrs + "\nf 1//1 2/2/1 3/3/1");
            Reject(attrs + "\nf 1/5/1 2/2/1 3/3/1");
            Reject(attrs + "\nf 1/1/-3 2/2/1 3/3/1");
            Reject(attrs + "\nf 1/1/1 1/1/1 3/3/1");
            Reject(attrs + "\n" + tri + " 4/4/1 1/1/1");
            Reject(attrs + "\n" + tri + "\nunknown 1 2");
            Reject(attrs + "\n" + tri + "\nv NaN 0 0");
            Reject(attrs + "\n" + tri + "\nvt 1e200 0");
            Reject(attrs + "\n" + tri + "\nvn 0 0 0");
            Reject(attrs + "\n" + tri + "\n#" + new string('a', 4200));
        }
        finally { File.Delete(path); }
    }

    private static void Check(bool ok, [CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"TrackerMeshTests failed on line {line}");
    }
}
