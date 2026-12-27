using Orbit.Core;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Threading.Channels;

namespace Orbit;

// The pipe has one writer. State and command replies take priority. Sample a
// fresh pose after draining them, so motion can never fill the message queue.
internal sealed class DashboardPipe
{
    private readonly Channel<(string Message, int Revision)> _messages = Channel.CreateBounded<(string, int)>(new BoundedChannelOptions(8)
    {
        SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest
    });
    internal volatile DashboardFeed? Live;

    internal void TryWrite(string message, int revision = 0) => _messages.Writer.TryWrite((message, revision));
    internal void Complete()
    {
        Live = null;
        _messages.Writer.TryComplete();
    }

    internal async Task WriteAsync(StreamWriter input, CancellationToken stop)
    {
        PeriodicTimer? timer = null;
        try
        {
            input.NewLine = "\n";
            input.AutoFlush = true;
            var buffer = new StringBuilder(512);
            var reader = _messages.Reader;
            var active = TimeSpan.FromMilliseconds(16);
            var idle = TimeSpan.FromMilliseconds(125);
            int publishedRevision = 0;
            while (!stop.IsCancellationRequested)
            {
                while (reader.TryRead(out var message))
                {
                    await input.WriteLineAsync(message.Message.AsMemory(), stop);
                    if (message.Revision != 0) publishedRevision = message.Revision;
                }
                if (reader.Completion.IsCompleted) break;

                // A state publication wakes the writer when Live opens. Do
                // not send poses before their matching inventory is written.
                if (Live is not { } source || source.Revision != publishedRevision)
                {
                    timer?.Dispose();
                    timer = null;
                    if (!await reader.WaitToReadAsync(stop)) break;
                    continue;
                }
                bool tracked = source.Encode(buffer);
                if (!ReferenceEquals(source, Live)) continue;
                await input.WriteLineAsync(buffer.ToString().AsMemory(), stop);
                var period = tracked ? active : idle;
                timer ??= new PeriodicTimer(period);
                if (timer.Period != period) timer.Period = period;
                if (!await timer.WaitForNextTickAsync(stop)) break;
            }
        }
        catch (IOException) { } // The other end closes on SteamVR shutdown or preview close.
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { timer?.Dispose(); }
    }
}

// All desktop state captured here is immutable. Only numbered poses in HTC
// coordinates cross the pipe. Model rotation is applied at render time.
internal sealed record DashboardFeed(int Revision, DashboardState State, TrackerPoseFeed? Feed, float? Floor, int FloorTracker)
{
    internal bool Encode(StringBuilder line)
    {
        Span<Vector3> positions = stackalloc Vector3[5];
        Span<Quaternion> orientations = stackalloc Quaternion[5];
        int seen = ReadPoses(positions, orientations, out int session);
        line.Clear();
        line.Append(CultureInfo.InvariantCulture, $"poses {Revision} {session} ");
        if (Floor is float floor && float.IsFinite(floor)) line.Append(CultureInfo.InvariantCulture, $"{floor:R}");
        else line.Append('-');
        line.Append(' ').Append((char)('0' + BitOperations.PopCount((uint)seen)));
        for (int index = 0; index < 5; ++index)
        {
            if ((seen & (1 << index)) == 0) continue;
            var p = positions[index];
            var q = orientations[index];
            line.Append(CultureInfo.InvariantCulture, $" {index+1} {p.X:R} {p.Y:R} {p.Z:R} {q.X:R} {q.Y:R} {q.Z:R} {q.W:R}");
        }
        if (Floor.HasValue && FloorTracker is >= 1 and <= 5) line.Append(' ').Append((char)('0' + FloorTracker));
        return seen != 0;
    }

    // Re-sample on click. Never accept a height or a tracker number from the helper.
    internal int SampleFloor(int expectedSession, Span<Vector3> positions)
    {
        Span<Quaternion> orientations = stackalloc Quaternion[5];
        int seen = ReadPoses(positions, orientations, out int session);
        return session > 0 && session == expectedSession ? seen : 0;
    }

    private int ReadPoses(Span<Vector3> positions, Span<Quaternion> orientations, out int session)
    {
        var frame = State.Demo ? null : Feed?.Sample();
        session = State.Demo ? 1 : frame?.Session ?? 0;
        if (State.Data is not { ServerRunning: true } data || data.DongleConnected == false ||
            data.Trackers.Count > 5 || (!State.Demo && (frame == null || session <= 0 ||
            Environment.TickCount64 - frame.Tick is < 0 or > 750))) return 0;

        int seen = 0;
        float time = (Environment.TickCount64 % 360000) / 1000f;
        for (int i = 0; i < data.Trackers.Count; ++i)
        {
            var device = data.Trackers[i];
            int index = device.DisplayIndex;
            if (!device.Connected || device.Tracking == false || (uint)index >= 5 ||
                (seen & (1 << index)) != 0) continue;
            Vector3 p;
            Quaternion q;
            if (State.Demo)
            {
                if (index >= 2) continue;
                (p, q) = Demo.Pose(index, time);
            }
            else
            {
                var poses = frame!.Poses;
                int j = 0;
                while (j < poses.Length &&
                    !string.Equals(poses[j].Serial, device.Serial, StringComparison.OrdinalIgnoreCase)) ++j;
                if (j == poses.Length) continue;
                p = poses[j].Position;
                q = poses[j].Orientation;
            }
            if (!float.IsFinite(p.LengthSquared()) || q.LengthSquared() is not (>= .25f and <= 4f)) continue;
            positions[index] = p;
            orientations[index] = q;
            seen |= 1 << index;
        }
        return seen;
    }
}
