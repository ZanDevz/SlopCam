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
    static readonly HashSet<Keys> Watched = [Keys.W, Keys.A, Keys.S, Keys.D, Keys.Q, Keys.E, Keys.ShiftKey, Keys.P, Keys.Z, Keys.C];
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
    /// <summary>Like Roblox: the pointer is part of the picture, and gone while the freecam is on.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool FreecamOn { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool FreecamAllowed { get; set; } = true;
    /// <summary>A slow PC: this long between two pictures, and the pointer is one picture late, as in real games.</summary>
    public void DrawEvery(int ms) => Volatile.Write(ref _every, ms);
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
                try { Invoke(() => { Step(); Refresh(); }); }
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
            if (GetRawInputData(m.LParam, 0x10000003, ref raw, ref size, 24) > 0 && raw.Type == 0 && (raw.Device == 0 || CountRealMouse))
            {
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
        if (Watched.Contains(e.KeyCode) && Down.Add(e.KeyCode) && e.KeyCode == Keys.P && e.Shift)
        {
            FreecamToggles++;
            if (FreecamAllowed) FreecamOn = !FreecamOn;
            _rollGoal = Roll = _rollSpeed = 0;
        }
        else if (e.KeyCode is Keys.Z or Keys.C && _clock.Elapsed.TotalMilliseconds is var now && now != _lastRollPress && !_rollKeys.Contains(e.KeyCode))
        {
            _rollKeys.Add(e.KeyCode);
            if (now - _lastRollPress < 250) (_rollGoal, Roll, _rollSpeed, _rollIgnored) = (0, 0, 0, true); // a double tap straightens
            _lastRollPress = now;
        }
        e.Handled = true;
    }
    protected override void OnKeyUp(KeyEventArgs e) { Down.Remove(e.KeyCode); _rollKeys.Remove(e.KeyCode); }
    readonly HashSet<Keys> _rollKeys = [];
    bool _rollIgnored;
    protected override bool ProcessDialogKey(Keys k) => false;

    void Step()
    {
        double now = _clock.Elapsed.TotalMilliseconds, dt = now - _last;
        _last = now;
        _usualStep += (dt / 1000 - _usualStep) * 0.05;
        double share = dt * 60 / 1000 * Math.Sqrt(Math.Tan(_fov * Math.PI / 360) / Math.Tan(35 * Math.PI / 180));
        _yaw += _turnX / 2.67 * share;
        _pitch = Math.Clamp(_pitch - _turnY / 2.67 * 0.75 * share, -89, 89);
        _fov = Math.Clamp(_fov - _wheel * 2.5 * share, 1, 120);
        _turnX = _turnY = _wheel = 0;
        foreach (var k in Down) HeldMs[k] = HeldMs.GetValueOrDefault(k) + dt;
        double Dir(Keys a, Keys b) => (Down.Contains(a) ? 1 : 0) - (Down.Contains(b) ? 1 : 0);
        if (_rollKeys.Count == 0) _rollIgnored = false;
        if (!_rollIgnored) _rollGoal += Dir(Keys.C, Keys.Z) * 90 * dt / 1000;
        for (double left = dt / 1000; left > 0; left -= 0.002) // the same slow spring as the real freecam
        {
            const double w = 2 * Math.PI;
            _rollSpeed += (w * w * (_rollGoal - Roll) - 2 * w * _rollSpeed) * Math.Min(left, 0.002);
            Roll += _rollSpeed * Math.Min(left, 0.002);
        }
        double speed = Down.Contains(Keys.ShiftKey) ? 4 : 16, blend = 1 - Math.Exp(-dt / 180);
        double r = _yaw * Math.PI / 180, f = Dir(Keys.W, Keys.S), s = Dir(Keys.D, Keys.A);
        _vx += ((Math.Sin(r) * f + Math.Cos(r) * s) * speed - _vx) * blend;
        _vz += ((Math.Cos(r) * f - Math.Sin(r) * s) * speed - _vz) * blend;
        _vy += (Dir(Keys.E, Keys.Q) * speed - _vy) * blend;
        _x += _vx * dt / 1000; _y = Math.Max(0.5, _y + _vy * dt / 1000); _z += _vz * dt / 1000;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        int w = ClientSize.Width, h = ClientSize.Height;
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
        g.TranslateTransform(w / 2f, h / 2f); g.RotateTransform(-(float)Roll); g.TranslateTransform(-w / 2f, -h / 2f);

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

        var random = new Random(7);
        var blocks = Enumerable.Range(0, 70).Select(_ => (X: random.Next(-9, 10) * 6.0 + 3, Z: random.Next(-9, 10) * 6.0, H: random.Next(2, 14), Hue: random.Next(4)))
            .OrderByDescending(b => Math.Pow(b.X - _x, 2) + Math.Pow(b.Z - _z, 2));
        Color[] palette = [Color.FromArgb(214, 72, 58), Color.FromArgb(48, 104, 190), Color.FromArgb(232, 132, 44), Color.FromArgb(226, 226, 230)];
        foreach (var b in blocks)
        {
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
        if (FreecamOn) return;
        g.ResetTransform();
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
