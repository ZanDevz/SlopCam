namespace SlopCam.Core;

/// <summary>Where the game's camera looked at every moment of the last seconds, as far as the mouse tells: it trails behind on a spring.</summary>
sealed class CameraPath(double start)
{
    const double Memory = Lateness.Window + Lateness.Most + 0.4;
    readonly List<(double At, double Angle)> _was = [];
    double _camera = start, _speed;

    /// <summary>What the mouse asked for in all.</summary>
    public double Sent { get; private set; } = start;

    /// <summary>Where it looks now.</summary>
    public double Now => _camera;

    public void Turn(double by, double dt, double lag, double now)
    {
        Sent += by;
        if (lag < 0.02) _camera = Sent;
        else
        {
            double w = 2 / lag, off = _camera - Sent, k = _speed + w * off, decay = Math.Exp(-w * dt);
            _camera = Sent + (off + k * dt) * decay;
            _speed = (_speed - w * k * dt) * decay;
        }
        _was.Add((now, _camera));
        if (_was[0].At < now - 2 * Memory) _was.RemoveRange(0, _was.FindIndex(w => w.At >= now - Memory));
    }

    public double At(double t)
    {
        int low = 0, high = _was.Count; // the first one that is not before
        while (low < high) { int mid = (low + high) / 2; if (_was[mid].At < t) low = mid + 1; else high = mid; }
        if (low == _was.Count) return _camera;
        if (low == 0) return _was[0].Angle;
        var (before, after) = (_was[low - 1], _was[low]);
        return before.Angle + (after.Angle - before.Angle) * (t - before.At) / Math.Max(1e-6, after.At - before.At);
    }
}
