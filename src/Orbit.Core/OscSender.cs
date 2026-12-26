using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Orbit.Core;

/// <summary>One worker owns the sender and its reusable VRChat OSC packets.</summary>
public sealed class OscSender : IDisposable
{
    private readonly SocketAddress _destination;
    private readonly (byte[] Position, byte[] Rotation)[] _messages = new (byte[], byte[])[5];
    private Socket? _socket;
    private bool _disposed;

    public int SentMask { get; private set; }

    public OscSender(string address, int port)
    {
        if (!IsValidDestination(address, port))
            throw new ArgumentException("Use a local IPv4 address and a port from 1 to 65535.");
        _destination = new IPEndPoint(IPAddress.Parse(address), port).Serialize();
        for (int i = 0; i < _messages.Length; i++)
            _messages[i] = (Packet(i + 1, "position"), Packet(i + 1, "rotation"));
    }

    public static bool IsValidDestination(string address, int port)
    {
        // Require dotted decimal, excluding legacy shorthand, hexadecimal and octal forms.
        if (port is < 1 or > 65535 || !IPAddress.TryParse(address, out var ip) ||
            ip.AddressFamily != AddressFamily.InterNetwork || ip.ToString() != address) return false;
        var b = ip.GetAddressBytes();
        return b[3] is > 0 and < 255 && (b[0] is 127 or 10 ||
            b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168);
    }

    public int Send(PositionFrame frame, TrackerSnapshot? state, float floorY = 0)
    {
        SentMask = 0;
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (state is not { ServerRunning: true } || state.DongleConnected == false ||
            !float.IsFinite(floorY) || Environment.TickCount64 - frame.Tick is < 0 or > 750) return 0;

        foreach (var pose in frame.Poses)
        {
            var p = pose.Position;
            var q = pose.Orientation;
            if (string.IsNullOrWhiteSpace(pose.Serial) || !float.IsFinite(p.LengthSquared()) ||
                !float.IsFinite(p.Y - floorY) || q.LengthSquared() is not (>= .25f and <= 4f)) continue;
            for (int i = 0; i < state.Trackers.Count; i++)
            {
                var device = state.Trackers[i];
                int index = device.DisplayIndex;
                if (!device.Connected || device.Tracking != true || (uint)index >= _messages.Length ||
                    !string.Equals(pose.Serial, device.Serial, StringComparison.OrdinalIgnoreCase)) continue;
                int bit = 1 << index;
                if ((SentMask & bit) != 0) break;
                var packets = _messages[index];
                _socket ??= new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
                Write(packets.Position, new(p.X, p.Y - floorY, -p.Z));
                Write(packets.Rotation, UnityEuler(q));
                SentMask |= bit;
                break;
            }
        }
        return BitOperations.PopCount((uint)SentMask);
    }

    private static byte[] Packet(int number, string name)
    {
        string address = FormattableString.Invariant($"/tracking/trackers/{number}/{name}");
        int offset = (address.Length + 4) & ~3; // OSC strings include a NUL, then align to four.
        var packet = new byte[offset + 8 + 12];
        Encoding.ASCII.GetBytes(address, packet);
        ",fff"u8.CopyTo(packet.AsSpan(offset));
        return packet;
    }

    private void Write(byte[] packet, Vector3 v)
    {
        Span<byte> data = packet.AsSpan(^12);
        WriteSingleBigEndian(data, v.X);
        WriteSingleBigEndian(data[4..], v.Y);
        WriteSingleBigEndian(data[8..], v.Z);
        _socket!.SendTo(packet, SocketFlags.None, _destination);
    }

    private static Vector3 UnityEuler(Quaternion q)
    {
        // Mirror Z into Unity's left-handed space. Invert Ry * Rx * Rz (Z first).
        // All matrix entries have the same norm factor, which cancels in atan2.
        double x = -q.X, y = -q.Y, z = q.Z, w = q.W;
        double m02 = 2 * (x*z + w*y), m22 = w*w + z*z - x*x - y*y;
        double cosPitch = Math.Sqrt(m02*m02 + m22*m22);
        double pitch = Math.Atan2(2 * (w*x - y*z), cosPitch);
        double yaw, roll;
        if (cosPitch < 1e-6 * q.LengthSquared())
        {
            // At either pole, yaw and roll are coupled. Preserve their combined rotation.
            yaw = Math.Atan2(2 * (w*y - x*z), w*w + x*x - y*y - z*z);
            roll = 0;
        }
        else
        {
            yaw = Math.Atan2(m02, m22);
            roll = Math.Atan2(2 * (x*y + w*z), w*w + y*y - x*x - z*z);
        }
        const double degrees = 180 / Math.PI;
        return new((float)(pitch * degrees), (float)(yaw * degrees), (float)(roll * degrees));
    }

    public void Dispose()
    {
        _disposed = true;
        _socket?.Dispose();
    }
}
