namespace SlopCam.Core;

/// <summary>
/// How the picture sits in the camera right now: leaned over and shaken. Every freecam smooths a shake away, and some have no
/// key for leaning, so this is done to the picture itself.
/// </summary>
/// <param name="Angle">Degrees the camera leans, clockwise.</param>
/// <param name="X">How far a shake moves the view to the right, in heights of the shown picture.</param>
/// <param name="Y">The same, downwards.</param>
/// <param name="Room">How far X and Y may go. The picture is enlarged by as much, so that no edge ever shows.</param>
/// <param name="Least">The picture is always enlarged by this much, so that leaning does not make it grow and shrink.</param>
public readonly record struct Pose(float Angle, float X, float Y, float Room, float Least = 1)
{
    public bool IsLevel => Math.Abs(Angle) < 0.5f && Math.Abs(X) < 0.0015f && Math.Abs(Y) < 0.0015f && Room < 0.003f && Least < 1.001f;
    public static Pose Between(in Pose a, in Pose b, float k) =>
        new(a.Angle + (b.Angle - a.Angle) * k, a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k, a.Room + (b.Room - a.Room) * k, a.Least + (b.Least - a.Least) * k);
}

public static class Tilt
{
    /// <summary>
    /// Enlarged by this much, an upright picture stays filled at every angle, if the window gave it room to the sides. The
    /// freecam is zoomed out by as much (see <see cref="InputMapper.Widen"/>), so nothing seems cut off.
    /// </summary>
    public const float Steady = 1.2f;

    /// <summary>
    /// How much a picture of <paramref name="w"/> x <paramref name="h"/> has to be enlarged so that it stays filled when it
    /// leans, given that <paramref name="allW"/> x <paramref name="allH"/> were filmed. The phone uses the same formula.
    /// </summary>
    public static double Enlarge(double w, double h, double allW, double allH, in Pose p)
    {
        double a = p.Angle * Math.PI / 180, cos = Math.Abs(Math.Cos(a)), sin = Math.Abs(Math.Sin(a)), room = 2 * Math.Clamp(p.Room, 0, 0.2) * h;
        return Math.Max(Math.Max(1, p.Least), Math.Max((w * cos + h * sin) / (allW - room), (h * cos + w * sin) / (allH - room)));
    }

    /// <summary>Draws one plane of a picture leaned and shaken. The size of the output is what is shown; the input is all that was filmed.</summary>
    /// <param name="channels">Bytes for one point: 1 for brightness, 2 for NV12's colours, 4 for BGRA.</param>
    public static void Draw(byte[] from, int fromAt, int allW, int allH, byte[] to, int toAt, int w, int h, int channels, in Pose p, double enlarge)
    {
        double a = p.Angle * Math.PI / 180, cos = Math.Cos(a) / enlarge, sin = Math.Sin(a) / enlarge;
        double room = Math.Clamp(p.Room, 0, 0.2), shiftX = Math.Clamp(p.X, -room, room) * h, shiftY = Math.Clamp(p.Y, -room, room) * h;
        const int one = 1 << 16;
        long stepX = (long)Math.Round(cos * one), stepY = (long)Math.Round(sin * one), maxX = (long)(allW - 1) * one, maxY = (long)(allH - 1) * one;
        int stride = allW * channels;
        Parallel.For(0, (h + 31) / 32, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, part =>
        {
            for (int y = part * 32; y < Math.Min(h, part * 32 + 32); y++)
            {
                double dx = 0.5 - w / 2.0, dy = y + 0.5 - h / 2.0;
                long sx = (long)Math.Round((dx * cos - dy * sin + shiftX + allW / 2.0 - 0.5) * one), sy = (long)Math.Round((dx * sin + dy * cos + shiftY + allH / 2.0 - 0.5) * one);
                var row = to.AsSpan(toAt + y * w * channels, w * channels);
                for (int o = 0; o < row.Length; o += channels, sx += stepX, sy += stepY)
                {
                    long cx = Math.Clamp(sx, 0, maxX), cy = Math.Clamp(sy, 0, maxY);
                    int ix = (int)(cx >> 16), iy = (int)(cy >> 16), fx = (int)(cx >> 8) & 255, fy = (int)(cy >> 8) & 255;
                    int at = fromAt + iy * stride + ix * channels, right = ix < allW - 1 ? channels : 0, down = iy < allH - 1 ? stride : 0;
                    for (int c = 0; c < channels; c++)
                    {
                        int top = from[at + c] * (256 - fx) + from[at + right + c] * fx, bottom = from[at + down + c] * (256 - fx) + from[at + down + right + c] * fx;
                        row[o + c] = (byte)((top * (256 - fy) + bottom * fy + 32768) >> 16);
                    }
                }
            }
        });
    }

    /// <summary>A whole NV12 picture: brightness, then colours at half the size.</summary>
    public static void DrawNv12(byte[] from, int allW, int allH, byte[] to, int w, int h, in Pose p)
    {
        double enlarge = Enlarge(w, h, allW, allH, p);
        Draw(from, 0, allW, allH, to, 0, w, h, 1, p, enlarge);
        Draw(from, allW * allH, allW / 2, allH / 2, to, w * h, w / 2, h / 2, 2, p, enlarge);
    }
}

/// <summary>What the camera did during a recording, so that the finished film can lean and shake along.</summary>
public sealed class Track
{
    readonly List<(double At, Pose Pose)> _poses = [];
    int _next;

    public bool IsLevel => _poses.TrueForAll(p => p.Pose.IsLevel);

    public void Add(double at, in Pose pose)
    {
        if (_poses.Count > 1 && _poses[^1].Pose == pose && _poses[^2].Pose == pose) _poses[^1] = (at, pose); // nothing new
        else _poses.Add((at, pose));
    }

    /// <summary>Quickest when asked in the order of time.</summary>
    public Pose At(double t)
    {
        if (_poses.Count == 0) return default;
        if (_next >= _poses.Count || _poses[_next].At > t) _next = 0;
        while (_next < _poses.Count - 1 && _poses[_next + 1].At <= t) _next++;
        var (at, pose) = _poses[_next];
        if (_next == _poses.Count - 1 || t <= at) return pose;
        var (then, other) = _poses[_next + 1];
        return Pose.Between(pose, other, (float)((t - at) / (then - at)));
    }
}
