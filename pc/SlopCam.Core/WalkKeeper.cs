namespace SlopCam.Core;

/// <summary>
/// Makes the freecam go where somebody walks with the phone. A freecam only knows keys that are down or up, and its speed
/// swings in softly on a spring. So this works out where the camera will come to rest from all keys so far, and presses them
/// for a moment whenever that is not yet where the phone is. Everything is counted in the game's studs, from the camera:
/// to its right, up, and ahead along the ground.
/// </summary>
public sealed class WalkKeeper
{
    public const double StudsPerMetre = 1 / 0.28;
    /// <summary>Studs a second with a key held, at the freecam's own speed.</summary>
    public const double FullSpeed = 64;
    /// <summary>The freecam is set to this share of its speed, so that a short press of a key is a short way.</summary>
    public const double Level = 0.25;
    /// <summary>How stiff the freecam's spring is, in swings a second: how quickly it gets to its speed. Players can set that in its menu.</summary>
    public double Stiff { get; set; } = UsualStiff;
    public const double UsualStiff = 1.5;
    double Spring => 2 * Math.PI * Stiff;
    double Ahead => Math.Min(0.5, 0.3 / Stiff); // seconds that the spring holds back
    const double Smooth = 0.12; // seconds to listen for how fast somebody walks
    const double Enough = 0.6; // of a press; less would only go to and fro
    const double Back = 1.1;
    const double Farthest = 30; // studs; what is still missing beyond that is given up, or it would go on long after everybody stopped

    readonly record struct Way(double Right, double Up, double Ahead)
    {
        public static Way operator +(Way a, Way b) => new(a.Right + b.Right, a.Up + b.Up, a.Ahead + b.Ahead);
        public static Way operator -(Way a, Way b) => a + b * -1;
        public static Way operator *(Way a, double k) => new(a.Right * k, a.Up * k, a.Ahead * k);
        public double Length => Math.Sqrt(Right * Right + Up * Up + Ahead * Ahead);
        /// <summary>The same way for somebody who has turned to the right by this much.</summary>
        public Way Turned(double degrees)
        {
            var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
            return new(Right * cos - Ahead * sin, Up, Ahead * cos + Right * sin);
        }
        /// <summary>From the ground's directions to those of a camera that looks up and leans clockwise.</summary>
        public Way ToCamera(double up, double lean)
        {
            var (s, c) = Math.SinCos(up * Math.PI / 180); var (sl, cl) = Math.SinCos(lean * Math.PI / 180);
            double ahead = Ahead * c + Up * s, over = Up * c - Ahead * s;
            return new(Right * cl - over * sl, over * cl + Right * sl, ahead);
        }
        public Way FromCamera(double up, double lean)
        {
            var (s, c) = Math.SinCos(up * Math.PI / 180); var (sl, cl) = Math.SinCos(lean * Math.PI / 180);
            double right = Right * cl + Up * sl, over = Up * cl - Right * sl;
            return new(right, over * c + Ahead * s, Ahead * c - over * s);
        }
    }

    Way _missing, _walks, _added; // what the camera is short of; how fast the phone goes, smoothed; what came since the last step
    Way _speed, _gains; // the camera's own, along its own directions: studs a second, and how that changes
    double _up, _lean;
    (int Right, int Up, int Ahead) _last; // the way each key went last

    /// <summary>The phone went this many metres.</summary>
    /// <param name="lag">How far the phone has turned to the right of where the game's camera looks by now, in degrees.</param>
    public void Walk(double right, double up, double ahead, double lag)
    {
        var way = (new Way(right, up, ahead) * StudsPerMetre).Turned(-lag);
        _missing += way; _added += way;
        if (_missing.Length > Farthest) _missing *= Farthest / _missing.Length;
    }

    /// <summary>Time passes, with these keys down.</summary>
    /// <param name="turned">Degrees that the game's camera turned to the right meanwhile.</param>
    /// <param name="speed">Studs a second that a key gives.</param>
    public void Step(double dt, double turned, double up, double lean, (int Right, int Up, int Ahead) keys, double speed)
    {
        (_up, _lean) = (up, lean);
        _walks = (_walks + (_added * (1 / dt) - _walks) * (1 - Math.Exp(-dt / Smooth))).Turned(turned);
        _added = default;
        var goal = new Way(keys.Right, keys.Up, keys.Ahead) * speed;
        Way off = _speed - goal, k = _gains + off * Spring;
        double decay = Math.Exp(-Spring * dt);
        var next = goal + (off + k * dt) * decay;
        _gains = (_gains - k * (Spring * dt)) * decay;
        _missing = (_missing - ((_speed + next) * (dt / 2)).FromCamera(up, lean)).Turned(turned);
        _speed = next;
    }

    /// <summary>How far the camera still goes by itself when every key is up.</summary>
    Way Coming => _speed * (2 / Spring) + _gains * (1 / (Spring * Spring));

    /// <summary>Which keys to hold for the next moment, and whether the slow one goes with them.</summary>
    /// <param name="press">Studs that one moment gives, and the same with the slow key down; equal if there is none.</param>
    /// <param name="enough">Share of a press that must be missing.</param>
    public (int Right, int Up, int Ahead, bool Slow) Keys(double press, double slowPress, double enough = Enough)
    {
        var way = (_missing + _walks * Ahead).ToCamera(_up, _lean) - Coming;
        double most = Math.Max(Math.Abs(way.Right), Math.Max(Math.Abs(way.Up), Math.Abs(way.Ahead)));
        bool slow = slowPress < press && most < 3 * slowPress;
        double one = slow ? slowPress : press;
        // Back again only if that is sure to be nearer, or it would rock to and fro where a press goes far.
        int Way(double by, ref int last)
        {
            int to = Math.Sign(by);
            if (Math.Abs(by) < one * (to == -last ? Math.Max(Back, enough) : enough)) return 0;
            return last = to;
        }
        return (Way(way.Right, ref _last.Right), Way(way.Up, ref _last.Up), Way(way.Ahead, ref _last.Ahead), slow);
    }

    /// <summary>A joystick flies the camera now. How fast somebody walks meanwhile, along the camera's directions, in studs a second.</summary>
    public (double Right, double Up, double Ahead) Ride()
    {
        _missing = Coming.FromCamera(_up, _lean); // nothing is owed afterwards
        var w = _walks.ToCamera(_up, _lean);
        return (w.Right, w.Up, w.Ahead);
    }

    /// <summary>
    /// The keys go along the camera's own directions, so a camera that looks down a little sinks with every step ahead. This
    /// turns a push of the joystick, meant along the ground, into what the keys must do for that.
    /// </summary>
    public static (double Right, double Up, double Ahead) AlongGround(double right, double up, double ahead, double looks, double lean)
    {
        var w = new Way(right, up, ahead).ToCamera(looks, lean);
        return (w.Right, w.Up, w.Ahead);
    }

    /// <summary>What is missing is no longer wanted.</summary>
    public void Forget() => (_missing, _walks, _added) = (Coming.FromCamera(_up, _lean), default, default);
}
