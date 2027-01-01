namespace SlopCam.Core;

/// <summary>
/// Roblox's freecam runs every turn through a slow spring, so the camera trails a third of a second behind the phone.
/// This sends the mouse ahead by just as much as the spring will hold it back: what comes out on screen follows the
/// phone through a much quicker spring instead. The total number of counts stays exactly what the phone asked for.
/// </summary>
public sealed class LeadFilter
{
    // The full correction would send ten times the movement, forth and back, and count on the game to cancel it out. With an
    // uneven frame rate it does not, and the camera jerks and wanders. This much stays smooth and still halves the delay.
    const double Quickness = 2 * Math.PI * 2.5, Push = 0.5;
    const double Blend = 0.012; // the phone talks in steps; spread over this many seconds they become a line
    double _goal, _target, _at, _speed;
    long _sent;

    public void Add(double counts) => _goal += counts;

    /// <summary>Goes out as it is with the next step, without running ahead and coming back.</summary>
    public void AddDirectly(double counts) { _goal += counts; _target += counts; _at += counts; }

    /// <summary>What was asked for and not sent yet. Less than nothing while the mouse is ahead and will come back.</summary>
    public double Coming => _goal - _sent;

    /// <summary>True once every count has been delivered and nothing is on its way back.</summary>
    public bool Settled => Math.Abs(_goal - _at) < 0.3 && Math.Abs(_speed) < 1 && _sent == (long)Math.Round(_goal);

    /// <param name="lag">Seconds the game's own smoothing trails behind; 0 if it has none.</param>
    /// <returns>Mouse counts to send now.</returns>
    public int Step(double dt, double lag)
    {
        if (dt <= 0) return 0;
        _target += (_goal - _target) * (1 - Math.Exp(-dt / Blend));

        // Critically damped spring, solved exactly, so any time step is stable.
        double at = _at, speed = _speed;
        double off = at - _target, k = speed + Quickness * off, decay = Math.Exp(-Quickness * dt);
        _at = _target + (off + k * dt) * decay;
        _speed = (speed - Quickness * k * dt) * decay;

        // The game's spring run backwards. Averages over the step, not values at its end: those would miss the peaks.
        long want = (long)Math.Round((at + _at) / 2 + lag * (_at - at) / dt + Push * lag * lag / 4 * (_speed - speed) / dt);
        int step = (int)(want - _sent);
        _sent = want;
        return step;
    }
}
