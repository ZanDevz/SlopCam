namespace SlopCam.Core;

/// <summary>
/// Turns the camera so that something stays in the middle. The game's camera trails behind the mouse and its pictures arrive
/// late, so steering by what the picture shows now would swing back and forth. This works out where the camera must have
/// been looking when the picture was made, from the mouse it was sent, and so in which direction the thing really is. All
/// angles are in degrees and count like the phone's.
///
/// For that it must know how late a picture is. A busy game keeps finished pictures waiting, a tenth of a second and more,
/// and with a wrong guess the camera swings wider and wider around a thing that stands still. So <see cref="Lateness"/> is
/// measured all the time, from how the thing moves in the picture when the camera turns.
/// </summary>
public sealed class FollowControl
{
    const double Catching = 0.7;    // seconds to bring it to the middle at first
    const double Ahead = 0.14;      // what LeadFilter leaves of the delay; a thing that moves steadily is met there
    const double MostSpeed = 260;   // degrees per second
    readonly double _lag;
    readonly Axis _yaw, _pitch;
    readonly Lateness _late;
    double _time, _seenAt = double.NegativeInfinity;

    /// <param name="lag">How long the game's camera trails behind the mouse, in seconds.</param>
    /// <param name="late">What is known about this game's delay. Keep it for the next time.</param>
    public FollowControl(double yaw, double pitch, double lag, Lateness? late = null)
    {
        _lag = lag;
        _late = late ?? new();
        (_yaw, _pitch) = (new(yaw, 0.7), new(pitch, 0.25));
    }

    public double Yaw => _yaw.Goal;
    public double Pitch => _pitch.Goal;

    /// <summary>The mouse was moved by this many degrees; call it for every step, also when it did not move.</summary>
    public void Moved(double yaw, double pitch, double dt)
    {
        _time += dt;
        _yaw.Turn(yaw, dt, _lag, _time);
        _pitch.Turn(pitch, dt, _lag, _time);
    }

    /// <summary>The thing was seen. </summary>
    /// <param name="x">How far to the right of the middle, as the tangent of the angle.</param>
    /// <param name="y">How far below the middle, the same way.</param>
    /// <param name="age">How long ago the game drew that picture, in seconds.</param>
    /// <param name="tilt">How far the camera looked up then, from the horizon, in degrees; about is enough.</param>
    public void Seen(double x, double y, double age, double tilt)
    {
        double at = _time - age, a = tilt * Math.PI / 180;
        // Looking up or down, the same step to the side is a larger turn.
        double ahead = Math.Cos(a) + y * Math.Sin(a), up = Math.Sin(a) - y * Math.Cos(a);
        double side = Math.Atan2(x, Math.Max(ahead, 0.15)) * 180 / Math.PI, height = Math.Atan2(up, Math.Sqrt(x * x + ahead * ahead)) * 180 / Math.PI;
        bool first = _time - _seenAt > 0.5; // or out of sight for so long that it may be anywhere: then the camera swings there as softly as at first
        _late.See(at, side, height - tilt, first, _yaw.CameraAt, _pitch.CameraAt);
        at -= _late.Seconds;
        // Counted in what the mouse has to do for it.
        _yaw.See(side / _late.Turns, at, first);
        _pitch.See((height - tilt) / _late.Turns, at, first);
        if (first) _begun = _time;
        _seenAt = _time;
    }
    double _begun;

    /// <summary>How far the camera should turn now. Where nothing was seen for a while, it comes to rest.</summary>
    public (double Yaw, double Pitch) Step(double dt, double lowest, double highest)
    {
        if (double.IsNegativeInfinity(_seenAt)) return (0, 0);
        double t = Math.Clamp((_time - _begun) / Catching, 0, 1), left = 1 - t * t * t * (t * (t * 6 - 15) + 10);
        double unseen = _time - _seenAt;
        return (_yaw.Step(_time, dt, unseen, left, double.MinValue, double.MaxValue), _pitch.Step(_time, dt, unseen, left, lowest, highest));
    }

    /// <param name="rolls">How many seconds worth of its way a thing out of sight is believed to go on. Things drive along the ground more than they climb.</param>
    sealed class Axis(double start, double rolls)
    {
        const double Trust = 0.24; // how much one picture counts against those before
        const double Memory = Lateness.Window + Lateness.Most + 0.4;
        readonly List<(double At, double Angle)> _was = [];
        double _sent = start, _camera = start, _speed; // what the mouse asked for, and what the camera made of it
        double _thing = start, _pace, _thingAt, _off;  // where the thing is and how fast it moves
        public double Goal { get; private set; } = start;

        public void Turn(double by, double dt, double lag, double now)
        {
            _sent += by;
            if (lag < 0.02) _camera = _sent;
            else
            {
                double w = 2 / lag, off = _camera - _sent, k = _speed + w * off, decay = Math.Exp(-w * dt);
                _camera = _sent + (off + k * dt) * decay;
                _speed = (_speed - w * k * dt) * decay;
            }
            _was.Add((now, _camera));
            if (_was[0].At < now - 2 * Memory) _was.RemoveRange(0, _was.FindIndex(w => w.At >= now - Memory));
        }

        /// <summary>Where the camera looked at that time, as far as the mouse tells.</summary>
        public double CameraAt(double t)
        {
            int low = 0, high = _was.Count; // the first one that is not before
            while (low < high) { int mid = (low + high) / 2; if (_was[mid].At < t) low = mid + 1; else high = mid; }
            if (low == _was.Count) return _camera;
            if (low == 0) return _was[0].Angle;
            var (before, after) = (_was[low - 1], _was[low]);
            return before.Angle + (after.Angle - before.Angle) * (t - before.At) / Math.Max(1e-6, after.At - before.At);
        }

        public void See(double beside, double at, bool first)
        {
            double there = CameraAt(at) + beside;
            if (first) { (_thing, _pace, _thingAt, _off) = (there, 0, at, Goal - there); return; }
            double dt = at - _thingAt;
            if (dt <= 0.001) return;
            _thingAt = at;
            double share = 1 - Math.Pow(1 - Trust, dt * 60);
            _thing += _pace * dt;
            double wrong = there - _thing;
            _thing += share * wrong;
            _pace += share * share / (2 - share) * wrong / dt;
        }

        public double Step(double now, double dt, double unseen, double left, double lowest, double highest)
        {
            // Out of sight, behind a tree say, it probably went on as before for a while. So the camera does too, and it comes back in the middle.
            double went = unseen < 0.05 ? now - _thingAt : now - _thingAt - unseen + 0.05 + rolls * (1 - Math.Exp(-(unseen - 0.05) / rolls));
            double want = Math.Clamp(_thing + _pace * (Math.Min(went, rolls + 0.3) + Ahead) + _off * left, lowest, highest);
            // After it came back, the camera hurries there instead of jumping.
            double step = Math.Clamp(want - Goal, -MostSpeed * dt, MostSpeed * dt);
            Goal += step;
            return step;
        }
    }
}
