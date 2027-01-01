namespace SlopCam.Core;

/// <summary>
/// Knows how far up the game's camera looks, which the game never tells. A freecam starts wherever the player happened to
/// look, and stops at straight up and straight down: mouse movement beyond that is lost, and afterwards the camera would be
/// askew by as much. So this first pushes the camera all the way down, where it is certain to look at the ground, and from
/// there works out what the game's own spring and its two ends make of the mouse. Whenever the phone points almost straight
/// up or down, the camera is pushed against that end again, which wipes out all that went wrong since. Degrees from the horizon.
/// </summary>
public sealed class PitchKeeper
{
    const double End = 90;
    const double Soft = 78, Hurry = 2.8;    // from here on the camera hurries to the end
    const double Beyond = 60, Enough = 90;  // and is pushed beyond it by so much, in all; that makes up for any likely error
    const double Rests = 4;                 // degrees that the spring may still hold when it goes back
    const double SoftRests = 20;            // the same for a soft one, which would take a second longer to let go of the rest
    const double FirstPush = 225, PushSpeed = 750, Settles = 0.7; // degrees, enough from anywhere; degrees a second; seconds to come to rest
    const double Measuring = 1.2;           // seconds until the game's frame rate is certain, which only shows while the view moves
    const double Ease = 0.3;                // seconds to swing to where the phone points

    // The game's camera: where it is, how fast it moves, and where it will come to rest.
    double _at, _speed, _rest;
    double _down, _still; // degrees pushed towards the ground, and seconds since
    double _knownFor, _ease, _want, _pushed;
    double _from = -End; // the end that it touched last; only since then can its place be wrong
    double _soft = 1; // how many times as long the game's spring takes as Roblox's own
    int _end; // 1 while pushing against the upper end, -1 against the lower
    bool _swing;

    /// <summary>Whether it is certain where the camera looks.</summary>
    public bool Known { get; private set; }
    /// <summary>How far up the game's camera looks, as far as is known.</summary>
    public double Looks => _at;
    /// <summary>Whether the camera still swings to where it should look.</summary>
    public bool Swinging => !Known || Math.Abs(_ease) > 0.1;

    /// <summary>Whether the last step goes against an end, and must reach the game as it is, without any lead.</summary>
    public bool Pushing => !Known || _end != 0;

    /// <summary>Nobody knows any longer where the camera looks: find out anew.</summary>
    public void Forget() { Known = false; _down = _still = _at = _rest = _speed = 0; }

    /// <summary>The phone starts to count from somewhere else, or was away. The camera then swings to it, without a jump.</summary>
    public void Swing() { _swing = true; if (!Known) Forget(); }

    /// <summary>How many degrees to turn the camera by, so that it comes to look at <paramref name="want"/>.</summary>
    /// <param name="coming">Degrees that were asked for before and are still on their way to the mouse.</param>
    public double Step(double want, double coming, double dt)
    {
        want = Math.Clamp(want, -End, End);
        double over = Math.Abs(want) - Soft;
        if (over > 0) want = Math.Sign(want) * (Soft + over * Hurry);
        if (!Known)
        {
            double missing = FirstPush - _down + coming;
            if (missing > 0.5) { _still = 0; return -Math.Min(missing, PushSpeed * dt); }
            _still += dt;
            if (_still < Settles * _soft) return 0;
            // On the ground, with what the spring still holds: that depends on the mouse alone, not on where the camera began.
            (_at, _rest, _knownFor) = (-End, _rest - _at - End, 0);
            Known = _swing = true;
            _end = 0;
            _from = -End;
        }
        _knownFor += dt;
        double will = _rest + coming;
        if (_swing) (_swing, _ease, _end) = (false, Math.Clamp(will, -End, End) - want, 0);
        else if (Math.Abs(want - _want) > 25) _ease += _want - want; // never in one jump
        _want = want;
        _ease *= Math.Exp(-dt / Ease);
        if (_end == 0 && Math.Abs(want) > End) (_end, _pushed) = (Math.Sign(want), 0);
        if (_end == 0) return Math.Clamp(want + _ease, -End, End) - will;
        // Once begun, finish it, even if the phone is already on its way back: half of it would leave the camera askew.
        // A soft spring holds on to all of it for long, and the camera would stick to the ground. So push it less far.
        if (_pushed < Enough / _soft)
        {
            double by = _end * (End + Beyond / _soft) - will;
            _pushed += Math.Max(0, by * _end);
            return by;
        }
        // What the spring still holds must run out against the end; taking it back would be another guess.
        double left = (will - _end * End) * _end;
        if (want * _end >= End || left > (_soft > 1.2 ? SoftRests : Rests)) return left < 0 ? -left * _end : 0;
        _end = 0;
        _ease = Math.Clamp(will, -End, End) - want;
        return 0;
    }

    /// <summary>The mouse was moved by this many degrees; call it for every step, also when it did not move.</summary>
    /// <param name="lag">How long the game's camera trails behind the mouse, in seconds.</param>
    public void Moved(double by, double dt, double lag)
    {
        if (!Known) _down -= by;
        _rest += by;
        _soft = Math.Clamp(lag * Math.PI, 1, 3);
        if (lag < 0.02) { _at = _rest; _speed = 0; }
        else
        {
            double w = 2 / lag, off = _at - _rest, k = _speed + w * off, decay = Math.Exp(-w * dt);
            _at = _rest + (off + k * dt) * decay;
            _speed = (_speed - w * k * dt) * decay;
        }
        if (!Known) return;
        double over = _at - Math.Clamp(_at, -End, End); // the way that it could not go is lost
        _at -= over; _rest -= over;
        if (over != 0) _from = Math.Sign(over) * End;
    }

    /// <summary>
    /// The game was found to turn this many times as far for the same mouse. In the beginning that was so all along, because
    /// nobody can count a game's pictures before the view moves; so everything since then was further, too.
    /// </summary>
    public void Remeasured(double times)
    {
        if (!Known) (_down, _at, _rest, _speed) = (_down * times, _at * times, _rest * times, _speed * times);
        else if (_knownFor < Measuring) (_at, _rest, _speed) = ((_at + End) * times - End, (_rest + End) * times - End, _speed * times);
    }

    /// <summary>The same, but it was so ever since the camera touched an end: then it is not where it was believed to be.</summary>
    public void WasWrong(double times)
    {
        if (!Known) { Remeasured(times); return; }
        (_at, _rest, _speed) = (_from + (_at - _from) * times, _from + (_rest - _from) * times, _speed * times);
        if (_end == 0) _swing = true;
    }

    /// <summary>Somebody turned the camera with the PC's own mouse.</summary>
    public void ByHand(double degrees) => _rest += degrees;
}
