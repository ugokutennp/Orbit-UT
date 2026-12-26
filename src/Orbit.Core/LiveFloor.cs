using System.Numerics;

namespace Orbit.Core;

/// <summary>A fixed display plane in the current Tracker Server coordinate system.</summary>
public struct LiveFloor
{
    private DateTime? _serverStarted;
    private float _height;

    // One-based label as shown in Live. Zero means the grid still follows camera framing.
    public int TrackerNumber { get; private set; }

    public readonly float GridHeight(float referenceHeight) =>
        TrackerNumber == 0 ? referenceHeight : _height;

    // The pipe reconnects when Live reopens. Only a new server means a new coordinate system.
    public bool ObserveServer(TrackerSnapshot? state)
    {
        if (state?.ServerStarted is not DateTime started) return false;
        bool changed = _serverStarted.HasValue && _serverStarted != started;
        _serverStarted = started;
        if (changed) Clear();
        return changed;
    }

    public void Clear()
    {
        TrackerNumber = 0;
        _height = 0;
    }

    // Only use slots matched to fresh poses in this sample. Other slots retain old positions.
    public bool TryCapture(ReadOnlySpan<Vector3> positions, int visibleMask)
    {
        float lowest = float.PositiveInfinity;
        int source = -1;
        for (int i = 0; i < Math.Min(5, positions.Length); i++)
        {
            if ((visibleMask & (1 << i)) == 0) continue;
            var p = positions[i];
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z) || p.Y >= lowest) continue;
            source = i;
            lowest = p.Y;
        }
        if (source < 0) return false;
        TrackerNumber = source + 1;
        _height = lowest;
        return true;
    }
}
