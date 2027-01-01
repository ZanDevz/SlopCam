using System.Diagnostics;
using System.Runtime.InteropServices;

// Never a DLL that somebody put next to the program.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace SlopCam.Core;

/// <summary>The game window that is filmed and controlled.</summary>
public sealed class GameWindow(string[] processNames)
{
    public nint Handle { get; private set; }
    public bool Exists => Handle != 0 && Native.IsWindow(Handle);
    public bool Focused => Handle != 0 && Native.GetForegroundWindow() == Handle;

    /// <summary>Looks the window up again. Cheap while the known window is still open.</summary>
    public bool Refresh()
    {
        if (Exists) return true;
        Handle = 0;
        foreach (var name in processNames)
            foreach (var p in Process.GetProcessesByName(name))
                using (p)
                {
                    try { if (Handle == 0 && p.MainWindowHandle != 0) Handle = p.MainWindowHandle; }
                    catch (InvalidOperationException) { } // it exited in between
                }
        return Handle != 0;
    }

    /// <summary>Client area in screen pixels, or null when the window is minimised or gone.</summary>
    public (int X, int Y, int Width, int Height)? ClientArea()
    {
        if (Handle == 0 || Native.IsIconic(Handle) || !Native.GetClientRect(Handle, out var r)) return null;
        var p = new Native.Point();
        if (!Native.ClientToScreen(Handle, ref p) || r.Right <= 0 || r.Bottom <= 0) return null;
        return (p.X, p.Y, r.Right, r.Bottom);
    }
}

/// <summary>Plays input into Windows, and keeps the cursor over the game while the right button is held.</summary>
public sealed class WindowsInputSink(GameWindow game) : IInputSink
{
    const uint Mouse = 0, Keyboard = 1;
    const uint MoveFlag = 0x0001, RightDown = 0x0008, RightUp = 0x0010, WheelFlag = 0x0800, NoCoalesce = 0x2000, VirtualDesk = 0x4000, Absolute = 0x8000;
    const uint Extended = 0x0001, KeyUp = 0x0002, ScanCode = 0x0008;

    public void MoveMouse(int dx, int dy) => SendMouse(MoveFlag | NoCoalesce, dx, dy, 0);

    public void Wheel(int units) { if (units != 0) SendMouse(WheelFlag, 0, 0, units); }

    bool _rightDown;

    public void RightButton(bool down)
    {
        if (down && !KeepCursorInside()) return; // another window covers the game: never click into that one
        if (down == _rightDown) return;
        _rightDown = down;
        SendMouse(down ? RightDown : RightUp, 0, 0, 0);
    }

    public void Key(Key key, bool down)
    {
        ushort code = (ushort)key;
        uint flags = ScanCode | (down ? 0 : KeyUp) | (code > 0xFF ? Extended : 0);
        var i = new Native.Input { Type = Keyboard };
        i.Union.Keyboard = new Native.KeyboardInput { Scan = (ushort)(code & 0xFF), Flags = flags };
        Native.SendInput(1, [i], Marshal.SizeOf<Native.Input>());
    }

    /// <summary>Puts the pointer on a pixel of the screen, the way a real mouse would.</summary>
    public bool Point(int x, int y)
    {
        int left = Native.GetSystemMetrics(76), top = Native.GetSystemMetrics(77);
        int width = Native.GetSystemMetrics(78), height = Native.GetSystemMetrics(79);
        SendMouse(MoveFlag | Absolute | VirtualDesk, (int)Math.Round((x - left) * 65535.0 / (width - 1)), (int)Math.Round((y - top) * 65535.0 / (height - 1)), 0);
        return true;
    }

    /// <summary>A right click outside the game would open some other program's menu, so go back to its centre.</summary>
    /// <returns>False when the game cannot be clicked at all.</returns>
    public bool KeepCursorInside()
    {
        if (game.ClientArea() is not { } a || !Native.GetCursorPos(out var c)) return false;
        const int margin = 24;
        bool inside = c.X >= a.X + margin && c.X < a.X + a.Width - margin
                   && c.Y >= a.Y + margin && c.Y < a.Y + a.Height - margin
                   && Native.GetAncestor(Native.WindowFromPoint(c), 2) == game.Handle; // not covered by an overlay
        if (inside) return true;
        if (Native.GetAncestor(Native.WindowFromPoint(new() { X = a.X + a.Width / 2, Y = a.Y + a.Height / 2 }), 2) != game.Handle) return false;
        // Sent as input rather than SetCursorPos, so it is guaranteed to land before the click that follows.
        return Point(a.X + a.Width / 2, a.Y + a.Height / 2);
    }

    static void SendMouse(uint flags, int dx, int dy, int data)
    {
        var i = new Native.Input { Type = Mouse };
        i.Union.Mouse = new Native.MouseInput { Dx = dx, Dy = dy, Data = data, Flags = flags };
        Native.SendInput(1, [i], Marshal.SizeOf<Native.Input>());
    }
}

/// <summary>Copies what is on the screen right now.</summary>
static class ScreenPixels
{
    /// <returns>BGRA, top row first, or null if Windows refused.</returns>
    public static byte[]? Grab(int x, int y, int width, int height)
    {
        nint screen = Native.GetDC(0), memory = Native.CreateCompatibleDC(screen), bitmap = Native.CreateCompatibleBitmap(screen, width, height);
        nint before = Native.SelectObject(memory, bitmap);
        try
        {
            if (!Native.BitBlt(memory, 0, 0, width, height, screen, x, y, 0x00CC0020)) return null;
            Native.SelectObject(memory, before);
            var head = new Native.BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
            var pixels = new byte[width * height * 4];
            return Native.GetDIBits(memory, bitmap, 0, (uint)height, pixels, ref head, 0) == height ? pixels : null;
        }
        finally
        {
            Native.SelectObject(memory, before);
            Native.DeleteObject(bitmap);
            Native.DeleteDC(memory);
            Native.ReleaseDC(0, screen);
        }
    }
}


static class Native
{
    [DllImport("gdi32.dll")] static extern int D3DKMTSetProcessSchedulingPriorityClass(nint process, int priority);
    /// <summary>A game that keeps the graphics card busy lets everybody else wait. Copying its picture takes only a moment, so that goes first.</summary>
    public static bool PreferOnGraphicsCard(System.Diagnostics.Process p)
    {
        const int aboveNormal = 3, high = 4;
        try
        {
            int no = D3DKMTSetProcessSchedulingPriorityClass(p.Handle, high);
            if (no != 0) no = D3DKMTSetProcessSchedulingPriorityClass(p.Handle, aboveNormal);
            if (no == 0) Trace.Write($"graphics priority set");
            return no == 0;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or EntryPointNotFoundException) { return true; } // no use trying again
    }

    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MouseInput { public int Dx, Dy, Data; public uint Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Sequential)] public struct KeyboardInput { public ushort Vk, Scan; public uint Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyboardInput Keyboard; }
    [StructLayout(LayoutKind.Sequential)] public struct Input { public uint Type; public InputUnion Union; }

    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint ms);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] public static extern bool GetClientRect(nint h, out Rect r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(nint h, ref Point p);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] public static extern nint WindowFromPoint(Point p);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint h, uint flags);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] public static extern nint GetDC(nint h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32.dll")] public static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] public static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32.dll")] public static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(nint o);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)] public static extern bool BitBlt(nint to, int x, int y, int w, int h, nint from, int fx, int fy, uint how);
    [StructLayout(LayoutKind.Sequential)]
    public struct BitmapHeader { public uint Size; public int Width, Height; public ushort Planes, Bits; public uint Compression, ImageSize; public int Xppm, Yppm; public uint Used, Important; }
    [DllImport("gdi32.dll")] public static extern int GetDIBits(nint dc, nint bitmap, uint start, uint lines, byte[] bits, ref BitmapHeader head, uint usage);
}
