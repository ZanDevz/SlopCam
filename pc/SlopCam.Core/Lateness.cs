namespace SlopCam.Core;

/// <summary>
/// Measures how much later than believed the mouse shows in our copy of the game's picture: the game reads it with its next
/// picture, finished pictures wait for the screen, and ours is a copy. When the camera turns, a thing in the picture
/// moves the other way, just that much later. So the delay is the one that explains the thing's way best. What the thing does by
/// itself is left out of it, as far as it is steady. How far it moves also tells how much the game turns for the mouse.
/// </summary>
public sealed class Lateness
{
    public const double Copying = 0.03; // from the game's picture to our copy of it
    public const double Window = 1.3, Most = 0.4; // seconds
    const double Usual = 0.05, Apart = 0.01, Every = 0.1;
    const double Least = 0.28; // what a game turns for each degree that it was meant to, at the least
    const int Ways = 3; // a steady way of its own: where it is, how fast, and how that changes
    readonly List<(double At, double X, double Y)> _seen = [];
    double _next;
    int _found;

    /// <summary>How much to add to the delay that is known anyway.</summary>
    public double Seconds { get; private set; } = Usual;
    /// <summary>How far the game's camera turns for each degree that the mouse was meant to turn it.</summary>
    /// <remarks>
    /// A game that draws more pictures than the screen can show turns only half as far or even less, because nobody can count
    /// them; see <see cref="FrameMeter"/>. A few percent, though, are only the thing's own movement, so those stay out of it.
    /// </remarks>
    public double Turns
    {
        get { double way = Math.Log(_turns), far = Math.Abs(way); return Math.Exp(way * Math.Clamp((far - 0.1) / 0.15, 0, 1)); }
    }
    double _turns = 1;
    /// <summary>That was made up for, so from now on the game should turn as far as it is meant to.</summary>
    public void Settle() { _turns = 1; _seen.Clear(); _next = 0; }
    /// <summary>How often it was measured, for diagnostics.</summary>
    public int Measured => _found;

    /// <summary>A thing was seen this far from where the camera looked.</summary>
    /// <param name="first">It was out of sight before this, so what was seen earlier does not count.</param>
    /// <param name="yaw">Where the camera looked at a time.</param>
    internal void See(double at, double x, double y, bool first, Func<double, double> yaw, Func<double, double> pitch)
    {
        if (first || _seen.Count == 0) { _seen.Clear(); _next = at + 0.45; }
        _seen.Add((at, x, y));
        if (at < _next) return;
        _next = at + Every;
        _seen.RemoveAll(s => s.At < at - Window);
        if (Measure(yaw, pitch) is not { } found) return;
        double trust = _found++ == 0 ? 1 : 0.35;
        Seconds += (found.Late - Seconds) * trust;
        _turns += (found.Turns - _turns) * trust;
        Trace.Write($"late {found.Late * 1000:0} ms, now {Seconds * 1000:0}; turns {found.Turns:0.00}, now {Turns:0.00}");
    }

    (double Late, double Turns)? Measure(Func<double, double> yaw, Func<double, double> pitch)
    {
        int n = _seen.Count;
        if (n < 12) return null;
        var steady = Steady(n);
        double[] x = Less(steady, i => _seen[i].X), y = Less(steady, i => _seen[i].Y);
        double moved = Dot(x, x) + Dot(y, y);
        if (moved / n < 0.15) return null; // it hardly moved in the picture, so there is nothing to learn

        int steps = (int)Math.Round(Most / Apart);
        double[] left = new double[steps + 1], turns = new double[steps + 1];
        for (int k = 0; k <= steps; k++)
        {
            double late = k * Apart;
            double[] a = Less(steady, i => yaw(_seen[i].At - late)), b = Less(steady, i => pitch(_seen[i].At - late));
            double turned = Dot(a, a) + Dot(b, b), share = turned < 1e-9 ? 0 : -(Dot(a, x) + Dot(b, y)) / turned;
            // A thing that the camera follows well moves with it, and looks like a camera that hardly turns; that says nothing.
            share = turns[k] = Math.Clamp(share, Least, 1 / Least);
            left[k] = moved + 2 * share * (Dot(a, x) + Dot(b, y)) + share * share * turned;
        }
        int best = Array.IndexOf(left, left.Min());
        if (best == steps || left[best] > 0.2 * moved) return null;
        // It must stand out: a neighbour that explains it just as well means that this could be anything.
        int near = (int)Math.Round(0.06 / Apart);
        double beside = Math.Min(best >= near ? left[best - near] : double.MaxValue, best + near <= steps ? left[best + near] : double.MaxValue);
        if (beside < 1.5 * left[best] + 0.01 * moved) return null;
        if (best == 0) return (0, turns[0]);
        double p = left[best - 1], q = left[best + 1], bend = p - 2 * left[best] + q;
        return ((best + (bend > 1e-12 ? 0.5 * (p - q) / bend : 0)) * Apart, turns[best]);
    }

    /// <summary>Straight and bent lines over the times at which it was seen, all at right angles to each other.</summary>
    double[][] Steady(int n)
    {
        double middle = (_seen[0].At + _seen[^1].At) / 2;
        var all = new double[Ways][];
        for (int w = 0; w < Ways; w++)
        {
            var line = new double[n];
            for (int i = 0; i < n; i++) line[i] = Math.Pow(_seen[i].At - middle, w);
            for (int b = 0; b < w; b++) Take(line, all[b]);
            double size = Math.Sqrt(Dot(line, line));
            for (int i = 0; i < n; i++) line[i] /= Math.Max(size, 1e-12);
            all[w] = line;
        }
        return all;
    }

    static double[] Less(double[][] steady, Func<int, double> of)
    {
        var v = new double[steady[0].Length];
        for (int i = 0; i < v.Length; i++) v[i] = of(i);
        foreach (var s in steady) Take(v, s);
        return v;
    }

    static void Take(double[] from, double[] line)
    {
        double much = Dot(from, line);
        for (int i = 0; i < from.Length; i++) from[i] -= much * line[i];
    }

    static double Dot(double[] a, double[] b)
    {
        double sum = 0;
        for (int i = 0; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }
}
