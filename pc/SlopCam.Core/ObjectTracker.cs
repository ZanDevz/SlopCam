namespace SlopCam.Core;

/// <summary>A small picture of the game: 4 bytes for each point, blue first.</summary>
/// <param name="Tall">Height of the game's whole view in the same pixels; 0 if this is all of it.</param>
public readonly record struct Shot(byte[] Pixels, int Width, int Height, int Tall = 0)
{
    /// <summary>The middle of it, 16 wide and 9 high, for <see cref="ViewTurn"/>.</summary>
    internal ViewTurn.Grey Grey()
    {
        const int w = ViewTurn.FullW, h = ViewTurn.FullH;
        double scale = (double)Width / w, top = (Height - h * scale) / 2;
        var small = new byte[w * h * 4];
        int n = Math.Max(1, (int)scale);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                for (int c = 0; c < 3; c++)
                {
                    int sum = 0, left = (int)(x * scale), upper = (int)(top + y * scale);
                    for (int v = 0; v < n; v++) for (int u = 0; u < n; u++) sum += Pixels[((upper + v) * Width + left + u) * 4 + c];
                    small[(y * w + x) * 4 + c] = (byte)(sum / (n * n));
                }
        return new(small);
    }
    /// <summary>Degrees from top to bottom of that, at the game's usual 70.</summary>
    internal double GreyFov => 2 * Math.Atan(Math.Tan(35 * Math.PI / 180) * Width * 9 / 16 / (Tall > 0 ? Tall : Height)) * 180 / Math.PI;
}

/// <summary>Something in a picture: its middle and size, in points.</summary>
public readonly record struct Spot(double X, double Y, double W, double H);

/// <summary>
/// Finds the same thing again in one picture after the other. It learns a filter that answers with a sharp peak where the
/// thing is and with nothing around it, and keeps learning while the thing turns and the light changes. The filter is
/// solved for with Fourier transforms, which takes a few milliseconds for each picture. Beside that it remembers the colours
/// of the thing and of what is around it: they stay when it turns, and tell when something else is in front. And it keeps small
/// pictures of the thing from all sides it has shown (<see cref="Album"/>): whatever does not look like one of those is something
/// else, however well it fits otherwise. In doubt the thing counts as out of sight; it never changes to another one. How the
/// camera moved is read from the whole picture (<see cref="Sway"/>). Pure sums: no game, no files.
/// </summary>
public sealed class ObjectTracker
{
    const int N = Fourier.N, Cells = N * N, Kinds = 5;
    const double Around = 2.6;       // how much of the surroundings to look at, in sizes of the thing
    const double Learn = 0.022, LearnLong = 0.003; // share of each new picture; the second filter remembers for longer
    const double Sure = 8.5, Unsure = 5.5;         // how far the peak stands out, in standard deviations of the rest
    const double ScaleStep = 1.035;

    static readonly float[] Window = MakeWindow();
    static readonly (float[] Re, float[] Im) Goal = MakeGoal();

    readonly float[][] _re = Planes(), _im = Planes(), _filterRe = Planes(), _filterIm = Planes(), _longRe = Planes(), _longIm = Planes();
    readonly float[] _energy = new float[Cells], _longEnergy = new float[Cells], _sumRe = new float[Cells], _sumIm = new float[Cells];
    readonly double[] _rgb = new double[Cells * 3], _light = new double[Cells];
    readonly Colours _colours = new();
    readonly double[] _alike = new double[(N + 1) * (N + 1)];
    readonly Album _album = new();
    readonly Sway _sway = new();
    double _speedX, _speedY, _wide, _high; // its own movement, without the camera's; how large it is when all of it can be seen
    int _grow = 1, _doubts, _hiddenFor, _since = 60; // the last one: pictures since it was found again
    Spot? _likely;
    int _likelyFor, _added;
    double _likelyBest, _wentX, _wentY, _lostX, _lostY, _usualPace;
    int _paces;
    bool _drove;

    public Spot Spot { get; private set; }
    /// <summary>Whether the thing is in sight. While it is not, every call of <see cref="Next"/> looks somewhere else for it.</summary>
    public bool Seen { get; private set; } = true;
    /// <summary>How clearly it was found; about 10 and more is certain.</summary>
    public double Clearness { get; private set; }
    /// <summary>How much it looks like what was picked, from 0 to 1.</summary>
    public double Like { get; private set; }
    /// <summary>Why it was last given up, for diagnostics.</summary>
    public string Why { get; private set; } = "";

    /// <param name="what">What to follow. With a size of 0 its edge is looked for around that point.</param>
    public ObjectTracker(Shot shot, Spot what)
    {
        if (what.W <= 0 || what.H <= 0) what = Outline(shot, what.X, what.Y);
        Spot = Sane(shot, what);
        (_wide, _high) = (Spot.W, Spot.H);
        Read(shot, Spot);
        for (int i = 0; i < 3; i++) _colours.Learn(_rgb, 1);
        _album.Add(shot, Spot, _colours.Own);
        _sway.Next(shot);
        Teach(_filterRe, _filterIm, _energy, 1);
        Teach(_longRe, _longIm, _longEnergy, 1);
    }

    const double Known = 0.6;    // only what looks like this much of it may be remembered as another side of it
    const double Reshape = 1.9;  // how much wider or higher for its size it can become out of sight
    const double Same = 0.62, Doubtful = 0.45, Least = 0.5; // how much of it must be there, compared with the best picture in the album

    /// <summary>Joins what the album says with what the colours say, if they say anything.</summary>
    double Surely(double like, double colour) => _colours.Tell ? 0.5 * like + 0.5 * Math.Clamp(colour / _colours.Usual, 0, 1) : like;

    /// <summary>How surely the thing is exactly here.</summary>
    double Surely(Shot shot, Spot at, double like)
    {
        if (!_colours.Tell) return like;
        Read(shot, at);
        _colours.Map(_rgb, _alike);
        return Surely(like, Colours.Contrast(_alike, Fourier.N / 2, Fourier.N / 2));
    }

    /// <summary>Looks for the thing in the next picture.</summary>
    public bool Next(Shot shot)
    {
        var (sideways, down) = _sway.Next(shot);
        if (!Seen) return Search(shot, sideways, down);
        // Where it should be now: carried along with the picture as the camera turned, and on with its own speed.
        var at = Spot with { X = Spot.X + sideways + _speedX, Y = Spot.Y + down + _speedY };
        if (at.X < -at.W / 4 || at.Y < -at.H / 4 || at.X > shot.Width + at.W / 4 || at.Y > shot.Height + at.H / 4) return Hide(at, "left");
        Read(shot, at);
        var here = Answer(at, _filterRe, _filterIm, _energy);
        Clearness = here.Clear;
        // Something in front takes the colours away before the outlines are gone.
        bool covered = _colours.Tell && here.Colour < _colours.Usual * 0.35;
        if (here.Clear < Unsure || covered) return Hide(at, covered ? $"covered {here.Colour:0.00}<{_colours.Usual:0.00}" : $"unclear {here.Clear:0.0}");
        var found = at with { X = here.X, Y = here.Y };

        // Is it larger or smaller now? One of the two is tried with each picture; the one that fits better stays.
        double by = _grow > 0 ? ScaleStep : 1 / ScaleStep;
        var other = Sane(shot, found with { W = found.W * by, H = found.H * by });
        Read(shot, other);
        double changed = Answer(other, _filterRe, _filterIm, _energy).Fit;
        Read(shot, found);
        var now = Answer(found, _filterRe, _filterIm, _energy);
        bool resized = changed > now.Fit * 1.005;
        if (resized) found = other; else _grow = -_grow;

        // Now and then the colours have a say in where its middle is and how large it is. Found again behind a corner, only a
        // part of it was seen, and the outlines alone would keep to that part.
        _since++;
        bool settled = _since > 60;
        if (_colours.Usual > 0.4 && _since % (settled ? 6 : 2) == 0 && _colours.Whole(shot, found) is { } whole)
        {
            double pull = settled ? 0.2 : 0.35;
            whole = whole with { W = Math.Min(whole.W, _wide * 1.8), H = Math.Min(whole.H, _high * 1.8) };
            found = new(found.X + (whole.X - found.X) * pull, found.Y + (whole.Y - found.Y) * pull, found.W + (whole.W - found.W) * pull * 0.6, found.H + (whole.H - found.H) * pull * 0.6);
            resized = true;
        }
        found = Sane(shot, found);

        // Is it still the same thing? For a few pictures it may look odd, as when something thin passes in front.
        Like = _album.Like(shot, found);
        double sure = Surely(Like, now.Colour);
        bool odd = sure < Doubtful;
        _doubts = odd ? _doubts + 1 : 0;
        if (_doubts >= 5 || sure < Doubtful * 0.5) return Hide(at, $"like {Like:0.00} colour {now.Colour:0.00}<{_colours.Usual:0.00} n{_album.Count}");
        const double k = 0.35;
        _speedX += (found.X - Spot.X - sideways - _speedX) * k; _speedY += (found.Y - Spot.Y - down - _speedY) * k;
        _usualPace += (Math.Sqrt(_speedX * _speedX + _speedY * _speedY) - _usualPace) * Math.Max(0.05, 1.0 / ++_paces); // at first the plain mean
        Spot = found;
        if (settled && !odd) { _wide += (Spot.W - _wide) * 0.02; _high += (Spot.H - _high) * 0.02; }
        // Learn only from what is surely the thing, or bit by bit it turns into what stands in front of it.
        if (Clearness > Sure && sure > Same && (!_colours.Tell || now.Colour > _colours.Usual * 0.7))
        {
            if (resized) Read(shot, Spot);
            if (settled && now.Colour > _colours.Usual * 0.85) { _colours.Learn(_rgb, 0.005); if (Like is > Known and < 0.85 && _since - _added > 5) { _album.Add(shot, Spot, _colours.Own); _added = _since; } }
            Teach(_filterRe, _filterIm, _energy, Learn);
            Teach(_longRe, _longIm, _longEnergy, LearnLong);
        }
        return true;
    }

    /// <summary>How much this part of a picture looks like the thing, for diagnostics.</summary>
    public double LikeAt(Shot shot, Spot at) => Surely(shot, Sane(shot, at), _album.Like(shot, Sane(shot, at)));
    public double Most { get; private set; }

    bool Hide(Spot at, string why)
    {
        Why = why;
        Seen = false;
        Spot = at;
        (_lostX, _lostY) = (at.X, at.Y);
        _drove = _usualPace > 0.006 * Math.Max(_wide, _high);
        _likelyFor = _hiddenFor = _doubts = 0; _likely = null;
        return false;
    }

    /// <summary>It is out of sight. Looks for something with its colours and its looks, where it can have got to by now.</summary>
    bool Search(Shot shot, double sideways, double down)
    {
        _hiddenFor++;
        (_lostX, _lostY) = (_lostX + sideways, _lostY + down);
        double fades = Math.Exp(-_hiddenFor / 50.0); // it goes on for a moment as it did, and then nobody knows
        Spot = Spot with { X = Spot.X + sideways + _speedX * fades, Y = Spot.Y + down + _speedY * fades };
        var was = Spot with { W = _wide, H = _high }; // the last that was seen of it was perhaps only its tail
        double size = Math.Max(was.W, was.H), reach = (1.5 + _hiddenFor * 0.05) * size;
        Spot? best = null; double most = 0;
        void Try(Spot s)
        {
            s = Sane(shot, s);
            // A part of something else may have the same colours, but it has not the size. Out of sight for long, it may have come closer or gone away.
            double larger = Math.Sqrt(s.W * s.H / (was.W * was.H)), room = 1.5 + Math.Min(_hiddenFor, 240) / 240.0;
            if (larger > room || larger < 1 / room) return;
            // Nor has it the shape: a car that turns stays wider than high, and the white house behind it does not become one.
            double shape = s.W / s.H / (was.W / was.H);
            if (shape is > Reshape or < 1 / Reshape) return;
            double like = _album.Like(shot, s);
            if (like < Least) return;
            // The further from where it should be, the better it must fit: there may be another one just like it.
            double far = Math.Sqrt(Math.Pow(s.X - was.X, 2) + Math.Pow(s.Y - was.Y, 2)) / size;
            double sure = Surely(shot, s, like) - 0.06 * Math.Clamp(far - 1, 0, 4);
            if (sure > most) (most, best) = (sure, s);
        }
        if (_likely is { } l)
        {
            // Where the last picture had something: does it stay, and still look like the thing from close by?
            var near = l with { X = l.X + sideways, Y = l.Y + down };
            Read(shot, near);
            var there = Answer(near, _longRe, _longIm, _longEnergy);
            Try(near); Try(near with { X = there.X, Y = there.Y });
            if (_colours.Tell && _colours.Whole(shot, near) is { } whole) Try(whole);
        }
        if (_colours.Tell) foreach (var c in _colours.Find(shot, was, reach)) { Try(c); if (_colours.Whole(shot, c) is { } whole) Try(whole); }
        // Without colours of its own, its outlines must do: a few places for each picture, ever further away.
        for (int i = 0; i < (_colours.Tell ? 2 : 6); i++)
        {
            int turn = (_hiddenFor * 6 + i) % 48;
            double angle = turn * 2.399963, far = Math.Sqrt(turn) * 0.7 * size; // a sunflower: even steps outwards in all directions
            var at = was with { X = was.X + Math.Cos(angle) * far, Y = was.Y + Math.Sin(angle) * far };
            if (at.X < 0 || at.Y < 0 || at.X > shot.Width || at.Y > shot.Height) continue;
            Read(shot, at);
            var there = Answer(at, _longRe, _longIm, _longEnergy);
            if (there.Clear > Sure) Try(at with { X = there.X, Y = there.Y });
        }
        bool fits = best != null && most > Same;
        if (fits && _likely is { } before && Math.Abs(before.X + sideways - best!.Value.X) < size * 0.5 && Math.Abs(before.Y + down - best.Value.Y) < size * 0.5) { _likelyFor++; _likelyBest = Math.Max(_likelyBest, most); (_wentX, _wentY) = (_wentX + best.Value.X - before.X - sideways, _wentY + best.Value.Y - before.Y - down); }
        else (_likelyFor, _likelyBest, _wentX, _wentY) = (0, most, 0, 0);
        _likely = fits ? best : null;
        Like = most; Most = most;
        // The surer it is the quicker; a passing likeness does not last.
        int patience = _likelyBest > 0.8 ? 4 : 9;
        // It drove, and this one is parked: most likely its twin. Unless it stopped just where it went out of sight.
        double went = Math.Sqrt(_wentX * _wentX + _wentY * _wentY);
        // Something parked seems to creep too, because what is near passes by quicker than what is far.
        if (_drove && (went < 0.12 * size || went < 0.2 * _usualPace * _likelyFor))
        {
            var b = best ?? was;
            double off = Math.Sqrt(Math.Pow(b.X - _lostX, 2) + Math.Pow(b.Y - _lostY, 2)) / size;
            patience = off < 1 ? 25 : int.MaxValue;
        }
        if (!fits || _likelyFor < patience) return false;
        Why = $"again: drove {_drove} {_usualPace / size:0.000} went {went / size:0.00} in {_likelyFor}, sure {_likelyBest:0.00}, hidden {_hiddenFor}";
        Spot = best!.Value;
        (Seen, _since, _added, Clearness, _speedX, _speedY) = (true, 0, 0, Sure, 0, 0);
        Read(shot, Spot);
        Teach(_filterRe, _filterIm, _energy, 1); // it may show another side by now, so its outlines are learned anew
        Teach(_longRe, _longIm, _longEnergy, 0.3);
        return true;
    }

    Spot Sane(Shot s, Spot p)
    {
        double least = Math.Max(8, s.Height * 0.02), most = Math.Min(s.Width, s.Height) * 0.95;
        double w = p.W, h = p.H, small = Math.Min(w, h), large = Math.Max(w, h);
        if (small < least) { w *= least / small; h *= least / small; large *= least / small; }
        if (large > most) { w *= most / large; h *= most / large; }
        return new(Math.Clamp(p.X, 0, s.Width - 1), Math.Clamp(p.Y, 0, s.Height - 1), w, h);
    }

    // The filter

    /// <summary>Fit joins the outlines with the colours.</summary>
    readonly record struct Peak(double X, double Y, double Height, double Clear, double Colour, double Fit);

    /// <summary>What the picture shows around a spot, as brightness, two colours and the direction of edges, ready for the filter.</summary>
    void Read(Shot s, Spot at)
    {
        double stepX = at.W * Around / N, stepY = at.H * Around / N;
        int more = Math.Clamp((int)Math.Ceiling(Math.Max(stepX, stepY)), 1, 4); // several points for one cell, or fine patterns flicker
        double share = 1.0 / (more * more);
        for (int y = 0, i = 0; y < N; y++)
            for (int x = 0; x < N; x++, i++)
            {
                double r = 0, g = 0, b = 0;
                for (int v = 0; v < more; v++)
                {
                    int py = Math.Clamp((int)(at.Y + (y - N / 2 + (v + 0.5) / more) * stepY), 0, s.Height - 1) * s.Width;
                    for (int u = 0; u < more; u++)
                    {
                        int p = (py + Math.Clamp((int)(at.X + (x - N / 2 + (u + 0.5) / more) * stepX), 0, s.Width - 1)) * 4;
                        b += s.Pixels[p]; g += s.Pixels[p + 1]; r += s.Pixels[p + 2];
                    }
                }
                _rgb[i * 3] = r * share; _rgb[i * 3 + 1] = g * share; _rgb[i * 3 + 2] = b * share;
                _light[i] = (0.3 * r + 0.59 * g + 0.11 * b) * share;
            }
        double mean = _light.Average(), spread = 0;
        foreach (double l in _light) spread += (l - mean) * (l - mean);
        spread = Math.Sqrt(spread / Cells) + 8;
        for (int y = 0, i = 0; y < N; y++)
            for (int x = 0; x < N; x++, i++)
            {
                double l = _light[i], w = Window[i];
                double gx = _light[y * N + Math.Min(x + 1, N - 1)] - _light[y * N + Math.Max(x - 1, 0)], gy = _light[Math.Min(y + 1, N - 1) * N + x] - _light[Math.Max(y - 1, 0) * N + x];
                double edge = 1 / (Math.Sqrt(gx * gx + gy * gy) + 14);
                _re[0][i] = (float)((l - mean) / spread * 0.5 * w);
                _re[1][i] = (float)((_rgb[i * 3] - l) / 40 * w);
                _re[2][i] = (float)((_rgb[i * 3 + 2] - l) / 40 * w);
                _re[3][i] = (float)(gx * edge * w);
                _re[4][i] = (float)(gy * edge * w);
            }
        Fourier.Two(_re[0], _im[0], _re[1], _im[1]);
        Fourier.Two(_re[2], _im[2], _re[3], _im[3]);
        Array.Clear(_im[4]); Fourier.Forward(_re[4], _im[4]);
    }

    void Teach(float[][] filterRe, float[][] filterIm, float[] energy, double rate)
    {
        float keep = (float)(1 - rate), add = (float)rate;
        for (int i = 0; i < Cells; i++) energy[i] *= keep;
        for (int c = 0; c < Kinds; c++)
        {
            float[] re = _re[c], im = _im[c], fr = filterRe[c], fi = filterIm[c];
            for (int i = 0; i < Cells; i++)
            {
                // goal times the conjugate of the picture
                fr[i] = keep * fr[i] + add * (Goal.Re[i] * re[i] + Goal.Im[i] * im[i]);
                fi[i] = keep * fi[i] + add * (Goal.Im[i] * re[i] - Goal.Re[i] * im[i]);
                energy[i] += add * (re[i] * re[i] + im[i] * im[i]);
            }
        }
    }

    Peak Answer(Spot at, float[][] filterRe, float[][] filterIm, float[] energy)
    {
        Array.Clear(_sumRe); Array.Clear(_sumIm);
        for (int c = 0; c < Kinds; c++)
        {
            float[] re = _re[c], im = _im[c], fr = filterRe[c], fi = filterIm[c];
            for (int i = 0; i < Cells; i++) { _sumRe[i] += fr[i] * re[i] - fi[i] * im[i]; _sumIm[i] += fr[i] * im[i] + fi[i] * re[i]; }
        }
        double floor = 0;
        foreach (float e in energy) floor += e;
        float ground = (float)(floor / Cells * 0.03) + 1e-6f;
        for (int i = 0; i < Cells; i++) { float d = 1 / (energy[i] + ground); _sumRe[i] *= d; _sumIm[i] *= d; }
        Fourier.Back(_sumRe, _sumIm);

        int best = 0;
        for (int i = 1; i < Cells; i++) if (_sumRe[i] > _sumRe[best]) best = i;
        int bx = best % N, by = best / N;
        double sum = 0, squares = 0; int count = 0;
        for (int y = 0, i = 0; y < N; y++)
            for (int x = 0; x < N; x++, i++)
            {
                if (Math.Abs(x - bx) <= 5 && Math.Abs(y - by) <= 5) continue;
                sum += _sumRe[i]; squares += (double)_sumRe[i] * _sumRe[i]; count++;
            }
        double mean = sum / count, high = _sumRe[best];
        double clear = (high - mean) / (Math.Sqrt(Math.Max(squares / count - mean * mean, 0)) + 1e-6);

        // The colours pull the peak along when the thing turns and its outlines change.
        _colours.Map(_rgb, _alike);
        double weight = _colours.Tell ? 0.5 : 0, top = double.MinValue;
        double Joined(int x, int y) => _sumRe[y * N + x] + weight * Colours.Contrast(_alike, x, y);
        int fx = bx, fy = by;
        if (weight > 0)
            for (int y = Colours.Rim; y < N - Colours.Rim; y++) for (int x = Colours.Rim; x < N - Colours.Rim; x++)
                if (Joined(x, y) is var j && j > top) (top, fx, fy) = (j, x, y);
        double Between(double a, double m, double c) // the top of the parabola through three cells
        {
            double bend = a - 2 * m + c;
            return bend < 0 ? Math.Clamp((a - c) / (2 * bend), -0.5, 0.5) : 0;
        }
        double fit = Joined(fx, fy), dx = 0, dy = 0;
        if (fx is > 0 and < N - 1) dx = Between(Joined(fx - 1, fy), fit, Joined(fx + 1, fy));
        if (fy is > 0 and < N - 1) dy = Between(Joined(fx, fy - 1), fit, Joined(fx, fy + 1));
        return new(at.X + (fx + dx - N / 2) * at.W * Around / N, at.Y + (fy + dy - N / 2) * at.H * Around / N, high, clear, Colours.Contrast(_alike, fx, fy), fit);
    }

    static float[][] Planes() => [.. Enumerable.Range(0, Kinds).Select(_ => new float[Cells])];

    static float[] MakeWindow()
    {
        var w = new float[Cells];
        for (int y = 0; y < N; y++) for (int x = 0; x < N; x++)
            w[y * N + x] = (float)(0.25 * (1 - Math.Cos(2 * Math.PI * x / N)) * (1 - Math.Cos(2 * Math.PI * y / N)));
        return w;
    }

    static (float[], float[]) MakeGoal()
    {
        float[] re = new float[Cells], im = new float[Cells];
        for (int y = 0; y < N; y++) for (int x = 0; x < N; x++)
            re[y * N + x] = (float)Math.Exp(-(Math.Pow(x - N / 2, 2) + Math.Pow(y - N / 2, 2)) / (2 * 2.0 * 2.0));
        Fourier.Forward(re, im);
        return (re, im);
    }

    // Where does the thing under the finger end?

    /// <summary>The box that holds the most worth and what lies in the middle of these n x n cells; null if nothing there is worth anything.</summary>
    internal static (int Left, int Right, int Top, int Bottom)? BestBox(double[] worth, int n)
    {
        // Only what hangs together with the middle counts; gaps of one cell do not matter.
        var reached = new bool[n * n];
        var next = new Queue<int>();
        void Visit(int cx, int cy, int gap)
        {
            for (int gy = Math.Max(0, cy - gap); gy <= Math.Min(n - 1, cy + gap); gy++) for (int gx = Math.Max(0, cx - gap); gx <= Math.Min(n - 1, cx + gap); gx++)
                if (worth[gy * n + gx] > 0 && !reached[gy * n + gx]) { reached[gy * n + gx] = true; next.Enqueue(gy * n + gx); }
        }
        Visit(n / 2, n / 2, 3);
        while (next.Count > 0) { int i = next.Dequeue(); Visit(i % n, i / n, 2); }
        for (int i = 0; i < worth.Length; i++) if (worth[i] > 0 && !reached[i]) worth[i] = -0.3;
        // For each pair of rows, the best stretch to the left and to the right of the middle.
        double most = 0;
        (int, int, int, int)? best = null;
        var column = new double[n];
        for (int t = n / 2; t >= 0; t--)
        {
            Array.Clear(column);
            for (int gx = 0; gx < n; gx++) for (int gy = t; gy < n / 2; gy++) column[gx] += worth[gy * n + gx];
            for (int d = n / 2; d < n; d++)
            {
                for (int gx = 0; gx < n; gx++) column[gx] += worth[d * n + gx];
                double sum = 0, bestLeft = double.MinValue, bestRight = 0; int l = n / 2, r = n / 2;
                for (int gx = n / 2; gx >= 0; gx--) if ((sum += column[gx]) > bestLeft) (bestLeft, l) = (sum, gx);
                sum = 0;
                for (int gx = n / 2 + 1; gx < n; gx++) if ((sum += column[gx]) > bestRight) (bestRight, r) = (sum, gx);
                if (bestLeft + bestRight > most) (most, best) = (bestLeft + bestRight, (l, r, t, d));
            }
        }
        return best;
    }

    /// <summary>The box around the thing at this point.</summary>
    public static Spot Outline(Shot s, double x, double y)
    {
        var box = ByColour(s, x, y);
        // At night nearly everything is of the same few dark colours, and that box takes in the trees and the sky as well.
        return Apart(s, box, out double dark) >= 0.56 || dark < 0.5 ? box : BySides(s, x, y);
    }

    /// <summary>How different the colours in a box are from those around it: from 0, the same, to 1.</summary>
    /// <param name="dark">The share of the box that is nearly black.</param>
    static double Apart(Shot s, Spot at, out double dark)
    {
        double[] mine = new double[512], others = new double[512];
        double m = 0, o = 0, black = 0;
        for (int py = Math.Max(0, (int)(at.Y - at.H)); py < Math.Min(s.Height, at.Y + at.H); py += 2)
            for (int px = Math.Max(0, (int)(at.X - at.W)); px < Math.Min(s.Width, at.X + at.W); px += 2)
            {
                int i = (py * s.Width + px) * 4, k = (s.Pixels[i] >> 5) * 64 + (s.Pixels[i + 1] >> 5) * 8 + (s.Pixels[i + 2] >> 5);
                if (Math.Abs(px - at.X) <= at.W / 2 && Math.Abs(py - at.Y) <= at.H / 2) { mine[k]++; m++; if (s.Pixels[i] < 48 && s.Pixels[i + 1] < 48 && s.Pixels[i + 2] < 48) black++; } else { others[k]++; o++; }
            }
        dark = black / Math.Max(1, m);
        if (m < 1 || o < 1) return 0;
        double sum = 0;
        for (int k = 0; k < mine.Length; k++) { double a = mine[k] / m, b = others[k] / o; if (a + b > 0) sum += (a - b) * (a - b) / (a + b); }
        return sum / 2;
    }

    /// <summary>
    /// The box around the thing at this point. Learns which colours lie at the point and which far around it, and takes the
    /// box that holds the most of the first and the least of the others; then once more with the colours of that box.
    /// </summary>
    static Spot ByColour(Shot s, double x, double y)
    {
        const int n = 72, bins = 8 * 8 * 8;
        double reach = s.Height * 0.36, step = 2 * reach / n;
        var kind = new int[n * n]; // the colour of each point of a grid around the finger, or -1 beyond the picture
        for (int gy = 0; gy < n; gy++) for (int gx = 0; gx < n; gx++)
        {
            int px = (int)Math.Floor(x - reach + (gx + 0.5) * step), py = (int)Math.Floor(y - reach + (gy + 0.5) * step);
            int i = (py * s.Width + px) * 4;
            kind[gy * n + gx] = px < 0 || py < 0 || px >= s.Width || py >= s.Height ? -1 : (s.Pixels[i] >> 5) * 64 + (s.Pixels[i + 1] >> 5) * 8 + (s.Pixels[i + 2] >> 5);
        }
        var usual = new Spot(x, y, s.Height * 0.12, s.Height * 0.12);
        const int first = 2; // cells: about as large as a fingertip's middle
        int left = n / 2 - first, right = n / 2 + first, top = left, bottom = right;
        var worth = new double[n * n];
        for (int round = 0; round < 4; round++)
        {
            double[] mine = new double[bins], others = new double[bins];
            double mineAll = 0, othersAll = 0;
            int gapX = Math.Max(2, (right - left) / 8), gapY = Math.Max(2, (bottom - top) / 8);
            for (int gy = 0; gy < n; gy++) for (int gx = 0; gx < n; gx++)
            {
                int k = kind[gy * n + gx];
                if (k < 0) continue;
                if (gx >= left && gx <= right && gy >= top && gy <= bottom)
                {
                    // Only the oval inside the box: what shows in its corners would otherwise soon count as part of the thing.
                    double u = (2.0 * gx - left - right) / (right - left + 1), v = (2.0 * gy - top - bottom) / (bottom - top + 1);
                    if (u * u + v * v < 0.8) { mine[k]++; mineAll++; }
                }
                else if (round == 0 ? Math.Max(Math.Abs(gx - n / 2), Math.Abs(gy - n / 2)) > n / 6 : gx < left - gapX || gx > right + gapX || gy < top - gapY || gy > bottom + gapY) { others[k]++; othersAll++; }
            }
            if (mineAll < 4 || othersAll < 50) return usual;
            for (int i = 0; i < worth.Length; i++)
            {
                if (kind[i] < 0) { worth[i] = -1; continue; }
                double p = mine[kind[i]] / mineAll, q = others[kind[i]] / othersAll;
                double by = p + q < 1e-9 ? -0.3 : (p - q) / (p + q + 0.002) - 0.12;
                worth[i] = by < 0 ? by * 0.3 : by; // hardly anything is a box, so its corners may show what is behind
            }
            if (BestBox(worth, n) is not { } box) return usual;
            (left, right, top, bottom) = box;
        }
        double w = (right - left + 1) * step, h = (bottom - top + 1) * step;
        // As large as all that was looked at: that is the ground or the sky. Hardly anything: a pattern on something larger.
        if (w > reach * 1.8 || h > reach * 1.8 || w * h < Math.Pow(s.Height * 0.03, 2)) return usual;
        double longer = Math.Max(w, h), least = longer / 3.5; // a very thin box sees too little
        return new(x - reach + (left + right + 1) / 2.0 * step, y - reach + (top + bottom + 1) / 2.0 * step, Math.Max(w, least), Math.Max(h, least));
    }

    /// <summary>
    /// The same by the four sides: of all boxes the one whose sides each part different colours. A box that is too small has
    /// more of the thing just outside, and one that is too large has the surroundings on both sides of an edge.
    /// </summary>
    static Spot BySides(Shot s, double x, double y)
    {
        const int n = 48, step = 2, middle = n / 2;
        const double beside = 0.15, within = 0.2, corners = 0.3; // how wide the strips along a side are, and how much of its ends is left out, for hardly anything is a box
        const double beyond = 0.35;   // what a side counts that lies outside the picture
        const double larger = 0.2;    // of two that fit as well, the larger is the whole and the smaller a part of it
        double reach = s.Height * 0.36, cell = 2 * reach / n;
        var usual = new Spot(x, y, s.Height * 0.12, s.Height * 0.12);

        // The colour of each cell around the finger, numbered in the order in which they turn up.
        var number = new Dictionary<int, int>();
        var kind = new int[n * n];
        for (int gy = 0; gy < n; gy++) for (int gx = 0; gx < n; gx++)
        {
            double r = 0, g = 0, b = 0; int inside = 0;
            for (int part = 0; part < 4; part++)
            {
                int px = (int)Math.Floor(x - reach + (gx + 0.25 + part % 2 * 0.5) * cell), py = (int)Math.Floor(y - reach + (gy + 0.25 + part / 2 * 0.5) * cell);
                if (px < 0 || py < 0 || px >= s.Width || py >= s.Height) continue;
                int i = (py * s.Width + px) * 4;
                b += s.Pixels[i]; g += s.Pixels[i + 1]; r += s.Pixels[i + 2]; inside++;
            }
            if (inside < 2) { kind[gy * n + gx] = -1; continue; }
            int of = Tone.Of(r / inside, g / inside, b / inside);
            if (!number.TryGetValue(of, out int k)) number[of] = k = number.Count;
            kind[gy * n + gx] = k;
        }
        int all = number.Count, wide = all + 1;
        if (all < 2) return usual;

        // How many of each kind lie above and to the left, and last how many cells in all: any box is then told from its corners.
        var sums = new int[(n + 1) * (n + 1) * wide];
        var row = new int[wide];
        for (int gy = 0; gy < n; gy++)
        {
            Array.Clear(row);
            for (int gx = 0; gx < n; gx++)
            {
                if (kind[gy * n + gx] is >= 0 and var k) { row[k]++; row[all]++; }
                int here = ((gy + 1) * (n + 1) + gx + 1) * wide, above = (gy * (n + 1) + gx + 1) * wide;
                for (int c = 0; c < wide; c++) sums[here + c] = sums[above + c] + row[c];
            }
        }

        // How different two strips are, from 0 to 1; each given as left, right, top and bottom.
        double Differ(int l, int r, int t, int b, int l2, int r2, int t2, int b2)
        {
            if (r2 <= l2 || b2 <= t2) return beyond;
            int p1 = (b * (n + 1) + r) * wide, p2 = (t * (n + 1) + r) * wide, p3 = (b * (n + 1) + l) * wide, p4 = (t * (n + 1) + l) * wide;
            int q1 = (b2 * (n + 1) + r2) * wide, q2 = (t2 * (n + 1) + r2) * wide, q3 = (b2 * (n + 1) + l2) * wide, q4 = (t2 * (n + 1) + l2) * wide;
            double p = sums[p1 + all] - sums[p2 + all] - sums[p3 + all] + sums[p4 + all], q = sums[q1 + all] - sums[q2 + all] - sums[q3 + all] + sums[q4 + all];
            if (p < 3 || q < 3) return beyond;
            double sum = 0;
            for (int c = 0; c < all; c++)
            {
                int pc = sums[p1 + c] - sums[p2 + c] - sums[p3 + c] + sums[p4 + c], qc = sums[q1 + c] - sums[q2 + c] - sums[q3 + c] + sums[q4 + c];
                if (pc + qc == 0) continue;
                double a = pc / p, o = qc / q;
                sum += (a - o) * (a - o) / (a + o);
            }
            return sum / 2;
        }

        double most = 0;
        (int L, int R, int T, int B) box = default;
        for (int l = middle - 2; l >= 0; l -= step) for (int r = middle + 2; r <= n; r += step)
        {
            int w = r - l;
            double asideX = Math.Abs((l + r) / 2.0 - middle) / w;
            if (asideX > 0.42 || w > n * 0.95) continue; // the finger does not aim at the edge
            int ix = Math.Max(1, (int)Math.Round(w * within)), cx = (int)Math.Round(w * corners), ox = Math.Max(1, (int)Math.Round(w * beside));
            for (int t = middle - 2; t >= 0; t -= step) for (int b = middle + 2; b <= n; b += step)
            {
                int h = b - t;
                double asideY = Math.Abs((t + b) / 2.0 - middle) / h;
                if (asideY > 0.42 || h > n * 0.95 || w > h * 3.5 || h > w * 3.5) continue;
                int iy = Math.Max(1, (int)Math.Round(h * within)), cy = (int)Math.Round(h * corners), oy = Math.Max(1, (int)Math.Round(h * beside));
                double Part(double differs) => 1 / Math.Pow(Math.Max(differs, 0.01), 2); // the worst side says most
                double sides = Part(Differ(l, l + ix, t + cy, b - cy, Math.Max(0, l - ox), l, t + cy, b - cy)) + Part(Differ(r - ix, r, t + cy, b - cy, r, Math.Min(n, r + ox), t + cy, b - cy))
                    + Part(Differ(l + cx, r - cx, t, t + iy, l + cx, r - cx, Math.Max(0, t - oy), t)) + Part(Differ(l + cx, r - cx, b - iy, b, l + cx, r - cx, b, Math.Min(n, b + oy)));
                double fits = Math.Sqrt(4 / sides) * Math.Pow(w * h / (double)(n * n), larger) * Math.Exp(-asideX * asideX - asideY * asideY);
                if (fits > most) (most, box) = (fits, (l, r, t, b));
            }
        }
        if (most < 0.02) return usual; // everything looks the same here
        double wideness = (box.R - box.L) * cell, height = (box.B - box.T) * cell, least = Math.Max(wideness, height) / 3.5;
        return new(x - reach + (box.L + box.R) / 2.0 * cell, y - reach + (box.T + box.B) / 2.0 * cell, Math.Max(wideness, least), Math.Max(height, least));
    }
}

/// <summary>
/// Sorts colours into kinds. The steps are finer where it is dark: at night a black car, the trees and the sky lie close together,
/// and in equal steps they would all be of one kind.
/// </summary>
static class Tone
{
    const int Steps = 8;
    public const int Kinds = Steps * Steps * Steps;
    static readonly byte[] Step = [.. Enumerable.Range(0, 256).Select(v => (byte)Math.Min(Steps - 1, Steps * Math.Pow(v / 256.0, 0.5)))];
    public static int Of(double r, double g, double b) => (Step[(int)r] * Steps + Step[(int)g]) * Steps + Step[(int)b];
}

/// <summary>Which colours belong to the thing, and which to what is around it.</summary>
sealed class Colours
{
    const int N = Fourier.N, Half = 12; // the thing takes up 64 / 2.6 cells
    public const int Rim = 17;          // from its middle to the end of the ring around it
    const int Bins = 512;
    readonly double[] _mine = new double[Bins], _others = new double[Bins], _share = new double[Bins];
    readonly double[] _map = new double[(N + 1) * (N + 1)];
    double[] _sums = [];

    /// <summary>How much more of its colours lie inside than around it, usually: from 0, no difference, to 1.</summary>
    public double Usual { get; private set; }
    /// <summary>Whether the colours differ enough to tell the thing from the rest.</summary>
    public bool Tell => Usual > 0.3;

    public Func<double, double, double, double>? Own => Tell ? (r, g, b) => _share[Bin(Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255))] : null;

    // Equal steps: finer ones in the dark leave too few for bright cars, and then it takes up with another one.
    static int Bin(double r, double g, double b) => (int)r >> 5 << 6 | (int)g >> 5 << 3 | (int)b >> 5;

    public void Learn(double[] rgb, double rate)
    {
        double[] mine = new double[Bins], others = new double[Bins];
        double m = 0, o = 0;
        for (int y = 0, i = 0; y < N; y++) for (int x = 0; x < N; x++, i++)
        {
            int k = Bin(rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]);
            double u = (x - N / 2) / (double)Half, v = (y - N / 2) / (double)Half;
            if (u * u + v * v < 0.8) { mine[k]++; m++; }
            else if (Math.Abs(u) > 1.2 || Math.Abs(v) > 1.2) { others[k]++; o++; }
        }
        for (int k = 0; k < Bins; k++)
        {
            _mine[k] += (mine[k] / m - _mine[k]) * rate; _others[k] += (others[k] / o - _others[k]) * rate;
            _share[k] = _mine[k] / (_mine[k] + _others[k] + 0.003);
        }
        Map(rgb, _map);
        Usual += (Contrast(_map, N / 2, N / 2) - Usual) * Math.Min(1, rate * 2);
    }

    /// <summary>Sums from the corner up to each cell, from which the average of any box is quickly told.</summary>
    public void Map(double[] rgb, double[] sums)
    {
        for (int y = 0, i = 0; y < N; y++)
        {
            double row = 0;
            for (int x = 0; x < N; x++, i++) sums[(y + 1) * (N + 1) + x + 1] = sums[y * (N + 1) + x + 1] + (row += _share[Bin(rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2])]);
        }
    }

    static double Sum(double[] s, int wide, int l, int t, int r, int b) => s[b * wide + r] - s[t * wide + r] - s[b * wide + l] + s[t * wide + l];

    /// <summary>How well a box of the usual size fits around this cell.</summary>
    public static double Contrast(double[] sums, int x, int y)
    {
        if (x < Rim || y < Rim || x >= N - Rim || y >= N - Rim) return 0;
        double inside = Sum(sums, N + 1, x - Half, y - Half, x + Half + 1, y + Half + 1), all = Sum(sums, N + 1, x - Rim, y - Rim, x + Rim + 1, y + Rim + 1);
        const double own = (2 * Half + 1) * (2 * Half + 1), ring = (2 * Rim + 1) * (2 * Rim + 1) - own;
        return inside / own - (all - inside) / ring;
    }

    /// <summary>All that hangs together with the middle of this spot and has these colours.</summary>
    public Spot? Whole(Shot s, Spot at)
    {
        const int n = 48;
        double reach = 1.6 * Math.Max(at.W, at.H), step = 2 * reach / n;
        var worth = new double[n * n];
        for (int gy = 0; gy < n; gy++) for (int gx = 0; gx < n; gx++)
        {
            int px = (int)Math.Floor(at.X - reach + (gx + 0.5) * step), py = (int)Math.Floor(at.Y - reach + (gy + 0.5) * step), i = (py * s.Width + px) * 4;
            double v = px < 0 || py < 0 || px >= s.Width || py >= s.Height ? -1 : 2 * _share[Bin(s.Pixels[i + 2], s.Pixels[i + 1], s.Pixels[i])] - 1;
            worth[gy * n + gx] = v < 0 ? v * 0.3 : v;
        }
        if (ObjectTracker.BestBox(worth, n) is not { } b) return null;
        double w = (b.Right - b.Left + 1) * step, h = (b.Bottom - b.Top + 1) * step, least = Math.Max(w, h) / 3.5;
        return new(at.X - reach + (b.Left + b.Right + 1) / 2.0 * step, at.Y - reach + (b.Top + b.Bottom + 1) / 2.0 * step, Math.Max(w, least), Math.Max(h, least));
    }

    /// <summary>Where in the whole picture things of these colours and about this size are, no further away than this; the best ones.</summary>
    public List<Spot> Find(Shot s, Spot was, double reach)
    {
        const int step = 2;
        int w = s.Width / step, h = s.Height / step, wide = w + 1;
        if (_sums.Length != wide * (h + 1)) _sums = new double[wide * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            double row = 0;
            for (int x = 0; x < w; x++)
            {
                int i = (y * step * s.Width + x * step) * 4;
                _sums[(y + 1) * wide + x + 1] = _sums[y * wide + x + 1] + (row += _share[Bin(s.Pixels[i + 2], s.Pixels[i + 1], s.Pixels[i])]);
            }
        }
        double least = Usual * 0.6; var all = new List<(double Fit, Spot At)>();
        foreach (double size in new[] { 1, 0.75, 0.55, 1.3 })
            foreach (double shape in new[] { 1, 1.4, 0.7 }) // from the side a car is wider than from behind
            {
                int hw = Math.Max(1, (int)(was.W * size * Math.Sqrt(shape) / step / 2)), hh = Math.Max(1, (int)(was.H * size / Math.Sqrt(shape) / step / 2)), rw = hw + Math.Max(1, hw * 2 / 5), rh = hh + Math.Max(1, hh * 2 / 5);
                double own = (2 * hw + 1) * (2 * hh + 1);
                for (int y = hh + 1; y < h - hh - 1; y++) for (int x = hw + 1; x < w - hw - 1; x++)
                {
                    double inside = Sum(_sums, wide, x - hw, y - hh, x + hw + 1, y + hh + 1);
                    if (inside < least * own) continue;
                    double far = Math.Sqrt(Math.Pow(x * step - was.X, 2) + Math.Pow(y * step - was.Y, 2));
                    if (far > reach) continue;
                    int l = Math.Max(0, x - rw), t = Math.Max(0, y - rh), r = Math.Min(w, x + rw + 1), b = Math.Min(h, y + rh + 1); // at the edge there is less around it
                    double sum = Sum(_sums, wide, l, t, r, b), ring = (r - l) * (b - t) - own;
                    double fit = (inside / own - (sum - inside) / ring) * (1 - 0.15 * far / reach) * (1 - 0.1 * Math.Abs(Math.Log(size))); // near and as large as before is likelier
                    if (fit > least) all.Add((fit, new Spot(x * step + step / 2.0, y * step + step / 2.0, (2 * hw + 1) * step, (2 * hh + 1) * step)));
                }
            }
        var best = new List<Spot>();
        foreach (var (_, at) in all.OrderByDescending(a => a.Fit))
        {
            if (best.Any(b => Math.Abs(b.X - at.X) < was.W / 2 && Math.Abs(b.Y - at.Y) < was.H / 2)) continue;
            best.Add(at);
            if (best.Count == 4) break;
        }
        return best;
    }
}

/// <summary>Small pictures of one thing from several sides, and how much something else looks like them.</summary>
sealed class Album
{
    const int Cells = 8, Rim = 1, Wide = Cells + 2 * Rim, Most = 24;
    static readonly double[] Weight = MakeWeight();
    readonly List<double[]> _pages = [];
    public int Count => _pages.Count;

    static double[] MakeWeight()
    {
        var w = new double[Cells * Cells];
        for (int y = 0; y < Cells; y++) for (int x = 0; x < Cells; x++)
        {
            double u = (x + 0.5) * 2 / Cells - 1, v = (y + 0.5) * 2 / Cells - 1;
            w[y * Cells + x] = u * u + v * v < 1 ? 1 : 0.35; // the corners of the box may show what is behind
        }
        double all = w.Sum();
        return [.. w.Select(x => x / all)];
    }

    /// <summary>Brightness and two colours of each cell of the box and one more around it.</summary>
    static double[] Take(Shot s, Spot at)
    {
        var all = new double[Wide * Wide * 3];
        double stepX = at.W / Cells, stepY = at.H / Cells;
        int more = Math.Clamp((int)Math.Ceiling(Math.Max(stepX, stepY)), 2, 4);
        for (int y = 0; y < Wide; y++) for (int x = 0; x < Wide; x++)
        {
            double r = 0, g = 0, b = 0;
            for (int v = 0; v < more; v++) for (int u = 0; u < more; u++)
            {
                int px = Math.Clamp((int)(at.X + (x - Wide / 2.0 + (u + 0.5) / more) * stepX), 0, s.Width - 1), py = Math.Clamp((int)(at.Y + (y - Wide / 2.0 + (v + 0.5) / more) * stepY), 0, s.Height - 1);
                int i = (py * s.Width + px) * 4;
                b += s.Pixels[i]; g += s.Pixels[i + 1]; r += s.Pixels[i + 2];
            }
            double share = 1.0 / (more * more), light = (0.3 * r + 0.59 * g + 0.11 * b) * share;
            int k = (y * Wide + x) * 3;
            (all[k], all[k + 1], all[k + 2]) = (light, (r * share - light) / (light + 40), (b * share - light) / (light + 40)); // colours without the light on them
        }
        return all;
    }

    /// <summary>How much of the thing on this page is there as well when the page is laid on these cells. Each cell counts by itself, so something in front takes away only what it covers.</summary>
    static double Compare(double[] page, double[] all, int dx, int dy)
    {
        double alike = 0;
        for (int y = 0, i = 0; y < Cells; y++) for (int x = 0; x < Cells; x++, i++)
        {
            int k = ((y + dy) * Wide + x + dx) * 3, p = i * 4;
            double light = (page[p] - all[k]) / 40, red = (page[p + 1] - all[k + 1]) / 0.1, blue = (page[p + 2] - all[k + 2]) / 0.1;
            alike += page[p + 3] * Math.Exp(-0.5 * (light * light + red * red + blue * blue));
        }
        return alike;
    }

    /// <summary>From 0, nothing like it, to 1, the same.</summary>
    public double Like(Shot s, Spot at)
    {
        var all = Take(s, at);
        double best = 0;
        for (int dy = 0; dy <= 2 * Rim; dy++) for (int dx = 0; dx <= 2 * Rim; dx++)
            foreach (var p in _pages) best = Math.Max(best, Compare(p, all, dx, dy));
        return best;
    }

    /// <param name="own">How likely a colour belongs to the thing and not to what is around it, or null if that cannot be told.</param>
    public void Add(Shot s, Spot at, Func<double, double, double, double>? own)
    {
        if (_pages.Count == Most) _pages.RemoveAt(1 + _pages.Count / 3); // the first stays for good
        var all = Take(s, at);
        var page = new double[Cells * Cells * 4];
        double sum = 0;
        for (int y = 0, i = 0; y < Cells; y++) for (int x = 0; x < Cells; x++, i++)
        {
            int k = ((y + Rim) * Wide + x + Rim) * 3;
            double light = all[k], red = all[k + 1] * (light + 40) + light, blue = all[k + 2] * (light + 40) + light, green = (light - 0.3 * red - 0.11 * blue) / 0.59;
            (page[i * 4], page[i * 4 + 1], page[i * 4 + 2]) = (light, all[k + 1], all[k + 2]);
            sum += page[i * 4 + 3] = Weight[i] * (own is null ? 1 : 0.08 + own(red, green, blue));
        }
        for (int i = 0; i < Cells * Cells; i++) page[i * 4 + 3] /= sum;
        _pages.Add(page);
    }
}

/// <summary>How far the whole picture moved since the last one, which is what the camera did.</summary>
sealed class Sway
{
    const int N = Fourier.N;
    static readonly float[] Window = [.. Enumerable.Range(0, N * N).Select(i => (float)(0.25 * (1 - Math.Cos(2 * Math.PI * (i % N) / N)) * (1 - Math.Cos(2 * Math.PI * (i / N) / N))))];
    float[]? _re, _im;
    double _wentX, _wentY;
    int _leaps;
    (double X, double Y) _step; // the last one, which goes on for a picture that cannot be read

    /// <returns>In points of the picture; nothing if it cannot be told.</returns>
    public (double X, double Y) Next(Shot s)
    {
        // The middle of the picture, or small movements could not be told from none.
        double side = Math.Min(s.Width, s.Height) * 0.75, step = side / N;
        var (re, im) = Edges(s, side);
        // Counted from a picture a while ago and not from the last one: a slow turn is less than one cell in each step.
        if (_re is null || _im is null) { (_re, _im) = (re, im); return (0, 0); }
        if (Shift(re, im, _re, _im) is not { } went) { (_re, _im, _wentX, _wentY) = (re, im, 0, 0); return _step = (_step.X * 0.8, _step.Y * 0.8); }
        var now = (X: (went.X - _wentX) * step, Y: (went.Y - _wentY) * step);
        // A camera speeds up little by little. A sudden leap is a row of windows taken for the next one, unless it goes on.
        double leap = Math.Abs(now.X - _step.X) + Math.Abs(now.Y - _step.Y);
        if (leap > 4 + 0.5 * (Math.Abs(_step.X) + Math.Abs(_step.Y)) && _leaps++ < 5) { (_re, _im, _wentX, _wentY) = (re, im, 0, 0); return _step; }
        _leaps = 0;
        _step = now;
        (_wentX, _wentY) = (went.X, went.Y);
        if (Math.Abs(went.X) + Math.Abs(went.Y) > 6) (_re, _im, _wentX, _wentY) = (re, im, 0, 0);
        return _step;
    }

    /// <summary>How far the second picture is shifted from the first, in shares of the square that is looked at. Null if they have nothing in common.</summary>
    public static (double X, double Y, double Clear)? Between(Shot a, Shot b, double share = 1)
    {
        var (re, im) = Edges(b, Math.Min(b.Width, b.Height) * share);
        var (oldRe, oldIm) = Edges(a, Math.Min(a.Width, a.Height) * share);
        return Shift(re, im, oldRe, oldIm) is { } s ? (s.X / N, s.Y / N, s.Clear) : null;
    }

    /// <summary>How many degrees the second picture is turned clockwise against the first, about its middle. Null if it cannot be told.</summary>
    /// <param name="likely">What to believe in when it fits nearly as well as the best: seen from above, a pattern of squares fits many ways.</param>
    public static double? Turned(Shot a, Shot b, double? likely = null)
    {
        double side = Math.Min(a.Width, a.Height) * 0.9;
        var (oldRe, oldIm) = Edges(a, side);
        double Clear(double angle) { var (re, im) = Edges(b, side, angle); return Shift(re, im, oldRe, oldIm) is { } s && Math.Abs(s.X) + Math.Abs(s.Y) < N / 5 ? s.Clear : 0; }
        double best = 0, most = Clear(0);
        foreach (double step in new[] { 3.0, 1.0 })
        {
            double around = best;
            for (double d = step == 3 ? -60 : -2; d <= (step == 3 ? 60 : 2); d += step) if (Clear(around + d) is var c && c > most) (best, most) = (around + d, c);
        }
        if (likely is { } usual && Math.Abs(best - usual) > 5)
        {
            double at = usual, fits = 0;
            for (double d = -5; d <= 5; d++) if (Clear(usual + d) is var c && c > fits) (at, fits) = (usual + d, c);
            if (fits > most * 0.6 && fits > Clear(0) * 1.15) return at;
        }
        return most > 0 ? best : null;
    }

    /// <summary>Whether the second picture stands like the first again, and not turned by these degrees as it was before.</summary>
    public static bool Level(Shot a, Shot b, double turned)
    {
        double side = Math.Min(a.Width, a.Height) * 0.9;
        var (oldRe, oldIm) = Edges(a, side);
        double Best(double around)
        {
            double most = 0;
            for (double d = -3; d <= 3; d++) { var (re, im) = Edges(b, side, around + d); if (Shift(re, im, oldRe, oldIm) is { } s && Math.Abs(s.X) + Math.Abs(s.Y) < N / 5) most = Math.Max(most, s.Clear); }
            return most;
        }
        double level = Best(0);
        for (double d = 7; d < Math.Abs(turned) + 3; d += 7) if (Best(Math.CopySign(d, turned)) >= level) return false; // not half way either
        return level > 0;
    }

    /// <summary>The outlines in a square in the middle, turned by some degrees, ready to be compared. Edges only: a bright sky says nothing about where things are.</summary>
    static (float[] Re, float[] Im) Edges(Shot s, double side, double angle = 0)
    {
        float[] re = new float[N * N], im = new float[N * N], light = new float[N * N];
        double step = side / N, cos = Math.Cos(angle * Math.PI / 180), sin = Math.Sin(angle * Math.PI / 180);
        int more = Math.Clamp((int)step, 1, 4);
        for (int y = 0, i = 0; y < N; y++) for (int x = 0; x < N; x++, i++)
        {
            int sum = 0;
            for (int v = 0; v < more; v++) for (int u = 0; u < more; u++)
            {
                double dx = (x + (u + 0.5) / more) * step - side / 2, dy = (y + (v + 0.5) / more) * step - side / 2;
                int px = Math.Clamp((int)(s.Width / 2.0 + dx * cos - dy * sin), 0, s.Width - 1), py = Math.Clamp((int)(s.Height / 2.0 + dx * sin + dy * cos), 0, s.Height - 1);
                int k = (py * s.Width + px) * 4;
                sum += s.Pixels[k] + 2 * s.Pixels[k + 1] + s.Pixels[k + 2];
            }
            light[i] = (float)sum / (more * more);
        }
        for (int y = 0, i = 0; y < N; y++) for (int x = 0; x < N; x++, i++)
            re[i] = (4 * light[i] - light[y * N + Math.Max(x - 1, 0)] - light[y * N + Math.Min(x + 1, N - 1)] - light[Math.Max(y - 1, 0) * N + x] - light[Math.Min(y + 1, N - 1) * N + x]) * Window[i];
        Fourier.Forward(re, im);
        return (re, im);
    }

    static (double X, double Y, double Clear)? Shift(float[] re, float[] im, float[] oldRe, float[] oldIm)
    {
        float[] a = new float[N * N], b = new float[N * N];
        double usual = 0;
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = re[i] * oldRe[i] + im[i] * oldIm[i]; b[i] = im[i] * oldRe[i] - re[i] * oldIm[i];
            usual += Math.Sqrt(a[i] * a[i] + b[i] * b[i]);
        }
        float floor = (float)(usual / a.Length * 0.3) + 1e-6f;
        for (int i = 0; i < a.Length; i++) { float d = 1 / (MathF.Sqrt(a[i] * a[i] + b[i] * b[i]) + floor); a[i] *= d; b[i] *= d; }
        Fourier.Back(a, b);
        int best = 0; double mean = 0, spread = 0;
        for (int i = 0; i < a.Length; i++) { if (a[i] > a[best]) best = i; mean += a[i]; spread += (double)a[i] * a[i]; }
        mean /= a.Length; spread = Math.Sqrt(Math.Max(spread / a.Length - mean * mean, 1e-12));
        double clear = (a[best] - mean) / spread;
        if (clear < 8) return null;
        int bx = best % N, by = best / N;
        double Around(int x, int y) => Math.Max(0, a[(y + N) % N * N + (x + N) % N]);
        double left = Around(bx - 1, by), right = Around(bx + 1, by), up = Around(bx, by - 1), low = Around(bx, by + 1), top = a[best];
        double fx = bx + (right > left ? right / (right + top) : -left / (left + top)), fy = by + (low > up ? low / (low + top) : -up / (up + top));
        if (fx > N / 2) fx -= N; if (fy > N / 2) fy -= N;
        return (fx, fy, clear);
    }
}

/// <summary>Fourier transforms of pictures of 64 x 64 points, in place.</summary>
static class Fourier
{
    public const int N = 64;
    const int Bits = 6;
    static readonly float[] Cos = [.. Enumerable.Range(0, N / 2).Select(i => (float)Math.Cos(2 * Math.PI * i / N))];
    static readonly float[] Sin = [.. Enumerable.Range(0, N / 2).Select(i => (float)Math.Sin(2 * Math.PI * i / N))];
    static readonly int[] Mirror = [.. Enumerable.Range(0, N).Select(i => { int r = 0; for (int b = 0; b < Bits; b++) if ((i >> b & 1) != 0) r |= 1 << (Bits - 1 - b); return r; })];

    public static void Forward(float[] re, float[] im) => All(re, im, -1);

    /// <summary>Two pictures at once, as the two halves of one of complex numbers.</summary>
    public static void Two(float[] re, float[] im, float[] re2, float[] im2)
    {
        Array.Copy(re2, im, re.Length);
        Forward(re, im);
        for (int y = 0; y < N; y++) for (int x = 0; x < N; x++)
        {
            int i = y * N + x, j = (N - y) % N * N + (N - x) % N;
            if (j < i) continue;
            float a = re[i], b = im[i], c = re[j], d = im[j];
            re[i] = re[j] = (a + c) / 2; im[i] = (b - d) / 2; im[j] = -im[i];
            re2[i] = re2[j] = (b + d) / 2; im2[i] = (c - a) / 2; im2[j] = -im2[i];
        }
    }

    public static void Back(float[] re, float[] im)
    {
        All(re, im, 1);
        for (int i = 0; i < re.Length; i++) { re[i] /= N * N; im[i] /= N * N; }
    }

    static void All(float[] re, float[] im, int sign)
    {
        for (int i = 0; i < N; i++) Line(re, im, i * N, 1, sign);
        for (int i = 0; i < N; i++) Line(re, im, i, N, sign);
    }

    static void Line(float[] re, float[] im, int from, int step, int sign)
    {
        Span<float> r = stackalloc float[N], m = stackalloc float[N];
        for (int i = 0; i < N; i++) { r[Mirror[i]] = re[from + i * step]; m[Mirror[i]] = im[from + i * step]; }
        for (int size = 2; size <= N; size *= 2)
        {
            int half = size / 2, turn = N / size;
            for (int start = 0; start < N; start += size)
                for (int k = 0; k < half; k++)
                {
                    float c = Cos[k * turn], s = sign * Sin[k * turn];
                    int a = start + k, b = a + half;
                    float tr = r[b] * c - m[b] * s, ti = r[b] * s + m[b] * c;
                    r[b] = r[a] - tr; m[b] = m[a] - ti; r[a] += tr; m[a] += ti;
                }
        }
        for (int i = 0; i < N; i++) { re[from + i * step] = r[i]; im[from + i * step] = m[i]; }
    }
}
