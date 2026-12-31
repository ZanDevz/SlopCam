using System.Buffers.Binary;

namespace SlopCam.Core;

[Flags]
public enum ControlFlags : ushort
{
    None = 0,
    Aim = 1,         // gyro or drag is steering the camera
    HoldRight = 16,  // the game only looks around while the right button is down
}

/// <summary>
/// The complete state of the phone's controls. Angles and zoom are running totals,
/// so a lost packet costs nothing: the next one carries the same information.
/// </summary>
/// <param name="Roll">How far the camera leans, in degrees; positive is clockwise. See <see cref="Pose"/> for this and the last three.</param>
public record struct ControlState(
    byte Epoch, ControlFlags Flags,
    float Yaw, float Pitch, float Roll,
    float MoveX, float MoveY, float MoveZ,
    float Zoom,
    float ShakeX = 0, float ShakeY = 0, float Room = 0)
{
    public const int Size = 43;
    public readonly Pose Pose => new(Roll, ShakeX, ShakeY, Room);

    public readonly byte[] Bytes()
    {
        var b = new byte[Size];
        b[0] = Epoch;
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(1), (ushort)Flags);
        float[] all = [Yaw, Pitch, Roll, MoveX, MoveY, MoveZ, Zoom, ShakeX, ShakeY, Room];
        for (int i = 0; i < all.Length; i++) BinaryPrimitives.WriteSingleBigEndian(b.AsSpan(3 + 4 * i), all[i]);
        return b;
    }

    public static bool TryRead(ReadOnlySpan<byte> b, out ControlState s)
    {
        s = default;
        if (b.Length != Size) return false;
        Span<float> v = stackalloc float[10];
        for (int i = 0; i < v.Length; i++)
        {
            v[i] = BinaryPrimitives.ReadSingleBigEndian(b[(3 + 4 * i)..]);
            if (!float.IsFinite(v[i])) return false;
        }
        s = new ControlState(b[0], (ControlFlags)BinaryPrimitives.ReadUInt16BigEndian(b[1..]), v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9]);
        return true;
    }
}
