using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace TestBench;

/// <summary>
/// A stand-in for Roblox: a small 3D scene with a freecam that takes the same input
/// (right mouse + move, WASD/QE, wheel, Shift, Shift+P) and keeps count of what it received. Like the real one, it
/// multiplies mouse and wheel by the time each picture took, so the same input does less at a higher frame rate.
/// </summary>
public sealed class GameForm : Form
{
    static readonly HashSet<Keys> Watched = [Keys.W, Keys.A, Keys.S, Keys.D, Keys.Q, Keys.E, Keys.ShiftKey, Keys.Z, Keys.C, Keys.Up, Keys.Down, .. Enumerable.Range('A', 26).Select(c => (Keys)c)];
    double _every = 16;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _last, _yaw, _pitch = -8, _x, _y = 6, _z = -30, _fov = 70;
    double _vx, _vy, _vz, _turnX, _turnY, _wheel;
    double _usualStep = 1 / 60.0;
    public double RealFps => 1 / _usualStep;
    public double Yaw => _yaw;
    public double Pitch => _pitch;
    public double Fov => _fov;

    public long CountsX { get; private set; }
    public long CountsY { get; private set; }
    public int WheelUnits { get; private set; }
    public int WheelNotches => WheelUnits / 120;
    public bool RightHeld { get; private set; }
    public bool CountRealMouse;
    /// <summary>How often the mouse was moved by a program, and by a hand.</summary>
    public int MovedByProgram { get; private set; }
    public int MovedByHand { get; private set; }
    /// <summary>Like Roblox: the pointer is part of the picture, and gone while the freecam is on.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool FreecamOn { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool FreecamAllowed { get; set; } = true;
    /// <summary>A slow PC: this long between two pictures, and the pointer is one picture late, as in real games.</summary>
    public void DrawEvery(int ms) => Volatile.Write(ref _every, ms);
    /// <summary>Turns through the same slow spring as the real freecam. Off, the view turns at once, which is easier to measure.</summary>
    public bool Springy;
    // Games differ in what their freecam is switched on with and what it can do.
    public Keys Toggle = Keys.P;
    public bool HidesPointer = true, Tilts = true, DoubleTapLevels = true, ShiftSlows = true, ShiftStops, ArrowsSpeedUp = true;
    /// <summary>What Shift leaves of the speed.</summary>
    public double Shifted = 0.25;
    /// <summary>The up arrow opens a menu over the view and closes it again.</summary>
    public bool ArrowsMenu;
    /// <summary>How stiff turning is, in swings a second; the newest freecam lets everybody set it.</summary>
    public double Stiff = 1;
    /// <summary>The same for flying; 0 is without that spring, quick at once.</summary>
    public double FlyStiff;
    readonly double[] _gain = new double[3];
    /// <summary>A letter that opens a menu, which covers everything and takes the mouse.</summary>
    public Keys MenuKey = Keys.None;
    bool _menu, _panel;
    public bool PanelOpen => _panel;
    double _flies = 1; // how much faster the arrow keys made it
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public double Flies { get => _flies; set => _flies = value; }
    /// <summary>An ordinary player in the middle of the picture, who the camera turns around. Off: first person.</summary>
    public bool ThirdPerson;
    /// <summary>For the check: somebody has just turned the camera.</summary>
    public bool Turning;
    double _px, _pz; // where that player stands
    bool _was;
    /// <summary>A key, without a window.</summary>
    public void Press(Keys k, bool down) { if (down) OnKeyDown(new KeyEventArgs(k)); else OnKeyUp(new KeyEventArgs(k)); }
    double? _virtual;
    double Clock => _virtual ?? _clock.Elapsed.TotalMilliseconds;
    /// <summary>How far up the player looks when the freecam comes on.</summary>
    public double StartsAt = -8;
    double _yawGoal, _pitchGoal = -8, _yawSpeed, _pitchSpeed;
    /// <summary>A car that drives around between the blocks, for something to follow. Null: no car.</summary>
    public Func<double, (double X, double Z)>? Drive;
    (double X, double Z, double Heading)? _car;
    public Color CarColour = Color.FromArgb(40, 150, 96);
    /// <summary>Trees along the streets and other cars, parked: what a lock may not jump to.</summary>
    public bool Trees;
    readonly (double X, double Z, double H, int Kind, Color C, double Heading)[] _others = MakeOthers();
    static (double, double, double, int, Color, double)[] MakeOthers()
    {
        var random = new Random(11);
        Color[] paint = [Color.FromArgb(190, 40, 40), Color.FromArgb(230, 230, 232), Color.FromArgb(40, 70, 160), Color.FromArgb(30, 30, 34), Color.FromArgb(40, 150, 96)];
        return [.. Enumerable.Range(0, 90).Select(i => (random.Next(-9, 10) * 6.0 + random.NextDouble() * 2 - 1, random.Next(-9, 10) * 6.0 + random.NextDouble() * 2 - 1, 3.5 + random.NextDouble() * 3,
            i % 4 == 3 ? 1 : 0, i % 4 == 3 ? paint[i / 4 % 5] : Color.FromArgb(50 + random.Next(40), 100 + random.Next(50), 40 + random.Next(20)), random.Next(4) * Math.PI / 2))];
    }
    /// <summary>Each picture: when, and how many degrees the car was to the right of and above the middle, and whether nothing stood in front.</summary>
    public List<(double At, double Right, double Up, bool Clear)> CarSeen { get; } = [];
    /// <summary>The middle of the car in the window, in points.</summary>
    public PointF CarAt { get; private set; }
    /// <summary>All of the car in the window.</summary>
    public RectangleF CarBox { get; private set; }
    Point _pointer;
    public double Roll { get; private set; }
    double _rollSpeed, _rollGoal, _lastRollPress = -1000;
    public int FreecamToggles { get; private set; }
    public HashSet<Keys> Down { get; } = [];
    public Dictionary<Keys, double> HeldMs { get; } = [];
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Flash { get; set; }
    public double? FlashShownAt { get; private set; }
    public (double X, double Y, double Z) Position => (_x, _y, _z);

    public GameForm()
    {
        Text = "SlopCam TestBench";
        ClientSize = new Size(1280, 720);
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        KeyPreview = true;
        // One step for each picture at a steady rhythm, as in a real game. A Windows timer would wait whenever the mouse is busy.
        Shown += (_, _) => new Thread(() =>
        {
            for (double next = 0; ; next = Math.Max(next + Volatile.Read(ref _every), _clock.Elapsed.TotalMilliseconds - 5))
            {
                while (next - _clock.Elapsed.TotalMilliseconds is var left and > 0) if (left > 2.5) Thread.Sleep(1); else Thread.SpinWait(100);
                try { Invoke(() => { Step(_clock.Elapsed.TotalMilliseconds); Refresh(); }); }
                catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { return; } // closed
            }
        }) { IsBackground = true }.Start();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var d = new RawDevice { UsagePage = 1, Usage = 2, Target = Handle };
        RegisterRawInputDevices([d], 1, Marshal.SizeOf<RawDevice>());
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x00FF)
        {
            var raw = new RawMouse();
            int size = Marshal.SizeOf<RawMouse>();
            // Windows reports injected input without a device. Only that counts, so a person may use the PC meanwhile.
            if (GetRawInputData(m.LParam, 0x10000003, ref raw, ref size, 24) > 0 && raw.Type == 0)
            {
                if (raw.X != 0 || raw.Y != 0) { if (raw.Device == 0) MovedByProgram++; else MovedByHand++; }
                if (raw.Device != 0 && !CountRealMouse) { base.WndProc(ref m); return; }
                int buttons = (int)(raw.Buttons & 0xFFFF), data = (short)(raw.Buttons >> 16);
                if ((buttons & 0x4) != 0) RightHeld = true;
                if ((buttons & 0x8) != 0) RightHeld = false;
                if ((buttons & 0x400) != 0)
                {
                    WheelUnits += data;
                    _wheel += data / 120.0;
                }
                if (RightHeld && (raw.Flags & 1) == 0) // relative moves only
                {
                    CountsX += raw.X; CountsY += raw.Y;
                    _turnX += raw.X; _turnY += raw.Y;
                }
            }
        }
        base.WndProc(ref m);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Watched.Contains(e.KeyCode) && Down.Add(e.KeyCode) && e.KeyCode == Toggle && Down.Contains(Keys.ShiftKey))
        {
            FreecamToggles++;
            if (FreecamAllowed) FreecamOn = !FreecamOn;
            if (FreecamOn) (_pitch, _pitchGoal, _pitchSpeed) = (StartsAt, StartsAt, 0);
            _rollGoal = Roll = _rollSpeed = 0; _flies = 1;
        }
        else if (e.KeyCode == MenuKey && MenuKey != Keys.None) _menu = !_menu;
        else if (e.KeyCode == Keys.Up && ArrowsMenu && FreecamOn) _panel = !_panel;
        else if (!Tilts || !FreecamOn) { }
        else if (e.KeyCode == Keys.X && !DoubleTapLevels) (_rollGoal, Roll, _rollSpeed) = (0, 0, 0);
        else if (e.KeyCode is Keys.Z or Keys.C && Clock is var now && now != _lastRollPress && !_rollKeys.Contains(e.KeyCode))
        {
            _rollKeys.Add(e.KeyCode);
            if (now - _lastRollPress < 250 && DoubleTapLevels) (_rollGoal, Roll, _rollSpeed, _rollIgnored) = (0, 0, 0, true); // a double tap straightens
            _lastRollPress = now;
        }
        e.Handled = true;
    }
    protected override void OnKeyUp(KeyEventArgs e) { Down.Remove(e.KeyCode); _rollKeys.Remove(e.KeyCode); }
    readonly HashSet<Keys> _rollKeys = [];
    bool _rollIgnored;
    protected override bool ProcessDialogKey(Keys k) => false;

    /// <summary>The same game without a window, for checks that leave the mouse alone: moves on to this time, in milliseconds.</summary>
    public void Advance(double now, int countsX, int countsY) { _virtual = now; _turnX += countsX; _turnY += countsY; Step(now); }

    /// <summary>Whether no block stands between the camera and the middle of the car.</summary>
    public bool CarInSight()
    {
        if (_car is not { } car) return false;
        var random = new Random(7);
        foreach (var b in Enumerable.Range(0, 70).Select(_ => (X: random.Next(-9, 10) * 6.0 + 3, Z: random.Next(-9, 10) * 6.0, H: random.Next(2, 14), Hue: random.Next(4))).ToArray())
            for (double t = 0; t < 1; t += 0.01)
                if (Math.Abs(_x + (car.X - _x) * t - b.X) < 1.6 && Math.Abs(_z + (car.Z - _z) * t - b.Z) < 1.6 && _y + (1.1 - _y) * t < b.H) return false;
        if (Trees)
            foreach (var o in _others)
                for (double t = 0; t < 0.97; t += 0.01)
                {
                    double x = _x + (car.X - _x) * t - o.X, y = _y + (1.1 - _y) * t, z = _z + (car.Z - _z) * t - o.Z;
                    if (o.Kind == 1 ? x * x + z * z < 2 && y < 1.5 : x * x + z * z + Math.Pow(y - o.H, 2) < 1.8 * 1.8) return false;
                }
        return true;
    }

    /// <summary>Looks to where the freecam starts.</summary>
    public void Begin() => (_pitch, _pitchGoal, _pitchSpeed) = (StartsAt, StartsAt, 0);
    public void Begin(double x, double y, double z, double yaw) => (_x, _y, _z, _yaw, _yawGoal) = (x, y, z, yaw, yaw);

    /// <summary>Whether the car can be seen from here now and for so many seconds.</summary>
    public bool StaysInSight(double seconds)
    {
        if (_car is not { } car || Drive is not { } drive) return false;
        try
        {
            for (double t = 0; t <= seconds; t += 0.1) { var (x, z) = drive(_last / 1000 + t); _car = (x, z, 0); if (!CarInSight()) return false; }
            return true;
        }
        finally { _car = car; }
    }

    void Step(double now)
    {
        double dt = now - _last;
        _last = now;
        _usualStep += (dt / 1000 - _usualStep) * 0.05;
        double share = dt * 60 / 1000 * Math.Sqrt(Math.Tan(_fov * Math.PI / 360) / Math.Tan(35 * Math.PI / 180));
        if (_menu) _turnX = _turnY = 0;
        if (Springy && FreecamOn)
        {
            _yawGoal += _turnX / 2.67 * share;
            _pitchGoal -= _turnY / 2.67 * 0.75 * share;
            for (double left = dt / 1000; left > 0; left -= 0.002)
            {
                double w = 2 * Math.PI * Stiff;
                double h = Math.Min(left, 0.002);
                _yawSpeed += (w * w * (_yawGoal - _yaw) - 2 * w * _yawSpeed) * h; _yaw += _yawSpeed * h;
                _pitchSpeed += (w * w * (_pitchGoal - _pitch) - 2 * w * _pitchSpeed) * h; _pitch += _pitchSpeed * h;
            }
            double over = _pitch - Math.Clamp(_pitch, -90, 90); // it stops there, and what the spring still had to give is lost
            _pitch -= over; _pitchGoal -= over;
        }
        else
        {
            _yaw = _yawGoal = _yaw + _turnX / 2.67 * share;
            _pitch = _pitchGoal = Math.Clamp(_pitch - _turnY / 2.67 * 0.75 * share, -90, 90);
            _yawSpeed = _pitchSpeed = 0;
        }
        _fov = Math.Clamp(_fov - _wheel * 2.5 * share, 1, 120);
        _turnX = _turnY = _wheel = 0;
        foreach (var k in Down) HeldMs[k] = HeldMs.GetValueOrDefault(k) + dt;
        double Dir(Keys a, Keys b) => (Down.Contains(a) ? 1 : 0) - (Down.Contains(b) ? 1 : 0);
        if (_rollKeys.Count == 0) _rollIgnored = false;
        if (!_rollIgnored && Tilts && FreecamOn) _rollGoal += Dir(Keys.C, Keys.Z) * 90 * dt / 1000 * Math.Sqrt(Math.Tan(_fov * Math.PI / 360) / Math.Tan(35 * Math.PI / 180)); // zoomed in it leans slower, as in Roblox
        for (double left = dt / 1000; left > 0; left -= 0.002) // the same slow spring as the real freecam
        {
            const double w = 2 * Math.PI;
            _rollSpeed += (w * w * (_rollGoal - Roll) - 2 * w * _rollSpeed) * Math.Min(left, 0.002);
            Roll += _rollSpeed * Math.Min(left, 0.002);
        }
        if (ArrowsSpeedUp && FreecamOn) _flies = Math.Clamp(_flies + 0.75 * dt / 1000 * Dir(Keys.Up, Keys.Down), 0.01, 4);
        double speed = (Down.Contains(Keys.ShiftKey) ? ShiftStops ? 0 : ShiftSlows ? 16 * Shifted : 16 : 16) * _flies, blend = 1 - Math.Exp(-dt / 180);
        double r = _yaw * Math.PI / 180, f = Dir(Keys.W, Keys.S), s = Dir(Keys.D, Keys.A);
        double gx = (Math.Sin(r) * f + Math.Cos(r) * s) * speed, gz = (Math.Cos(r) * f - Math.Sin(r) * s) * speed, gy = Dir(Keys.E, Keys.Q) * speed;
        if (FlyStiff > 0)
        {
            double w = 2 * Math.PI * FlyStiff, t = dt / 1000, decay = Math.Exp(-w * t);
            void Spring(ref double v, double goal, int i) { double off = v - goal, k = _gain[i] + w * off; v = goal + (off + k * t) * decay; _gain[i] = (_gain[i] - w * k * t) * decay; }
            Spring(ref _vx, gx, 0); Spring(ref _vy, gy, 1); Spring(ref _vz, gz, 2);
        }
        else { _vx += (gx - _vx) * blend; _vz += (gz - _vz) * blend; _vy += (gy - _vy) * blend; }
        _x += _vx * dt / 1000; _y = Math.Max(0.5, _y + _vy * dt / 1000); _z += _vz * dt / 1000;
        if (ThirdPerson && !FreecamOn)
        {
            if (!_was) (_px, _pz, _was) = (_x + 8 * Math.Sin(_yaw * Math.PI / 180), _z + 8 * Math.Cos(_yaw * Math.PI / 180), true);
            double a = _yaw * Math.PI / 180, c = _pitch * Math.PI / 180;
            (_x, _y, _z) = (_px - 8 * Math.Sin(a) * Math.Cos(c), Math.Max(0.5, 1.6 - 8 * Math.Sin(c)), _pz - 8 * Math.Cos(a) * Math.Cos(c));
        }
        else _was = false;
        if (Drive is { } drive)
        {
            var (cx, cz) = drive(now / 1000); var (nx, nz) = drive(now / 1000 + 0.05);
            _car = (cx, cz, Math.Atan2(nx - cx, nz - cz));
            double dx = cx - _x, dz = cz - _z, far = Math.Sqrt(dx * dx + dz * dz);
            CarSeen.Add((now, Math.IEEERemainder(Math.Atan2(dx, dz) * 180 / Math.PI - _yaw, 360), Math.Atan2(1.1 - _y, far) * 180 / Math.PI - _pitch, CarInSight()));
        }
        else _car = null;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Draw(e.Graphics, ClientSize.Width, ClientSize.Height);
    }

    public void Draw(Graphics g, int w, int h)
    {
        if (w == 0 || h == 0) return;
        if (Flash)
        {
            g.Clear(Color.White);
            var noise = new Random(1);
            for (int i = 0; i < 900; i++)
                using (var b = new SolidBrush(Color.FromArgb(noise.Next(256), noise.Next(256), noise.Next(256))))
                    g.FillRectangle(b, noise.Next(w), noise.Next(h), 40, 40);
            FlashShownAt ??= Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
            return;
        }
        FlashShownAt = null;

        double yaw = _yaw * Math.PI / 180, pitch = _pitch * Math.PI / 180, focal = h / 2.0 / Math.Tan(_fov * Math.PI / 360);
        float horizon = (float)Math.Clamp(h / 2.0 + Math.Tan(pitch) * focal, -5000, 5000);
        using (var sky = new LinearGradientBrush(new RectangleF(0, horizon - 900, w, 901), Color.FromArgb(38, 58, 104), Color.FromArgb(244, 164, 104), 90f))
            g.FillRectangle(sky, 0, horizon - 899, w, 899);
        using (var ground = new SolidBrush(Color.FromArgb(52, 56, 66))) g.FillRectangle(ground, 0, horizon, w, Math.Max(0, h - horizon + 5000));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (Roll != 0) { g.TranslateTransform(w / 2f, h / 2f); g.RotateTransform(-(float)Roll); g.TranslateTransform(-w / 2f, -h / 2f); }

        (double X, double Y, double Z) View(double px, double py, double pz)
        {
            double dx = px - _x, dy = py - _y, dz = pz - _z;
            double rx = dx * Math.Cos(yaw) - dz * Math.Sin(yaw), rz = dx * Math.Sin(yaw) + dz * Math.Cos(yaw);
            return (rx, dy * Math.Cos(pitch) - rz * Math.Sin(pitch), dy * Math.Sin(pitch) + rz * Math.Cos(pitch));
        }
        PointF Screen((double X, double Y, double Z) v) => new((float)(w / 2.0 + v.X / v.Z * focal), (float)(h / 2.0 - v.Y / v.Z * focal));

        using (var line = new Pen(Color.FromArgb(150, 240, 200, 80), 2))
            for (int i = -60; i <= 60; i += 6)
                for (int j = -60; j < 60; j += 6)
                {
                    var a = View(i, 0, j); var b = View(i, 0, j + 3);
                    if (a.Z > 0.5 && b.Z > 0.5) g.DrawLine(line, Screen(a), Screen(b));
                }

        void Car()
        {
            if (_car is not { } car) return;
            CarAt = Screen(View(car.X, 1.1, car.Z));
            CarBox = RectangleF.Empty;
            OneCar(car, CarColour, true);
        }
        void OneCar((double X, double Z, double Heading) car, Color paint, bool mine)
        {
            void Box(double from, double to, double half, double low, double high, Color c)
            {
                (double X, double Z) At(double along, double side) => (car.X + Math.Sin(car.Heading) * along + Math.Cos(car.Heading) * side, car.Z + Math.Cos(car.Heading) * along - Math.Sin(car.Heading) * side);
                var corners = new[] { At(from, -half), At(to, -half), At(to, half), At(from, half) };
                var sides = Enumerable.Range(0, 4).Select(i => (A: corners[i], B: corners[(i + 1) % 4], Shade: i % 2 == 0 ? 0.75 : 1.0)).OrderByDescending(s => Math.Pow((s.A.X + s.B.X) / 2 - _x, 2) + Math.Pow((s.A.Z + s.B.Z) / 2 - _z, 2));
                foreach (var (a, b, shade) in sides)
                {
                    var v = new[] { View(a.X, low, a.Z), View(b.X, low, b.Z), View(b.X, high, b.Z), View(a.X, high, a.Z) };
                    if (v.Any(p => p.Z < 0.5)) return;
                    using var fill = new SolidBrush(Color.FromArgb((int)(c.R * shade), (int)(c.G * shade), (int)(c.B * shade)));
                    var points = v.Select(Screen).ToArray();
                    g.FillPolygon(fill, points);
                    if (mine) foreach (var at in points) CarBox = CarBox.IsEmpty ? new(at, new(0.1f, 0.1f)) : RectangleF.Union(CarBox, new(at, new(0.1f, 0.1f)));
                }
                var roof = corners.Select(k => View(k.X, high, k.Z)).ToArray();
                if (_y > high && roof.All(p => p.Z > 0.5)) using (var fill = new SolidBrush(c)) g.FillPolygon(fill, roof.Select(Screen).ToArray());
            }
            Box(-2.1, 2.1, 0.95, 0, 0.35, Color.FromArgb(24, 24, 26));
            Box(-2.2, 2.2, 0.95, 0.35, 1.0, paint);
            Box(-1.3, 0.9, 0.8, 1.0, 1.6, Color.FromArgb(70, 88, 104));
        }

        void Other((double X, double Z, double H, int Kind, Color C, double Heading) o)
        {
            if (o.Kind == 1) { OneCar((o.X, o.Z, o.Heading), o.C, false); return; }
            var foot = View(o.X, 0, o.Z); var top = View(o.X, o.H, o.Z);
            if (foot.Z < 1 || top.Z < 1) return;
            using (var trunk = new Pen(Color.FromArgb(96, 70, 48), (float)(0.5 / foot.Z * focal))) g.DrawLine(trunk, Screen(foot), Screen(top));
            var leaves = new Random((int)(o.H * 1000));
            for (int i = 0; i < 16; i++)
            {
                double up = leaves.NextDouble() * 2.6 - 1.2, side = (leaves.NextDouble() - 0.5) * 2.4, size = 0.5 + leaves.NextDouble() * 0.7;
                var at = Screen((top.X + side, top.Y + up, top.Z)); float r = (float)(size / top.Z * focal); double shade = 0.65 + leaves.NextDouble() * 0.5;
                using var fill = new SolidBrush(Color.FromArgb((int)(o.C.R * shade), (int)(o.C.G * shade), (int)(o.C.B * shade)));
                g.FillEllipse(fill, at.X - r, at.Y - r, 2 * r, 2 * r);
            }
        }

        bool drawn = false;
        double Away(double px, double pz) => Math.Pow(px - _x, 2) + Math.Pow(pz - _z, 2);
        var others = new Queue<(double X, double Z, double H, int Kind, Color C, double Heading)>(Trees ? _others.OrderByDescending(o => Away(o.X, o.Z)) : []);
        void Until(double near)
        {
            while (true)
            {
                double next = others.Count > 0 ? Away(others.Peek().X, others.Peek().Z) : -1, own = !drawn && _car is { } k ? Away(k.X, k.Z) : -1;
                if (Math.Max(next, own) <= near) return;
                if (own >= next) { Car(); drawn = true; } else Other(others.Dequeue());
            }
        }
        var random = new Random(7);
        var blocks = Enumerable.Range(0, 70).Select(_ => (X: random.Next(-9, 10) * 6.0 + 3, Z: random.Next(-9, 10) * 6.0, H: random.Next(2, 14), Hue: random.Next(4)))
            .OrderByDescending(b => Math.Pow(b.X - _x, 2) + Math.Pow(b.Z - _z, 2));
        Color[] palette = [Color.FromArgb(214, 72, 58), Color.FromArgb(48, 104, 190), Color.FromArgb(232, 132, 44), Color.FromArgb(226, 226, 230)];
        foreach (var b in blocks)
        {
            Until(Away(b.X, b.Z)); // far things first
            var c = palette[b.Hue];
            void Face(double x0, double z0, double x1, double z1, double shade)
            {
                var v = new[] { View(x0, 0, z0), View(x1, 0, z1), View(x1, b.H, z1), View(x0, b.H, z0) };
                if (v.Any(p => p.Z < 0.5)) return;
                using var fill = new SolidBrush(Color.FromArgb((int)(c.R * shade), (int)(c.G * shade), (int)(c.B * shade)));
                g.FillPolygon(fill, v.Select(Screen).ToArray());
            }
            const double s = 1.6;
            if (_z < b.Z - s) Face(b.X - s, b.Z - s, b.X + s, b.Z - s, 1.0);
            if (_z > b.Z + s) Face(b.X - s, b.Z + s, b.X + s, b.Z + s, 0.55);
            if (_x < b.X - s) Face(b.X - s, b.Z - s, b.X - s, b.Z + s, 0.75);
            if (_x > b.X + s) Face(b.X + s, b.Z - s, b.X + s, b.Z + s, 0.85);
        }
        Until(-0.5);
        if (ThirdPerson && (FreecamOn ? _px != 0 || _pz != 0 : true))
        {
            var foot = View(_px, 0, _pz); var top = View(_px, 2.6, _pz);
            if (foot.Z > 1 && top.Z > 1)
            {
                var (a, b) = (Screen(top), Screen(foot)); float wide = (b.Y - a.Y) * 0.4f;
                g.FillRectangle(Brushes.SteelBlue, a.X - wide / 2, a.Y + wide * 0.6f, wide, (b.Y - a.Y) * 0.4f);
                g.FillRectangle(Brushes.DarkOliveGreen, a.X - wide / 3, a.Y + wide * 0.6f + (b.Y - a.Y) * 0.4f, wide * 2 / 3, (b.Y - a.Y) * 0.36f);
                g.FillEllipse(Brushes.Gold, a.X - wide / 3, a.Y, wide * 2 / 3, wide * 0.7f);
            }
        }
        g.ResetTransform();
        if (_panel) { g.FillRectangle(Brushes.Black, w * 0.28f, h * 0.2f, w * 0.17f, h * 0.55f); for (int i = 0; i < 7; i++) g.FillRectangle(Brushes.LightGray, w * 0.29f, h * (0.23f + i * 0.07f), w * (0.08f + 0.01f * i), h * 0.03f); }
        if (_menu) { g.Clear(Color.FromArgb(44, 46, 54)); for (int i = 0; i < 6; i++) g.FillRectangle(Brushes.DimGray, w * 0.3f, h * (0.2f + i * 0.1f), w * 0.4f, h * 0.07f); }
        if (FreecamOn && HidesPointer) return;
        if (_virtual != null) return;
        var at = PointToClient(_pointer);
        _pointer = Cursor.Position;
        Point[] arrow = [new(at.X, at.Y), new(at.X, at.Y + 17), new(at.X + 5, at.Y + 12), new(at.X + 12, at.Y + 12)];
        g.FillPolygon(Brushes.White, arrow); g.DrawPolygon(Pens.Black, arrow);
    }

    [StructLayout(LayoutKind.Sequential)] struct RawDevice { public ushort UsagePage, Usage; public uint Flags; public nint Target; }
    [StructLayout(LayoutKind.Sequential)]
    struct RawMouse
    {
        public uint Type, Size; public nint Device, WParam;
        public ushort Flags, Pad; public uint Buttons, RawButtons; public int X, Y; public uint Extra;
    }
    [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(RawDevice[] d, int n, int size);
    [DllImport("user32.dll")] static extern int GetRawInputData(nint h, uint cmd, ref RawMouse data, ref int size, int header);
}
