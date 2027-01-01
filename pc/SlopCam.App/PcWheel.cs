using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace SlopCam.App;

/// <summary>
/// Notices when the wheel of a real mouse turns, so that the phone can show the zoom that the game now has, and when the mouse
/// moves up or down, because the game's camera turns along with it. It only listens while a phone is connected, keeps
/// nothing and never hears the buttons or the keyboard. No hook: Windows passes a copy along, and the game gets its input as
/// always.
/// </summary>
sealed class PcWheel(nint window, Action<int> turned, Action<int> moved)
{
    public const int Message = 0x00FF; // WM_INPUT
    const uint Listen = 0x100, Stop = 0x1, Input = 0x10000003;
    bool _on;

    public void Enable(bool on)
    {
        if (_on == on) return;
        var mouse = new Device { Page = 1, Usage = 2, Flags = on ? Listen : Stop, Window = on ? window : 0 };
        if (RegisterRawInputDevices([mouse], 1, Marshal.SizeOf<Device>())) _on = on;
    }

    public void Read(nint handle)
    {
        var data = new byte[64];
        int size = data.Length, header = 8 + 2 * nint.Size;
        if (GetRawInputData(handle, Input, data, ref size, header) < header + 20) return;
        // Input that a program made, ours included, comes from no device.
        if (BinaryPrimitives.ReadInt32LittleEndian(data) != 0 || BitConverter.ToInt64(data, 8) == 0) return;
        const ushort wheel = 0x0400;
        if ((BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(header + 4)) & wheel) != 0) turned(BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(header + 6)));
        int down = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(header + 16));
        if (down != 0 && (data[header] & 1) == 0) moved(down); // not from a tablet, which tells places instead of movements
    }

    [StructLayout(LayoutKind.Sequential)] struct Device { public ushort Page, Usage; public uint Flags; public nint Window; }
    [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(Device[] devices, int count, int size);
    [DllImport("user32.dll")] static extern int GetRawInputData(nint handle, uint what, byte[] data, ref int size, int header);
}
