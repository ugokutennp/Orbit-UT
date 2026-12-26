using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Orbit.Core;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct TrackerVertex(Vector3 Position, Vector3 Normal, Vector2 UV);

/// <summary>Reads the textured triangle/quad subset used by HTC's installed OpenVR model.</summary>
public static class TrackerMesh
{
    private const int MaxFileBytes = 8 * 1024 * 1024;
    private const int MaxAttributes = 150_000;
    private const int MaxTriangles = 200_000;

    public static TrackerVertex[] Load(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length is 0 or > MaxFileBytes)
            throw new InvalidDataException("The tracker model is empty or exceeds 8 MB.");

        using var reader = new StreamReader(file);
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var texCoords = new List<Vector2>();
        var output = new List<TrackerVertex>();
        int number = 0;
        while (reader.ReadLine() is { } line)
        {
            number++;
            if (line.Length > 4096) throw Invalid();
            int comment = line.IndexOf('#');
            if (comment >= 0) line = line[..comment];
            string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 0) continue;
            switch (fields[0])
            {
                case "v" when fields.Length == 4 && positions.Count < MaxAttributes:
                    positions.Add(new Vector3(Parse(fields[1]), Parse(fields[2]), Parse(fields[3])));
                    break;
                case "vn" when fields.Length == 4 && normals.Count < MaxAttributes:
                    var normal = new Vector3(Parse(fields[1]), Parse(fields[2]), Parse(fields[3]));
                    if (normal.LengthSquared() == 0) throw Invalid();
                    normals.Add(normal);
                    break;
                case "vt" when fields.Length == 3 && texCoords.Count < MaxAttributes:
                    // The texture origin changes. Positions, normals and winding stay in OpenVR space.
                    texCoords.Add(new Vector2(Parse(fields[1]), 1f - Parse(fields[2])));
                    break;
                case "f" when fields.Length is 4 or 5:
                    var a = Vertex(fields[1]);
                    var b = Vertex(fields[2]);
                    var c = Vertex(fields[3]);
                    Triangle(a, b, c);
                    if (fields.Length == 5) Triangle(a, c, Vertex(fields[4]));
                    break;
                case "g" or "o" or "s" or "usemtl" or "mtllib":
                    // Never open paths embedded in an OBJ.
                    break;
                default:
                    throw Invalid();
            }
        }
        if (output.Count == 0) throw new InvalidDataException("The tracker model has no textured faces.");
        return output.ToArray();

        InvalidDataException Invalid() => new($"Invalid or unsupported tracker model on line {number}.");

        float Parse(string value)
        {
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float result)
                || !float.IsFinite(result) || MathF.Abs(result) > 10_000) throw Invalid();
            return result;
        }

        int Index(string value, int count)
        {
            // OBJ positive indices are one-based. Negative indices are relative
            // to the most recently declared value of that same attribute.
            if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int index)
                || index == 0 || index > count || index < -count) throw Invalid();
            return index < 0 ? count + index : index - 1;
        }

        TrackerVertex Vertex(string token)
        {
            var parts = token.Split('/');
            if (parts.Length != 3) throw Invalid();
            return new TrackerVertex(positions[Index(parts[0], positions.Count)],
                normals[Index(parts[2], normals.Count)], texCoords[Index(parts[1], texCoords.Count)]);
        }

        void Triangle(TrackerVertex a, TrackerVertex b, TrackerVertex c)
        {
            if (output.Count >= 3 * MaxTriangles ||
                Vector3.Cross(b.Position - a.Position, c.Position - a.Position).LengthSquared() == 0)
                throw Invalid();
            output.Add(a);
            output.Add(b);
            output.Add(c);
        }
    }
}
