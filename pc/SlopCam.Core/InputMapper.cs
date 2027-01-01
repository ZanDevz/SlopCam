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
        set
        {
            if (value == _fps) return;
            double before = Effort;
            _fps = value;
            _pitch.Remeasured(before / Effort);
        }
    }
    double _fps = Tuning.UsualFps;
    /// <summary>
    /// How far the game really turns for what should turn it by one degree. A game that draws more pictures than the screen
    /// shows cannot be counted, and turns half as far or less. Where it can be counted, that is no longer so.
    /// </summary>
    public double Turns => Tuning.PerPicture ? Math.Pow(_turns, Math.Clamp((_fps - 70) / 20, 0, 1)) : 1;
    double _turns = 1;
    /// <summary>How much more the mouse and its wheel have to do than at the usual frame rate.</summary>
    double Effort => Tuning.EffortAt(_fps) / Turns;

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
        set { _roll.Release(); _traits = value; _walk.Stiff = value.FlyStiff; _flies = value.Flies; _pitch.Ends = !value.Newest && (value.Toggle != null || value.Tilts); } // nobody knows what one is like that was never scanned
    }
    GameTraits _traits = new();
    RollKeeper _roll = new(sink.Key);
    /// <summary>How far the game's own camera leans, clockwise, in degrees. 0 where only the picture can lean.</summary>
    public double Leans => _traits.Tilts ? _roll.Angle : 0;
    /// <summary>Doublings that the freecam shows more than it was asked for, because the picture is enlarged to have room for leaning.</summary>
    double Widen => _traits.Tilts ? 0 : Math.Log2(Tilt.Steady);
    readonly WalkKeeper _walk = new();
    (int Right, int Up, int Ahead) _keys; // that fly the camera just now
    bool _flying; // somebody pushes a joystick
    readonly SigmaDelta _mix = new();
    double _tap; // seconds after which a short press ends
    const float FarthestStep = 5; // metres in one packet; more is a slip of the phone's eye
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
        double perUnit = Tuning.FovPerNotch / 120 / WheelEffort, before = Tuning.ZoomOf(_zoomed);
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
            bool known = _hasBaseline;
            _now = next;
            _hasBaseline = true;
            // "Center" starts to count anew. That must end at the horizon even if the camera is not where it is believed to
            // be, so it goes by way of the ground, the one place that is certain.
            // Where there is no such place, it was seen lately, or a look around tells.
            if (known && _left is null && (_pitch.Ends || _clock - _sawPitchAt > Fresh)) LookAgain(); else _pitch.Swing();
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

        if (next.Flags.HasFlag(ControlFlags.Walk) && last.Flags.HasFlag(ControlFlags.Walk) && _pitch.Known)
        {
            float right = next.WalkRight - last.WalkRight, up = next.WalkUp - last.WalkUp, ahead = next.WalkAhead - last.WalkAhead;
            if (Math.Abs(right) + Math.Abs(up) + Math.Abs(ahead) < FarthestStep)
                _walk.Walk(right, up, ahead, _turn.Coming / CountsPerDegree + _yawWas.Sent - _yawWas.Now);
        }

        double perUnit = Tuning.FovPerNotch / 120 / WheelEffort;
        int wheel = (int)Math.Clamp(Math.Round((Tuning.Effort(Tuning.FovAt(Zoom(next))) - _zoomed) / perUnit), -MaxWheelPerPacket, MaxWheelPerPacket);
        if (wheel != 0) { _zoomed += wheel * perUnit; _travelled += Math.Abs(wheel * perUnit); }
        if (next.Zoom + _zoomShift < -0.99 && _travelled > 1 && Math.Abs(Tuning.Effort(120) - _zoomed) < 2 * perUnit + 0.5)
        {
            wheel -= (int)((3 + 0.25 * Math.Min(_travelled, 200)) / perUnit);
            _travelled = 0;
        }
        if (wheel != 0) sink.Wheel(wheel);
    }

    double WheelEffort => Tuning.PerPicture ? Effort : Tuning.EffortAt(_fps); // the wheel counts per picture or not at all
    double CountsPerDegree => Tuning.CountsPerDegree * Effort * Tuning.Slowdown(Fov);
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
        if (_follow is null) Trace.Write($"follow with {Tuning}, fps {Fps:0.0}, turns {Turns:0.00}, fov {Fov:0.0}, counts {CountsPerDegree:0.000}");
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
        Settle();
    }

    // How far the game really turns, seen from its pictures while the phone turns it.

    CameraPath _yawWas = new(0), _pitchWas = new(0);
    /// <summary>Seconds for which a camera still glides after the last key. Flying is mostly set as soft as turning, and turning is seen better.</summary>
    double Coasts => 0.9 / Math.Min(_traits.FlyStiff, _traits.TurnStiff);
    double _clock, _sawYaw, _sawPitch, _flewAt = double.NegativeInfinity;
    bool _gap = true;
    /// <summary>Whether it is worth looking.</summary>
    public bool WantsTurns => _follow is null;
    /// <summary>Whether how far the game turns is to be learned: only where its pictures cannot be counted.</summary>
    bool Learns => _follow is null && Tuning.PerPicture && _fps > 70;

    /// <summary>The game's picture shows that the camera turned by so much since the last call.</summary>
    /// <param name="age">How long ago the game drew the newer picture, in seconds.</param>
    /// <param name="turn">Null if the pictures did not tell.</param>
    /// <param name="joined">Whether the older picture is the newer one of the last call.</param>
    /// <param name="since">Seconds between the two pictures.</param>
    public void Turned((double Yaw, double Pitch, double Roll)? turn, double age, bool joined, double since = 0.03)
    {
        if (turn is { } t) SeePitch(t.Yaw, t.Pitch, t.Roll, _clock - age, since);
        if (Trace.On) Trace.Write($"turned {turn?.Yaw ?? 999:0.000} {turn?.Pitch ?? 999:0.000} {turn?.Roll ?? 999:0.000} at {_clock - age:0.000} now {_clock:0.000} joined {(joined ? 1 : 0)} path {_yawWas.At(_clock - age):0.000} {_pitchWas.At(_clock - age):0.000} phone {_now.Yaw:0.000} {_now.Pitch:0.000} looks {_pitch.Looks:0.00} known {(_pitch.Known ? 1 : 0)} fps {_fps:0.0} turns {Turns:0.00} fov {Fov:0.0} leans {Leans:0.0} flew {Math.Min(99, _clock - _flewAt):0.0}");
        bool first = !joined || _gap;
        _gap = true;
        // Flying moves the things in the picture, too, and following measures by itself.
        if (!_hasBaseline || !Learns || !_pitch.Known || _clock - _flewAt < Math.Max(0.8, Coasts) || turn is not var (yaw, pitch, _)) return;
        _gap = false;
        double at = _clock - age;
        double a = Leans * Math.PI / 180;
        _sawYaw += (yaw * Math.Cos(a) + pitch * Math.Sin(a)) / Math.Max(0.2, Math.Cos(_pitch.Looks * Math.PI / 180)); // near the poles a turn hardly shows
        _sawPitch += pitch * Math.Cos(a) - yaw * Math.Sin(a);
        int before = Late.Measured;
        // Something that stands still moves the other way in the picture.
        Late.See(at, -_sawYaw, -_sawPitch, first, _yawWas.At, _pitchWas.At);
        if (Late.Measured > before && ++_sure >= 2) Settle();
    }
    int _sure;

    // Where the camera looks, seen from the game's pictures. Turning to the side goes round the world's upright axis. A level camera
    // sees that as a turn to the side only, one that looks straight down as the picture going round, and every other one as some of both.

    const double Certain = 70, Agree = 0.9, Small = 3; // square degrees of turning seen; how well it must agree; what is not worth a correction
    const double Fresh = 12; // seconds for which what was seen stays good enough for "center"
    readonly Queue<(double At, double Looks, double Leans)> _looked = new();
    double _offX, _offY, _offSure, _sawPitchAt = double.NegativeInfinity;
    double _around, _aroundYaw; // seconds since it began to look around, and how far it is turned by that
    const double Around = 1.5, AroundBy = 42; // seconds for there and back; degrees
    const int Arounds = 3; // times, and then it must go on without

    void LookAgain() { _pitch.Forget(); _around = 0; ForgetSeen(); _looked.Clear(); }
    void ForgetSeen() => _offX = _offY = _offSure = 0;

    void SeePitch(double yaw, double pitch, double roll, double at, double since)
    {
        if (!_hasBaseline || _follow != null || (_pitch.Ends && !_pitch.Known) || _clock - _flewAt < Math.Max(0.5, Coasts)) return; // near things go by then, which looks like turning
        double late = at - Late.Seconds, asked = _yawWas.At(late) - _yawWas.At(late - since);
        if (Math.Abs(asked) < 0.35 || _looked.Count == 0 || _looked.Peek().At > late - since) return;
        var then = _looked.Last(l => l.At <= late); var before = _looked.Last(l => l.At <= late - since);
        double a = then.Leans * Math.PI / 180, way = Math.Sign(asked);
        double side = way * (yaw * Math.Cos(a) + pitch * Math.Sin(a)), round = -way * (roll - (then.Leans - before.Leans));
        double sure = side * side + round * round, off = Math.Atan2(round, side) - then.Looks * Math.PI / 180;
        // While it looks up or down quickly, being off by a moment is being off by degrees. It is soon slower again.
        if (sure < 0.2 || (_pitch.Known && Math.Abs(then.Looks - before.Looks) > 25 * since)) return;
        const double memory = 0.97; // a second or so of turning
        (_offX, _offY, _offSure) = (_offX * memory + sure * Math.Cos(off), _offY * memory + sure * Math.Sin(off), _offSure * memory + sure);
        bool known = _pitch.Known; // then it takes more to believe in something else
        if (_offSure < Certain || Math.Sqrt(_offX * _offX + _offY * _offY) < (known ? 0.94 : Agree) * _offSure) return;
        double by = Math.Atan2(_offY, _offX) * 180 / Math.PI;
        _sawPitchAt = _clock;
        if (_pitch.Known && Math.Abs(by) < Small) return;
        Trace.Write($"seen: the camera looks {by:0.0} further up than believed{(_pitch.Known ? "" : ", and that is the first look")}");
        if (_pitch.Known) _pitch.Off(by); else _pitch.Found(by);
        foreach (var _ in Enumerable.Range(0, _looked.Count)) { var l = _looked.Dequeue(); _looked.Enqueue(l with { Looks = l.Looks + by }); }
        ForgetSeen();
    }

    /// <summary>Turns to the side and back again, for <see cref="SeePitch"/> to see something.</summary>
    void LookAround(double dt)
    {
        double goal = 0;
        if (!_pitch.Known)
        {
            _around += dt;
            double s = Math.Sin(_around / Around * Math.PI);
            goal = AroundBy * s * s;
            if (_around > Around * Arounds + 0.3) { Trace.Write($"looked around and saw nothing"); _pitch.Found(-15); } // where a player usually looks
        }
        double by = goal - _aroundYaw;
        if (by == 0) return;
        if (_pitch.Known) by = Math.Sign(by) * Math.Min(Math.Abs(by), 90 * dt);
        _aroundYaw += by;
        TurnBy(by);
    }

    /// <summary>Makes up for what was found.</summary>
    void Settle()
    {
        _sure = 0;
        double more = Late.Turns;
        if (more == 1) return;
        double old = Turns;
        _turns = Math.Clamp(_turns * more, 0.25, 1.3); // pictures can be missed, but hardly ever be seen that are not there
        Late.Settle();
        _pitch.WasWrong(Turns / old);
        Trace.Write($"the game turns {more:0.00} times as far, so {Turns:0.00} in all at {_fps:0} fps");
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
        if (!_pitch.Ends) LookAround(dt);
        TipBy(_pitch.Step((_follow?.Pitch ?? _left ?? _now.Pitch) + UsualTilt, -_tilt.Coming / counts / PitchRatio, dt));
        _pace += (_turned / dt - _pace) * (1 - Math.Exp(-dt / 0.04));
        _turned = 0;
        int dx = _turn.Step(dt, Tuning.LagSeconds), dy = _tilt.Step(dt, Tuning.LagSeconds);
        if (dx != 0 || dy != 0) sink.MoveMouse(dx, dy);
        _pitch.Moved(-dy / counts / PitchRatio, dt, Tuning.LagSeconds);
        _follow?.Moved(dx / counts, -dy / counts / PitchRatio, dt);
        _clock += dt;
        double looked = _yawWas.Now;
        _yawWas.Turn(dx / counts, dt, Tuning.LagSeconds, _clock);
        _walk.Step(dt, _yawWas.Now - looked, _pitch.Looks, Leans, _keys, WalkKeeper.FullSpeed * _flies * (_down.Contains(Key.Shift) ? _traits.SlowBy : 1));
        _pitchWas.Turn(-dy / counts / PitchRatio, dt, Tuning.LagSeconds, _clock);
        if (_keys != default || _flying) _flewAt = _clock; // also between two short presses
        if (_tap > 0 && (_tap -= dt) <= dt / 2) { _tap = 0; Fly(0, 0, 0); } // only now: until here the keys were down, and that counts
        _looked.Enqueue((_clock, _pitch.Looks, Leans));
        while (_looked.Peek().At < _clock - 1) _looked.Dequeue();
        if (_traits.Tilts) _roll.Step(_now.Roll, _traits.TiltRate / Tuning.Slowdown(Fov), _traits.Level, Tuning.LagSeconds, Fps, dt);
        // Letting go any earlier would cut off the last bit of the movement.
        if (_rightDown && !WantsRight(_now) && !_pitch.Swinging && _turn.Settled && _tilt.Settled) SetRight(false);
    }

    public void Tick()
    {
        if (!_hasBaseline) return;
        double speed = _now.Speed > 0 ? Math.Clamp(_now.Speed, 0.03, 4) : 1, own = _traits.Flies, by = _traits.SlowBy;
        bool moving = Math.Abs(_now.MoveX) + Math.Abs(_now.MoveY) + Math.Abs(_now.MoveZ) > 0.06, walks = _now.Flags.HasFlag(ControlFlags.Walk) && _follow is null;
        _flying = moving;
        bool mayShift = by < 0.9 && !(_traits.Tilts && _traits.Toggle is Key.Z or Key.C or Key.X);
        // Slow is the freecam's own slow key, and the arrow keys for what is missing to the speed that was asked for. Where that key
        // leaves much more or much less than that, the arrow keys do it alone, whichever is nearer.
        bool slow = mayShift && speed < 0.95 && (_traits.Faster ? Math.Abs(speed / by - 1) <= Math.Abs(speed - 1) + 0.01 : speed < (1 + by) / 2);
        if (_traits.Faster)
        {
            double wanted = walks && !moving ? WalkKeeper.Level : Math.Clamp(own * (slow ? speed / by : speed), 0.02, 4), left = wanted - _flies, step = ArrowGain * TickInterval.TotalSeconds;
            int way = Math.Abs(left) < step * 0.6 ? 0 : Math.Sign(left);
            _flies = Math.Clamp(_flies + way * step, 0.01, 4);
            Axis(way, Key.Up, Key.Down);
        }
        if (walks && !moving)
        {
            // Until it is known where the camera looks, nobody can say which key goes which way, and flying would spoil the look around.
            if (!_pitch.Known) { _walk.Forget(); Set(Key.Shift, false); Fly(0, 0, 0); return; }
            double press = WalkKeeper.FullSpeed * _flies * TickInterval.TotalSeconds;
            double slower = mayShift ? _traits.SlowBy : 1;
            // As long as one picture of the game is the shortest press that it is sure to see. Little is missing when somebody
            // stands on tiptoe, and a whole moment would be too much for that.
            double tap = Math.Clamp(1.05 / Math.Max(_fps, 1), 0.016, TickInterval.TotalSeconds), part = tap / TickInterval.TotalSeconds;
            _tap = 0;
            var (right, up, ahead, gently) = _walk.Keys(press, press * slower, 1);
            if ((right, up, ahead) == default) { (right, up, ahead, gently) = _walk.Keys(press * part, press * part * slower); _tap = tap; }
            Set(Key.Shift, gently);
            if (Trace.On && (right, up, ahead) != default) Trace.Write($"walk {_now.WalkRight:0.00} {_now.WalkUp:0.00} {_now.WalkAhead:0.00} keys {right} {up} {ahead} {(gently ? "slow" : "")} at {_flies:0.00}");
            Fly(right, up, ahead);
            return;
        }
        _tap = 0;
        bool shift = slow && moving;
        // Without arrow keys, a speed between that of the slow key and the full one comes from letting go of it now and then.
        if (shift && !_traits.Faster && speed > by * 1.1 && _mix.Step(1, (speed - by) / (1 - by)) != 0) shift = false;
        double share = slow && !_traits.Faster && speed > by ? 1 : Math.Min(1, speed * own / (_flies * (slow ? by : 1)));
        var push = (Right: (double)_now.MoveX, Up: (double)_now.MoveZ, Ahead: (double)_now.MoveY);
        // Ahead means along the ground. The keys go where the camera looks, and it would sink with every step.
        if (!moving) push = default;
        // A short press at full speed is a leap of some studs. To make up for sinking with a leap now and then would be worse than sinking.
        else if (_pitch.Known && share > 0.6) push = WalkKeeper.AlongGround(push.Right, push.Up, push.Ahead, _pitch.Looks, Leans);
        var ride = _walk.Ride();
        double along = walks ? 1 / (WalkKeeper.FullSpeed * speed) : 0;
        // Not if that key would turn the tilting keys into the one that ends the freecam.
        Set(Key.Shift, shift);
        Fly(_x.Step((float)(push.Right + ride.Right * along), share), _z.Step((float)(push.Up + ride.Up * along), share), _y.Step((float)(push.Ahead + ride.Ahead * along), share));
    }

    void Fly(int right, int up, int ahead)
    {
        _keys = (right, up, ahead);
        Axis(right, Key.D, Key.A);
        Axis(ahead, Key.W, Key.S);
        Axis(up, Key.E, Key.Q);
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
        _keys = default;
        _walk.Forget();
        (_turn, _tilt) = (new(), new());
        _hasBaseline = false;
        _pace = _turned = 0;
        _aroundYaw = _around = 0;
        ForgetSeen();
    }

    /// <summary>The freecam was just switched on, at the normal field of view.</summary>
    public void FreshFreecam() { ReleaseAll(); (_roll, _zoomed, _zoomShift, _travelled, _flies) = (new(sink.Key), 0, 0, 10, _traits.Flies); ForgetPitch(); (_turns, _sure) = (1, 0); }
    /// <summary>Look at the ground once more before the phone goes on, because nobody knows any longer where the camera looks.</summary>
    public void ForgetPitch() => LookAgain();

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
            if (Math.Abs(v) < 0.02) { _error = 0; return 0; }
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
