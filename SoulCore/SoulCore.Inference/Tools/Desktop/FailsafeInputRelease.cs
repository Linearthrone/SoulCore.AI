using System.Runtime.InteropServices;

namespace SoulCore.Inference.Tools.Desktop;

/// <summary>
/// Best-effort release of held mouse buttons and common modifiers after a failsafe trip.
/// Safe no-op off Windows.
/// </summary>
public static class FailsafeInputRelease
{
    public static void ReleaseAll()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            var inputs = new[]
            {
                MouseUp(MOUSEEVENTF_LEFTUP),
                MouseUp(MOUSEEVENTF_RIGHTUP),
                MouseUp(MOUSEEVENTF_MIDDLEUP),
                KeyUp(0x10), // Shift
                KeyUp(0x11), // Ctrl
                KeyUp(0x12), // Alt
                KeyUp(0x5B), // LWin
                KeyUp(0x5C), // RWin
            };
            _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }
        catch
        {
            // Trip must not throw from release.
        }
    }

    private static INPUT MouseUp(uint flags) => new()
    {
        type = INPUT_MOUSE,
        U = new InputUnion
        {
            mi = new MOUSEINPUT { dwFlags = flags },
        },
    };

    private static INPUT KeyUp(ushort vk) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion
        {
            ki = new KEYBDINPUT { wVk = vk, dwFlags = KEYEVENTF_KEYUP },
        },
    };

    private const int INPUT_MOUSE = 0;
    private const int INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public int type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}
