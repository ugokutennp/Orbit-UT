using System.IO.Pipes;
using System.Numerics;
using System.Security.Principal;
using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Orbit.Core;

public readonly record struct LivePose(string Serial, Vector3 Position)
{
    /// <summary>Unit orientation in the HTC pipe's XYZW frame, before model-specific offsets.</summary>
    public Quaternion Orientation { get; init; } = Quaternion.Identity;
}
public sealed record PositionFrame(LivePose[] Poses, string Note, int Session, long Tick);

/// <summary>
/// Temporary subscription to the local HTC Tracker service. Opening the viewer never starts
/// a server. The only outgoing messages enumerate trackers and request position updates.
/// </summary>
public sealed class TrackerPoseFeed : IDisposable
{
    private static int _nextSession;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private NamedPipeClientStream? _pipe;
    private PoseStream? _current;
    private string _note = "Connecting to the Tracker service…";
    private bool _disposed;

    public TrackerPoseFeed() => _worker = Task.Run(() => RunAsync(_stop.Token));

    public PositionFrame Sample()
    {
        lock (_gate)
        {
            long now = Environment.TickCount64;
            return _current?.Snapshot(now) ?? new([], _note, 0, now);
        }
    }

    private async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            string note = "Waiting for the Tracker service…";
            try
            {
                using var pipe = new NamedPipeClientStream(".", "TrackerNamedPipe",
                    PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
                lock (_gate)
                {
                    if (_disposed) return;
                    _pipe = pipe;
                }
                await pipe.ConnectAsync(350, stop);
                await ListenAsync(pipe, stop);
            }
            catch (InvalidDataException) { note = "Unexpected Tracker service response."; }
            catch (UnauthorizedAccessException) { note = "Tracker service access denied."; }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException
                or InvalidOperationException) { }
            finally
            {
                lock (_gate)
                {
                    _pipe = null;
                    _current = null;
                    if (!_disposed) _note = note;
                }
            }
            if (!stop.IsCancellationRequested) await Task.Delay(2000, stop);
        }
    }

    private async Task ListenAsync(NamedPipeClientStream pipe, CancellationToken stop)
    {
        var stream = new PoseStream(Interlocked.Increment(ref _nextSession));
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task<int>? read = null;
        Task poll = Task.CompletedTask;
        try
        {
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                if (poll.IsCompleted)
                {
                    await SendAsync(stream.Enumerate());
                    poll = Task.Delay(3000, stop);
                }

                // Keep exactly one pending read, even when there are no trackers. A quiet
                // connection must still be polled for new devices without reopening the pipe.
                read ??= pipe.ReadAsync(stream.Free, pending.Token).AsTask();
                if (!read.IsCompleted)
                {
                    await Task.WhenAny(read, poll);
                    if (!read.IsCompleted) continue;
                }
                int count = await read;
                read = null;
                if (count == 0) throw new EndOfStreamException();

                byte[][] requests;
                lock (_gate)
                {
                    if (_disposed) return;
                    requests = stream.Receive(count, Environment.TickCount64);
                    if (stream.Connected) _current = stream;
                }
                foreach (byte[] request in requests) await SendAsync(request);
            }
        }
        finally
        {
            pending.Cancel();
            if (read != null) await ((Task)read).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task SendAsync(byte[] request)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(1000);
            await pipe.WriteAsync(request.AsMemory(), timeout.Token);
        }
    }

    public void Dispose()
    {
        NamedPipeClientStream? pipe;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _current = null;
            _note = "Live positions stopped.";
            pipe = _pipe;
        }
        _stop.Cancel();
        pipe?.Dispose();
        _ = _worker.ContinueWith(_ => _stop.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}

// Local pipe protocol used by the previous desktop viewer. A read may contain parts of a
// header, several poses, or subscription acknowledgements interleaved with older poses.
internal sealed class PoseStream(int session)
{
    private const int Header = 20, MaximumPayload = 4096;
    private const uint List = 0x17, Subscribe = 0x15, Pose = 3;
    private static readonly string[] LiveNotes =
    [
        "Waiting for valid tracker positions…", "1 live tracker", "2 live trackers",
        "3 live trackers", "4 live trackers", "5 live trackers"
    ];
    private readonly byte[] _buffer = new byte[32 * 1024];
    private int _used;
    private bool _listing;
    private readonly Dictionary<string, Tracker> _trackers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ulong, Tracker> _handles = [];

    private sealed class Tracker(string serial)
    {
        internal readonly string Serial = serial;
        internal ulong? Handle;
        internal LivePose Latest;
        internal long Tick;
        internal bool Valid;
        internal bool Fresh(long now) => Valid && now - Tick is >= 0 and <= 750;
    }

    internal bool Connected { get; private set; }
    internal Memory<byte> Free => _buffer.AsMemory(_used);

    internal byte[] Enumerate()
    {
        // One full polling interval without a reply. A fresh connection gets fresh handles.
        if (_listing || _trackers.Count != _handles.Count) throw new TimeoutException();
        _listing = true;
        return Request(null);
    }

    private static byte[] Request(string? serial)
    {
        byte[] request = new byte[serial == null ? Header : 60];
        WriteUInt32LittleEndian(request, 0x22222222);
        WriteUInt32LittleEndian(request.AsSpan(4), serial == null ? List : Subscribe);
        WriteInt32LittleEndian(request.AsSpan(8), Environment.ProcessId);
        if (serial != null)
        {
            // The wire length excludes the serial field's trailing NUL padding.
            WriteInt32LittleEndian(request.AsSpan(16), 8 + serial.Length);
            WriteInt32LittleEndian(request.AsSpan(20), 1);
            WriteInt32LittleEndian(request.AsSpan(24), 11);
            Encoding.ASCII.GetBytes(serial, request.AsSpan(28));
        }
        return request;
    }

    internal byte[][] Receive(int count, long now)
    {
        if ((uint)count > Free.Length) throw new InvalidDataException();
        _used += count;
        int offset = 0;
        byte[][] requests = [];
        while (_used - offset >= Header)
        {
            ReadOnlySpan<byte> header = _buffer.AsSpan(offset, Header);
            int size = ReadInt32LittleEndian(header[16..]);
            if (ReadUInt32LittleEndian(header) != 0x11111111 || (uint)size > MaximumPayload)
                throw new InvalidDataException();
            if (_used - offset < Header + size) break;
            var data = _buffer.AsSpan(offset + Header, size);
            switch (ReadUInt32LittleEndian(header[4..]))
            {
                case List when _listing:
                    requests = UpdateList(data);
                    _listing = false;
                    Connected = true;
                    break;
                case Subscribe when size == 44:
                    Bind(data);
                    break;
                case Pose when size == 85:
                    UpdatePosition(data, now);
                    break;
            }
            offset += Header + size;
        }
        _used -= offset;
        if (offset > 0 && _used > 0) _buffer.AsSpan(offset, _used).CopyTo(_buffer);
        return requests;
    }

    private static string Serial(ReadOnlySpan<byte> field)
    {
        int n = field.IndexOf((byte)0);
        if (n is < 1 or > 31) throw new InvalidDataException();
        foreach (byte b in field[..n])
            if (b is < 0x21 or > 0x7e) throw new InvalidDataException();
        return Encoding.ASCII.GetString(field[..n]);
    }

    private byte[][] UpdateList(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8) throw new InvalidDataException();
        uint count = ReadUInt32LittleEndian(data);
        // The service counts slots, including empty ones. The payload is
        // already bounded by MaximumPayload, and at most five IDs can be live.
        if (count > (data.Length - 8) / 40) throw new InvalidDataException();
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            var record = data.Slice(4 + i * 40, 40);
            if (record.IndexOfAnyExcept((byte)0) < 0) continue;
            if (!present.Add(Serial(record[..32])) || present.Count > 5)
                throw new InvalidDataException();
        }

        foreach (var old in _trackers.Keys.Where(k => !present.Contains(k)).ToArray())
        {
            if (_trackers[old].Handle is ulong handle) _handles.Remove(handle);
            _trackers.Remove(old);
        }
        List<byte[]> requests = [];
        foreach (string serial in present)
        {
            if (_trackers.ContainsKey(serial)) continue;
            _trackers.Add(serial, new Tracker(serial));
            requests.Add(Request(serial));
        }
        return requests.ToArray();
    }

    private void Bind(ReadOnlySpan<byte> data)
    {
        if (!_trackers.TryGetValue(Serial(data[..32]), out var tracker)) return;
        ulong handle = ReadUInt64LittleEndian(data[32..]);
        if (tracker.Handle == handle) return;
        if (tracker.Handle != null || !_handles.TryAdd(handle, tracker)) throw new InvalidDataException();
        tracker.Handle = handle;
    }

    private void UpdatePosition(ReadOnlySpan<byte> data, long now)
    {
        if (!_handles.TryGetValue(ReadUInt64LittleEndian(data), out var tracker)) return;
        // HTC pipe positions are metres, right-handed, Y up. Model rotation offsets do
        // not affect a position. Discard invalid orientations as well as missing XYZ.
        var p = new Vector3(ReadSingleLittleEndian(data[14..]), ReadSingleLittleEndian(data[18..]),
            ReadSingleLittleEndian(data[22..]));
        var q = new Quaternion(ReadSingleLittleEndian(data[26..]), ReadSingleLittleEndian(data[30..]),
            ReadSingleLittleEndian(data[34..]), ReadSingleLittleEndian(data[38..]));
        tracker.Valid = float.IsFinite(p.LengthSquared()) &&
            (MathF.Abs(p.X) >= 1e-6f || MathF.Abs(p.Y) >= 1e-6f || MathF.Abs(p.Z) >= 1e-6f) &&
            q.LengthSquared() is >= .25f and <= 4f;
        if (tracker.Valid)
            tracker.Latest = new(tracker.Serial, p) { Orientation = Quaternion.Normalize(q) };
        tracker.Tick = now;
    }

    internal PositionFrame Snapshot(long now)
    {
        // At most five trackers. Count first to avoid allocating a temporary list and
        // backing buffer every render tick. The returned array belongs to this frame.
        int count = 0;
        long oldest = now;
        foreach (var tracker in _trackers.Values)
            if (tracker.Fresh(now))
            {
                count++;
                oldest = Math.Min(oldest, tracker.Tick);
            }
        LivePose[] poses = count == 0 ? [] : new LivePose[count];
        int i = 0;
        foreach (var tracker in _trackers.Values)
            if (tracker.Fresh(now)) poses[i++] = tracker.Latest;
        string note = _trackers.Count == 0 ? "No trackers connected." : LiveNotes[count];
        // Sampling again does not reset the age of an alignment target.
        return new(poses, note, Connected ? session : 0, oldest);
    }
}
