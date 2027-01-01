namespace SlopCam.Core;

/// <summary>
/// Leans the game's own camera with the keys that its freecam has for that. They only know on and off, so this keeps count of
/// how far they have turned it. Two presses of one key close together would level the camera, which it uses for just that:
/// now and then, while the phone is upright, to wipe out what the counting got wrong.
/// </summary>
sealed class RollKeeper(Action<Key, bool> press)
{
    const double Apart = 0.32, Level = 2.5;
    double _goal, _speed, _clock, _pressedAt = -1, _levelSince;
    int _dir, _presses, _tap; // _tap: where in the levelling it is, 0 if not
    Key _tapped;

    /// <summary>How far the game's camera leans by now, clockwise, in degrees.</summary>
    public double Angle { get; private set; }

    /// <param name="target">How far the phone leans. Whole turns do not matter.</param>
    /// <param name="rate">Degrees per second while C is held.</param>
    public void Step(double target, double rate, LevelBy level, double lag, double fps, double dt)
    {
        _clock += dt;
        Spring(dt, lag);
        if (_tap > 0) { Tap(level); return; }
        bool upright = Math.Abs(Math.IEEERemainder(target, 360)) < Level;
        if (upright) target = 0;
        double want = Math.IEEERemainder(target - _goal, 360), least = 1.25 / Math.Clamp(fps, 25, 240); // shorter than a picture, and the game might miss it
        if (_dir != 0)
        {
            _goal += _dir * rate * dt;
            want -= _dir * rate * dt;
            if (_clock - _pressedAt >= least && want * _dir * Math.Sign(rate) < Math.Abs(rate) * 0.004) Let();
        }
        else if (Math.Abs(want) > Math.Abs(rate) * least * 0.9 && _clock - _pressedAt > Apart)
        {
            _dir = Math.Sign(want * rate);
            (_pressedAt, _levelSince) = (_clock, _clock);
            _presses++;
            press(_dir > 0 ? Key.C : Key.Z, true);
        }
        else if (!upright) _levelSince = _clock;
        else if (_presses >= 5 && level != LevelBy.Turning && _clock - _levelSince > 1) { _tap = 1; Tap(level); }
    }

    void Spring(double dt, double lag)
    {
        double w = 2 / Math.Max(lag, 0.02);
        for (double left = dt; left > 0; left -= 0.004)
        {
            double h = Math.Min(left, 0.004);
            _speed += (w * w * (_goal - Angle) - 2 * w * _speed) * h;
            Angle += _speed * h;
        }
    }

    void Tap(LevelBy level)
    {
        // Down, up, down, up; or for X only the first two. Each long enough to be seen.
        if (_tap > 1 && _clock - _pressedAt < 0.05) return;
        _tapped = level == LevelBy.KeyX ? Key.X : Key.Z;
        press(_tapped, _tap % 2 == 1);
        _pressedAt = _clock;
        if (_tap++ < (level == LevelBy.KeyX ? 2 : 4)) return;
        (_tap, _presses, _goal, _speed, Angle) = (0, 0, 0, 0, 0);
    }

    void Let() { press(_dir > 0 ? Key.C : Key.Z, false); _dir = 0; }
    /// <summary>Lets go of the keys. The camera stays as it leans.</summary>
    public void Release() { if (_dir != 0) Let(); if (_tap > 0) { if (_tap % 2 == 0) press(_tapped, false); _tap = 0; } }
}
