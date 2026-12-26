using System.Buffers;
using System.Globalization;
using System.Text;

namespace Orbit.Core;

internal interface ISessionEvents
{
    void Accept(ReadOnlySpan<char> line, DateTime started);
}

/// <summary>
/// Replays the current process's events once, then reads only new complete lines.
/// HTC rotates by date. An overnight session need not repeat its initial statuses.
/// </summary>
internal sealed class ServerLog<T>(string directory, string prefix) where T : ISessionEvents, new()
{
    private const int BlockSize = 64 * 1024;
    private DateTime? _started;
    private T _state = new();
    private string? _current;
    private long _offset;
    private byte[] _tail = [];
    private DateTime _lastWrite;

    internal void Reset()
    {
        _started = null;
        _current = null;
        _offset = 0;
        _tail = [];
        _state = new T();
    }

    internal T Read(DateTime started)
    {
        if (_started != started)
        {
            Reset();
            _started = started;
        }

        var firstDay = DateOnly.FromDateTime(started);
        var paths = Directory.EnumerateFiles(directory, prefix + "*.txt")
            .Where(path => DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(path).AsSpan(prefix.Length),
                "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day >= firstDay)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        int index = Array.IndexOf(paths, _current);
        if (index < 0 || !IsContinuation(paths[index]))
        {
            _current = null;
            _offset = 0;
            _tail = [];
            _state = new T();
            index = 0;
        }
        for (; index < paths.Length; index++)
        {
            if (_current != paths[index])
            {
                _current = paths[index];
                _offset = 0;
                _tail = [];
            }
            ReadAppended(_current, started);
        }
        return _state;
    }

    private bool IsContinuation(string path)
    {
        if (_offset == 0) return true;
        using var file = ViveMonitor.OpenShared(path);
        if (file.Length < _offset) return false;
        if (file.Length == _offset && File.GetLastWriteTimeUtc(path) != _lastWrite) return false;
        // A replaced/truncated file can already be larger than the saved offset.
        Span<byte> trailer = stackalloc byte[_tail.Length];
        file.Position = _offset - _tail.Length;
        file.ReadExactly(trailer);
        return trailer.SequenceEqual(_tail);
    }

    private void ReadAppended(string path, DateTime started)
    {
        using var file = ViveMonitor.OpenShared(path);
        long end = file.Length;
        _lastWrite = File.GetLastWriteTimeUtc(path);
        if (end <= _offset || end < 2) return;

        // Current releases log UTF-16 LE. Also accept BOM-less UTF-16 and UTF-8.
        int first = file.ReadByte(), second = file.ReadByte();
        bool wide = (first == 0xFF && second == 0xFE) || second == 0;
        Encoding encoding = wide ? Encoding.Unicode : Encoding.UTF8;
        var bytes = ArrayPool<byte>.Shared.Rent(BlockSize);
        try
        {
            while (_offset < end)
            {
                file.Position = _offset;
                int count = (int)Math.Min(end - _offset, BlockSize);
                var block = bytes.AsSpan(0, count);
                file.ReadExactly(block);
                int complete = LastLineEnd(block, wide);
                if (complete == 0)
                {
                    if (count < BlockSize) break; // Retry the unfinished line on the next poll.
                    _offset += count; // Skip an unsupported oversized line.
                    _tail = block[^128..].ToArray();
                    continue;
                }
                var lines = encoding.GetString(block[..complete]);
                foreach (var line in lines.AsSpan().EnumerateLines())
                    _state.Accept(line.TrimStart('\uFEFF'), started);
                _offset += complete;
                _tail = block[Math.Max(0, complete - 128)..complete].ToArray();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
        }
    }

    private static int LastLineEnd(ReadOnlySpan<byte> block, bool wide)
    {
        if (!wide) return block.LastIndexOf((byte)'\n') + 1;
        for (int i = (block.Length & ~1) - 2; i >= 0; i -= 2)
            if (block[i] == '\n' && block[i + 1] == 0) return i + 2;
        return 0;
    }
}
