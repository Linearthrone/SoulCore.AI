using System.Runtime.InteropServices;

namespace House.ChatDesktop.Services;

/// <summary>
/// Windows WH_KEYBOARD_LL hold-to-talk chord on a dedicated thread with its own
/// message pump. Default chord is Ctrl+Alt (modifier-only). No-op off Windows.
/// </summary>
public sealed class GlobalPushToTalkHotkey : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int WmQuit = 0x0012;
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkLShift = 0xA0;
    private const int VkRShift = 0xA1;
    private const int VkLControl = 0xA2;
    private const int VkRControl = 0xA3;
    private const int VkLMenu = 0xA4;
    private const int VkRMenu = 0xA5;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private readonly object _gate = new();
    private readonly HashSet<int> _down = new();
    private Thread? _thread;
    private volatile bool _running;
    private IntPtr _hook;
    private LowLevelKeyboardProc? _proc;
    private bool _chordDown;
    private ModifierMask _required = ModifierMask.Ctrl | ModifierMask.Alt;
    private int _win32ThreadId;

    public event Action? Pressed;
    public event Action? Released;

    public bool IsActive
    {
        get
        {
            lock (_gate)
                return _hook != IntPtr.Zero;
        }
    }

    /// <summary>
    /// Parse a chord like <c>Ctrl+Alt</c>. Modifier-only — no letter keys.
    /// Empty / null → Ctrl+Alt.
    /// </summary>
    public static bool TryParseChord(string? text, out ModifierMask mask, out string? error)
    {
        mask = ModifierMask.None;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            mask = ModifierMask.Ctrl | ModifierMask.Alt;
            return true;
        }

        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)
                || part.Equals("Control", StringComparison.OrdinalIgnoreCase))
                mask |= ModifierMask.Ctrl;
            else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase)
                     || part.Equals("Menu", StringComparison.OrdinalIgnoreCase))
                mask |= ModifierMask.Alt;
            else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                mask |= ModifierMask.Shift;
            else if (part.Equals("Win", StringComparison.OrdinalIgnoreCase)
                     || part.Equals("Windows", StringComparison.OrdinalIgnoreCase))
                mask |= ModifierMask.Win;
            else
            {
                error = $"Unsupported hotkey token '{part}' — use Ctrl/Alt/Shift/Win only.";
                mask = ModifierMask.None;
                return false;
            }
        }

        if (mask == ModifierMask.None)
        {
            error = "Hotkey chord must include at least one modifier.";
            return false;
        }

        return true;
    }

    public void Start(string? chord = null)
    {
        if (!OperatingSystem.IsWindows())
            return;

        if (!TryParseChord(chord, out var mask, out _))
            mask = ModifierMask.Ctrl | ModifierMask.Alt;

        lock (_gate)
        {
            _required = mask;
            if (_running)
                return;
            _running = true;
            _thread = new Thread(HookThreadMain)
            {
                IsBackground = true,
                Name = "Presence-PTT-Hotkey",
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_running)
                return;
            _running = false;
        }

        var tid = _win32ThreadId;
        if (tid != 0)
            PostThreadMessage(tid, WmQuit, IntPtr.Zero, IntPtr.Zero);

        var thread = _thread;
        if (thread is { IsAlive: true })
            thread.Join(2000);

        lock (_gate)
        {
            _thread = null;
            _hook = IntPtr.Zero;
            _chordDown = false;
            _down.Clear();
            _win32ThreadId = 0;
        }
    }

    public void Dispose() => Stop();

    /// <summary>
    /// Apply one hook transition and re-evaluate the chord. Used by the LL hook
    /// (vkCode is current for this event) and by unit tests on any OS.
    /// </summary>
    internal void ApplyHookKey(int vkCode, bool keyDown)
    {
        if (BitForVk(vkCode) is null)
            return;

        lock (_gate)
        {
            if (keyDown)
                _down.Add(vkCode);
            else
                _down.Remove(vkCode);
            EvaluateChordUnlocked();
        }
    }

    private void HookThreadMain()
    {
        _win32ThreadId = GetCurrentThreadId();
        _proc = HookCallback;
        _hook = SetWindowsHookEx(WhKeyboardLl, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            _running = false;
            return;
        }

        try
        {
            while (_running && GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        finally
        {
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            if (msg is WmKeyDown or WmSysKeyDown or WmKeyUp or WmSysKeyUp)
            {
                var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                if ((info.flags & 0x10) == 0) // not LLKHF_INJECTED
                {
                    var down = msg is WmKeyDown or WmSysKeyDown;
                    ApplyHookKey(info.vkCode, down);
                }
            }
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private void EvaluateChordUnlocked()
    {
        var held = ReadModifiersUnlocked();
        var active = _required != ModifierMask.None && (held & _required) == _required;
        // Extra modifiers beyond the chord must not be held.
        if ((held & ~_required) != ModifierMask.None)
            active = false;

        if (active && !_chordDown)
        {
            _chordDown = true;
            try { Pressed?.Invoke(); }
            catch { /* UI handlers log */ }
        }
        else if (!active && _chordDown)
        {
            _chordDown = false;
            try { Released?.Invoke(); }
            catch { /* ignore */ }
        }
    }

    private ModifierMask ReadModifiersUnlocked()
    {
        ModifierMask mask = ModifierMask.None;
        foreach (var vk in _down)
        {
            if (BitForVk(vk) is { } bit)
                mask |= bit;
        }

        return mask;
    }

    internal static ModifierMask? BitForVk(int vk) => vk switch
    {
        VkControl or VkLControl or VkRControl => ModifierMask.Ctrl,
        VkMenu or VkLMenu or VkRMenu => ModifierMask.Alt,
        VkShift or VkLShift or VkRShift => ModifierMask.Shift,
        VkLWin or VkRWin => ModifierMask.Win,
        _ => null
    };

    [Flags]
    public enum ModifierMask
    {
        None = 0,
        Ctrl = 1,
        Alt = 2,
        Shift = 4,
        Win = 8,
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public int vkCode;
        public int scanCode;
        public int flags;
        public int time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int pt_x;
        public int pt_y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessage(int idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern int GetCurrentThreadId();
}
