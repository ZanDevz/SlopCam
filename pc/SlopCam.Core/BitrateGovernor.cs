namespace SlopCam.Core;

/// <summary>
/// Finds the bitrate the Wi-Fi can really carry. A queue that does not clear by itself, or many lost packets, lower it at
/// once; a clean stretch raises it again, more carefully each time a raise turned out to be too much.
/// </summary>
public sealed class BitrateGovernor(int limit, int start = 8)
{
    public const int Lowest = 2;
    const double QueueLimitMs = 40, LossLimit = 0.06, FirstPatience = 3;
    int _limit = limit;
    double _badSince = double.NaN, _cleanSince = double.NaN, _holdUntil, _raisedAt = double.NegativeInfinity, _loweredAt = double.NegativeInfinity, _patience = FirstPatience, _loss;

    public int Mbps { get; private set; } = Math.Min(limit, start);

    /// <summary>The most the user allows.</summary>
    public void SetLimit(int mbps)
    {
        if (mbps == _limit) return;
        _limit = mbps;
        Mbps = Math.Min(Mbps, mbps);
        _patience = FirstPatience;
    }

    /// <summary>Starts over, for example because another phone connected.</summary>
    public void Reset(int start = 8)
    {
        Mbps = Math.Min(_limit, start);
        (_badSince, _cleanSince, _holdUntil, _raisedAt, _patience, _loss) = (double.NaN, double.NaN, 0, double.NegativeInfinity, FirstPatience, 0);
    }

    /// <param name="now">Seconds, on any clock.</param>
    /// <param name="queueMs">How long packets wait on the way.</param>
    /// <param name="loss">Share of the packets that got lost, 0 to 1.</param>
    /// <param name="broken">A picture could not be shown at all.</param>
    public void Sample(double now, double queueMs, double loss, bool broken)
    {
        if (double.IsNaN(_cleanSince)) _cleanSince = now;
        _loss += (loss - _loss) * 0.15;
        bool bad = queueMs > QueueLimitMs || _loss > LossLimit;
        if (!bad) _badSince = double.NaN;
        else if (double.IsNaN(_badSince)) _badSince = now;
        if (broken || now - _badSince > 0.25) _cleanSince = now; // a short stall is ordinary Wi-Fi and no reason to stay slow

        // A single hiccup clears within a moment and says nothing about the speed.
        if (now - _badSince > 0.3 || (broken && bad))
        {
            if (now < _holdUntil) return;
            if (now - _raisedAt < 6) _patience = Math.Min(_patience * 2, 40);
            _loweredAt = now;
            Mbps = Math.Max(Lowest, (int)(Mbps * 0.7));
            _holdUntil = now + 1.2; // the new bitrate needs a moment to take effect
            _badSince = double.NaN;
            _loss = 0;
        }
        else if (Mbps < _limit && now - _cleanSince > _patience)
        {
            if (now - _raisedAt > 6 && _raisedAt > _loweredAt) _patience = Math.Max(FirstPatience, _patience / 2); // the last raise held
            Mbps = Math.Min(_limit, (int)Math.Ceiling(Mbps * 1.25));
            _cleanSince = _raisedAt = now;
        }
    }
}
