namespace SlopCam.Core;

/// <summary>
/// Sees from two pictures of the game how far its camera turned in between. A turning camera moves every point of the picture
/// in a way that depends only on where the point is, not on how far away the things are. So there are just three unknowns,
/// yaw, pitch and roll, and every pixel has a say in them.
/// </summary>
public sealed class ViewTurn
{
    public const int W = 128, H = 72;
    /// <summary>How large the pictures must be, as BGRA. Four pixels make one here, which takes the flicker out of fine patterns.</summary>
    public const int FullW = W * 2, FullH = H * 2;
    const int Rounds = 8;

    /// <summary>A picture in shades of grey, at two sizes.</summary>
    public sealed class Grey
    {
        internal readonly float[] Fine = new float[W * H], Coarse = new float[W / 4 * (H / 4)];
        public Grey(ReadOnlySpan<byte> bgra)
        {
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int sum = 0;
                    for (int k = 0; k < 4; k++) { int i = ((y * 2 + k / 2) * FullW + x * 2 + k % 2) * 4; sum += bgra[i] + 4 * bgra[i + 1] + 2 * bgra[i + 2]; }
                    Fine[y * W + x] = sum / 28f;
                }
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) Coarse[y / 4 * (W / 4) + x / 4] += Fine[y * W + x] / 16;
        }
    }

    /// <param name="fov">Degrees from top to bottom.</param>
    /// <param name="aspect">Width of the game's view by its height.</param>
    /// <returns>
    /// Degrees to the right, up and clockwise, along the camera's own directions, or null if the pictures do not tell: too dark,
    /// too different, or the camera flew.
    /// </returns>
    public static (double Yaw, double Pitch, double Roll)? Between(Grey before, Grey after, double fov, double aspect)
    {
        double high = Math.Tan(fov * Math.PI / 360), wide = high * aspect;
        var turn = new double[3];
        if (!Fit(before.Coarse, after.Coarse, W / 4, H / 4, wide, high, turn, out _, out _)) return null;
        if (!Fit(before.Fine, after.Fine, W, H, wide, high, turn, out double still, out double left)) return null;
        // What the turn does not explain must be little, compared to what changed. Two pictures that are the same say that nothing turned.
        if (left > 0.5 * still + 2) return null;
        return (turn[0] * 180 / Math.PI, turn[1] * 180 / Math.PI, turn[2] * 180 / Math.PI);
    }

    /// <param name="turn">Yaw, pitch and roll in radians: the first guess, and then the answer.</param>
    /// <param name="still">How much the pictures differ as they are; <paramref name="left"/>: how much once the turn is undone.</param>
    static bool Fit(float[] a, float[] b, int w, int h, double wide, double high, double[] turn, out double still, out double left)
    {
        still = left = 0;
        var m = new double[3, 4];
        for (int round = 0; round < Rounds; round++)
        {
            Array.Clear(m);
            double was = 0, now = 0;
            int n = 0;
            double cy = Math.Cos(turn[0]), sy = Math.Sin(turn[0]), cp = Math.Cos(turn[1]), sp = Math.Sin(turn[1]), cr = Math.Cos(turn[2]), sr = Math.Sin(turn[2]);
            for (int y = 2; y < h - 2; y++)
                for (int x = 2; x < w - 2; x++)
                {
                    // Where this point of the first picture is in the second one: turn the line of sight the other way.
                    double u = ((x + 0.5) / w * 2 - 1) * wide, v = (1 - (y + 0.5) / h * 2) * high, z = 1;
                    (u, z) = (u * cy - z * sy, u * sy + z * cy);
                    (v, z) = (v * cp - z * sp, v * sp + z * cp);
                    (u, v) = (u * cr - v * sr, u * sr + v * cr);
                    if (z < 0.1) continue;
                    u /= z; v /= z;
                    double px = (u / wide + 1) / 2 * w - 0.5, py = (1 - v / high) / 2 * h - 0.5;
                    int ix = (int)Math.Floor(px), iy = (int)Math.Floor(py);
                    if (ix < 1 || iy < 1 || ix > w - 3 || iy > h - 3) continue;
                    double fx = px - ix, fy = py - iy;
                    int i = iy * w + ix;
                    double At(int o) => (b[i + o] * (1 - fx) + b[i + o + 1] * fx) * (1 - fy) + (b[i + o + w] * (1 - fx) + b[i + o + w + 1] * fx) * fy;
                    double here = a[y * w + x], off = At(0) - here;
                    double gu = (At(1) - At(-1)) / 2 * w / (2 * wide), gv = -(At(w) - At(-w)) / 2 * h / (2 * high);
                    // How the value changes when the camera turns a little further.
                    double dy = -(gu * (1 + u * u) + gv * u * v), dp = -(gu * u * v + gv * (1 + v * v)), dr = -gu * v + gv * u;
                    // Words on the screen and things that drive by do not turn along, so what does not fit counts less.
                    double weight = 1 / (1 + off * off / 400);
                    double[] d = [dy, dp, dr];
                    for (int r = 0; r < 3; r++) { for (int c = 0; c < 3; c++) m[r, c] += weight * d[r] * d[c]; m[r, 3] -= weight * d[r] * off; }
                    was += Math.Abs(b[y * w + x] - here); now += Math.Abs(off); n++;
                }
            if (n < w * h / 4) return false;
            (still, left) = (was / n, now / n);
            for (int r = 0; r < 3; r++) m[r, r] += n * 0.5; // a picture without any edges moves nothing
            if (Solve(m) is not { } step) return false;
            double most = Math.Max(Math.Abs(step[0]), Math.Max(Math.Abs(step[1]), Math.Abs(step[2])));
            if (most > 0.5) return false;
            for (int r = 0; r < 3; r++) turn[r] += step[r];
            if (most < 2e-5) break;
        }
        return true;
    }

    static double[]? Solve(double[,] m)
    {
        for (int p = 0; p < 3; p++)
        {
            if (Math.Abs(m[p, p]) < 1e-9) return null; // never for sums of squares
            for (int r = 0; r < 3; r++)
            {
                if (r == p) continue;
                double f = m[r, p] / m[p, p];
                for (int c = p; c < 4; c++) m[r, c] -= f * m[p, c];
            }
        }
        return [m[0, 3] / m[0, 0], m[1, 3] / m[1, 1], m[2, 3] / m[2, 2]];
    }
}
