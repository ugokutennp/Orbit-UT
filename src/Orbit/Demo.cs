using Orbit.Core;
using System.Numerics;

namespace Orbit;

// Isolated UI preview for contributors. No device actions or config reads.
internal static class Demo
{
    // Match the raw HTC orientation used by desktop and dashboard renderers.
    internal static (Vector3 Position, Quaternion Orientation) Pose(int index, float t)
    {
        Quaternion turn = new(1,0,0,0);
        return index == 0
            ? (new(-.23f,.89f,.04f), Quaternion.CreateFromYawPitchRoll(-.28f+.32f*MathF.Sin(t),.64f,.16f)*turn)
            : (new(.22f,.95f,-.05f), Quaternion.CreateFromYawPitchRoll(.8f,.25f+.24f*MathF.Sin(t*1.3f),-.3f)*turn);
    }

    internal static MapGeometry Map()
    {
        var rng = new Random(37);
        float R() => rng.NextSingle() - .5f;
        var points = new List<MapPoint>();
        for (int i=0;i<880;i++)
        {
            float x=R()*4, y=R()*2.4f, z=R()*3;
            if (i<300) z=-1.5f;
            else if (i<550) x=-2;
            else if (i<740) y=-1.2f;
            else { x=x*.38f+.72f; y=-.46f; z=z*.35f-.71f; }
            points.Add(new(x,y,z, rng.Next(1, i<480 ? 9 : 6)));
        }
        var frames=Enumerable.Range(0,76).Select(i=>new MapCamera(.38f*MathF.Cos(i*.15f), R()*.44f,
            .36f*MathF.Sin(i*.15f))).ToArray();
        return new(points.ToArray(),frames,true);
    }

    public static readonly TrackerSnapshot Snapshot = new(false, true, true,
    [
        new("SAMPLE-1001", "Tracker 1", 0, true, true, 92, false, null)
            { Slot = 0, IsHost = false, HasMap = true, MapStatus = 6, MapState = 2 },
        new("SAMPLE-1002", "Tracker 2", 1, true, true, 74, false, null)
            { Slot = 1, IsHost = true, HasMap = true, MapStatus = 6, MapState = 0 },
        new("SAMPLE-1003", "Tracker 3", 2, true, false, 18, false, null)
            { Slot = 2, IsHost = false, HasMap = true, MapStatus = 1, MapState = 1 },
        new("SAMPLE-1004", "Tracker 4", 3, false, null, null, false, null)
            { Slot = 3, Searching = true },
    ], null) { FreeSlotMask = 16, PairingMask = 0, RegisteredSlotMask = 15 };
}
