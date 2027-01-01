namespace SlopCam.Core;

public enum Key : ushort
{
    Shift = 0x2A, W = 0x11, A = 0x1E, S = 0x1F, D = 0x20, E = 0x12, Q = 0x10, P = 0x19, Z = 0x2C, X = 0x2D, C = 0x2E, V = 0x2F, B = 0x30,
    N = 0x31, M = 0x32, Y = 0x15, T = 0x14, K = 0x25, J = 0x24, H = 0x23, G = 0x22, F = 0x21, U = 0x16, O = 0x18, L = 0x26,
    Up = 0xE048, Down = 0xE050,
}

public interface IInputSink
{
    void MoveMouse(int dx, int dy);
    /// <summary>120 units are one notch. Roblox accepts less, which makes zooming smooth.</summary>
    void Wheel(int units);
    void RightButton(bool down);
    void Key(Key key, bool down);
}

/// <summary>
/// Turns phone state into the mouse and keyboard input Roblox's freecam understands.
/// Not thread safe: the owner serialises <see cref="Apply"/>, <see cref="Glide"/>, <see cref="Tick"/> and <see cref="ReleaseAll"/>.
/// </summary>
public sealed class InputMapper(IInputSink sink)
{
    /// <summary>How often <see cref="Glide"/> should run.</summary>
    public static readonly TimeSpan GlideInterval = TimeSpan.FromMilliseconds(8);
    /// <summary>How often <see cref="Tick"/> must run. Longer than a 60 fps frame, so the game sees every key change.</summary>
    public static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(33);
    /// <summary>A single packet never turns the camera further than this; anything bigger is a glitch.</summary>
    const float MaxStepDegrees = 720;
    const int MaxWheelPerPacket = 1200;

    // Roblox's freecam pitches at 3/4 the rate it yaws, so pitch needs more counts for the same angle.
    public const double PitchRatio = 4.0 / 3.0;
    public Tuning Tuning { get; set; } = new();
    /// <summary>How many pictures a second the game draws. The freecam turns and zooms less for the same input when there are more.</summary>
    public double Fps
    {
        get => _fps;
        set { if (value != _fps) _pitch.Remeasured(Tuning.EffortAt(_fps) / Tuning.EffortAt(value)); _fps = value; }
    }
    double _fps = Tuning.UsualFps;

    readonly HashSet<Key> _down = [];
    readonly SigmaDelta _x = new(), _y = new(), _z = new();
    ControlState _now;
    bool _hasBaseline, _rightDown;
    LeadFilter _turn = new(), _tilt = new();
    double _turned, _pace; // degrees since the last Glide, and smoothed degrees per second
    FollowControl? _follow;
    /// <summary>How late this game's pictures are; learned while following.</summary>
    public Lateness Late { get; } = new();
    double? _left; // how far up it looked when it stopped following, until the phone goes on from there
    readonly PitchKeeper _pitch = new();
    const double UsualTilt = -10; // the phone counts from how a freecam usually looks at first; see MotionEngine
    /// <summary>Whether it is known where the game's camera looks. Until then it is on its way to the ground and back.</summary>
    public bool KnowsPitch => _pitch.Known;
    /// <summary>What this game's freecam can do besides turning and flying.</summary>
    public GameTraits Traits
    {
        get => _traits;
        set { _roll.Release(); _traits = value; }
    }
    GameTraits _traits = new();
    RollKeeper _roll = new(sink.Key);
    /// <summary>How far the game's own camera leans, clockwise, in degrees. 0 where only the picture can lean.</summary>
    public double Leans => _traits.Tilts ? _roll.Angle : 0;
    /// <summary>Doublings that the freecam shows more than it was asked for, because the picture is enlarged to have room for leaning.</summary>
    double Widen => _traits.Tilts ? 0 : Math.Log2(Tilt.Steady);
    double _flies = 1; // what the arrow keys have made of the freecam's speed

    double _zoomShift; // doublings that somebody added with the PC's own mouse wheel
    double _zoomed; // how far the wheel has taken the freecam, as Tuning.Effort

    /// <summary>Whether the view moves fast enough for every picture of the game to look different.</summary>
    public bool Moving => _hasBaseline && (_pace > 12 || Math.Abs(_now.MoveX) + Math.Abs(_now.MoveY) + Math.Abs(_now.MoveZ) > 0.5);

    /// <summary>How much closer the camera is than the phone asked for, in doublings. The phone shows it.</summary>
    public double ZoomShift => _zoomShift;
    static readonly double Widest = Tuning.ZoomOf(Tuning.Effort(120));

    /// <summary>
    /// What the freecam is set to. .5x is the widest it can go, always: running into that stop wipes out whatever the count of
    /// wheel steps got wrong on the way, which no game tells.
    /// </summary>
    double Zoom(in ControlState s)
    {
        double z = s.Zoom + _zoomShift;
        return z >= 0 ? z - Widen : -Widen - Math.Max(z, -1) * (Widest + Widen);
    }
    double _travelled; // wheel effort since it last ran into that stop

    /// <summary>Somebody turned the wheel of the PC's own mouse. The game zoomed by itself, so only take note of it.</summary>
    public void WheelTurned(int units)
    {
        double perUnit = Tuning.FovPerNotch / 120 / Tuning.EffortAt(Fps), before = Tuning.ZoomOf(_zoomed);
        _zoomed = Math.Clamp(_zoomed + units * perUnit, Tuning.Effort(120), Tuning.Effort(1));
        _zoomShift += Tuning.ZoomOf(_zoomed) - before;
    }

    /// <summary>
    /// Somebody moved the PC's own mouse. The game turns along while SlopCam holds the right button. North means nothing, but
    /// an upright phone must look level again.
    /// </summary>
    public void MouseMoved(int dy) { if (_rightDown && _pitch.Known) _pitch.ByHand(-dy / CountsPerDegree / PitchRatio); }

    public void Apply(in ControlState next)
    {
        if (!_hasBaseline || next.Epoch != _now.Epoch)
        {
            _now = next;
            _hasBaseline = true;
            _pitch.Swing();
            _left = null;
            // The next packet scrolls to where the phone is, also when it zoomed while the connection was gone.
            if (WantsRight(next)) SetRight(true);
            return;
        }

        var last = _now;
        _now = next;
        if (WantsRight(next)) SetRight(true); // before the motion, or the game ignores it

        // Positive yaw looks right. Only the change counts: which way is north means nothing. How far up the phone looks does
        // mean something, so Glide sees to that.
        float yaw = next.Yaw - last.Yaw;
        if (_follow is null && Math.Abs(yaw) <= MaxStepDegrees) TurnBy(yaw);

        double perUnit = Tuning.FovPerNotch / 120 / Tuning.EffortAt(Fps);
        int wheel = (int)Math.Clamp(Math.Round((Tuning.Effort(Tuning.FovAt(Zoom(next))) - _zoomed) / perUnit), -MaxWheelPerPacket, MaxWheelPerPacket);
        if (wheel != 0) { _zoomed += wheel * perUnit; _travelled += Math.Abs(wheel * perUnit); }
        if (next.Zoom + _zoomShift < -0.99 && _travelled > 1 && Math.Abs(Tuning.Effort(120) - _zoomed) < 2 * perUnit + 0.5)
        {
            wheel -= (int)((3 + 0.25 * Math.Min(_travelled, 200)) / perUnit);
            _travelled = 0;
        }
        if (wheel != 0) sink.Wheel(wheel);
    }

    double CountsPerDegree => Tuning.CountsPerDegree * Tuning.EffortAt(Fps) * Tuning.Slowdown(Fov);
    /// <summary>The field of view the game should have now, in degrees from top to bottom.</summary>
    public double Fov => Tuning.FovAt(Zoom(_now));

    // The freecam turns less when zoomed in; the phone's angle stays the camera's angle.
    void TurnBy(double degrees) { _turned += Math.Abs(degrees); _turn.Add(degrees * CountsPerDegree); }
    void TipBy(double degrees)
    {
        _turned += Math.Abs(degrees);
        double counts = -degrees * CountsPerDegree * PitchRatio; // screen y grows downwards
        if (_pitch.Pushing) _tilt.AddDirectly(counts); else _tilt.Add(counts);
    }

    // Following something in the picture. Meanwhile the phone moves and zooms the camera, but does not turn it.

    public bool Following => _follow != null;
    /// <summary>Where the camera looks, counted like the phone's yaw and pitch. The phone goes on from here afterwards.</summary>
    public (double Yaw, double Pitch) Looks { get; private set; }

    /// <returns>False if nobody is steering at the moment.</returns>
    public bool Follow()
    {
        if (!_hasBaseline || !_pitch.Known) return false;
        _follow ??= new(_now.Yaw, _now.Pitch, Tuning.LagSeconds, Late);
        Looks = (_follow.Yaw, _follow.Pitch);
        return true;
    }

    /// <summary>What is followed was seen in this direction; see <see cref="FollowControl.Seen"/>.</summary>
    public void Seen(double x, double y, double age)
    {
        // The camera leans, so its right is not the world's right.
        double a = Leans * Math.PI / 180;
        _follow?.Seen(x * Math.Cos(a) - y * Math.Sin(a), x * Math.Sin(a) + y * Math.Cos(a), age, _follow.Pitch + UsualTilt);
    }

    public void Unfollow()
    {
        if (_follow is { } f) (Looks, _left) = ((f.Yaw, f.Pitch), f.Pitch);
        _follow = null;
    }

    /// <summary>Moves the mouse towards where the phone points.</summary>
    /// <param name="dt">Seconds since the last call.</param>
    public void Glide(double dt)
    {
        if (!_hasBaseline || dt <= 0) return;
        if (_follow is { } f)
        {
            var (yaw, _) = f.Step(dt, -78 - UsualTilt, 78 - UsualTilt);
            if (yaw != 0) TurnBy(yaw);
        }
        // A game that needs the right button for turning gets it first, or the way down to the ground would be lost.
        if (!_pitch.Known && _now.Flags.HasFlag(ControlFlags.HoldRight)) SetRight(true);
        double counts = CountsPerDegree;
        TipBy(_pitch.Step((_follow?.Pitch ?? _left ?? _now.Pitch) + UsualTilt, -_tilt.Coming / counts / PitchRatio, dt));
        _pace += (_turned / dt - _pace) * (1 - Math.Exp(-dt / 0.04));
        _turned = 0;
        int dx = _turn.Step(dt, Tuning.LagSeconds), dy = _tilt.Step(dt, Tuning.LagSeconds);
        if (dx != 0 || dy != 0) sink.MoveMouse(dx, dy);
        _pitch.Moved(-dy / counts / PitchRatio, dt, Tuning.LagSeconds);
        _follow?.Moved(dx / counts, -dy / counts / PitchRatio, dt);
        if (_traits.Tilts) _roll.Step(_now.Roll, _traits.TiltRate / Tuning.Slowdown(Fov), _traits.Level, Tuning.LagSeconds, Fps, dt);
        // Letting go any earlier would cut off the last bit of the movement.
        if (_rightDown && !WantsRight(_now) && !_pitch.Swinging && _turn.Settled && _tilt.Settled) SetRight(false);
    }

    public void Tick()
    {
        if (!_hasBaseline) return;
        double speed = _now.Speed > 0 ? Math.Clamp(_now.Speed, 0.03, 4) : 1, share = speed;
        bool moving = Math.Abs(_now.MoveX) + Math.Abs(_now.MoveY) + Math.Abs(_now.MoveZ) > 0.06;
        if (_traits.Faster)
        {
            double wanted = Math.Max(1, speed), left = wanted - _flies, step = ArrowGain * TickInterval.TotalSeconds;
            int way = Math.Abs(left) < step * 0.6 ? 0 : Math.Sign(left);
            _flies = Math.Clamp(_flies + way * step, 0.01, 4);
            Axis(way, Key.Up, Key.Down);
            share = speed / _flies;
        }
        // Where the freecam's own slow key does it, flying stays smooth. Not if that key would turn the tilting keys into the one that ends the freecam.
        bool slow = moving && _traits.SlowBy < 0.9 && share <= _traits.SlowBy * 1.1 && !(_traits.Tilts && _traits.Toggle is Key.Z or Key.C or Key.X);
        Set(Key.Shift, slow);
        if (slow) share /= _traits.SlowBy;
        Axis(_x.Step(_now.MoveX, share), Key.D, Key.A);
        Axis(_y.Step(_now.MoveY, share), Key.W, Key.S);
        Axis(_z.Step(_now.MoveZ, share), Key.E, Key.Q);
    }

    /// <summary>How much faster the freecam gets for each second that an arrow key is held.</summary>
    const double ArrowGain = 0.75;

    /// <summary>Lets go of everything and forgets the reference pose, so resuming never makes the camera jump.</summary>
    public void ReleaseAll()
    {
        Unfollow();
        _roll.Release();
        foreach (var k in _down.ToArray()) Set(k, false);
        SetRight(false);
        (_turn, _tilt) = (new(), new());
        _hasBaseline = false;
        _pace = _turned = 0;
    }

    /// <summary>The freecam was just switched on, at the normal field of view.</summary>
    public void FreshFreecam() { ReleaseAll(); (_roll, _zoomed, _zoomShift, _travelled, _flies) = (new(sink.Key), 0, 0, 10, 1); ForgetPitch(); }
    /// <summary>Look at the ground once more before the phone goes on, because nobody knows any longer where the camera looks.</summary>
    public void ForgetPitch() => _pitch.Forget();

    bool WantsRight(in ControlState s) =>
        (_follow != null || s.Flags.HasFlag(ControlFlags.Aim)) && s.Flags.HasFlag(ControlFlags.HoldRight);

    void Axis(int dir, Key positive, Key negative)
    {
        Set(positive, dir > 0);
        Set(negative, dir < 0);
    }

    void Set(Key key, bool down)
    {
        if (down ? _down.Add(key) : _down.Remove(key)) sink.Key(key, down);
    }

    void SetRight(bool down)
    {
        if (_rightDown == down) return;
        _rightDown = down;
        sink.RightButton(down);
    }

    /// <summary>
    /// Makes an on/off key behave like an analog stick: half deflection holds the key half of the time.
    /// The freecam smooths its velocity, which blends the pulses into one steady speed.
    /// </summary>
    sealed class SigmaDelta
    {
        double _error;

        /// <param name="share">How much of the full speed a full push gives.</param>
        public int Step(float value, double share)
        {
            double v = Math.Clamp(value, -1f, 1f);
            if (Math.Abs(v) < 0.06) { _error = 0; return 0; }
            v = Math.Clamp(v * share, -1, 1);
            if (Math.Abs(v) > 0.94) { _error = 0; return Math.Sign(v); }
            _error += v;
            if (Math.Abs(_error) < 0.5) return 0;
            int dir = Math.Sign(_error);
            _error -= dir;
            return dir;
        }
    }
}
