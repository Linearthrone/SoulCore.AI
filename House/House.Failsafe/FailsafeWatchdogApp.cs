using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using SoulCore.Inference.Tools.Desktop;

namespace House.Failsafe;

/// <summary>
/// Tiny no-UI process: own message pump + LL keyboard/mouse hooks. Posts trip
/// events to Host over loopback. Hook callbacks stay non-blocking.
/// </summary>
public static class FailsafeWatchdogApp
{
    public static int Run(string[] args)
    {
        var cfg = WatchdogArgs.Parse(args);
        using var runtime = new FailsafeWatchdogRuntime(cfg);
        runtime.Start();
        return runtime.RunMessagePump();
    }
}

internal sealed class WatchdogArgs
{
    public string HostBaseUrl { get; init; } = "http://127.0.0.1:7710";
    public string Hotkey { get; init; } = "Ctrl+Alt+Pause";
    public bool CornerEnabled { get; init; } = true;
    public int CornerDwellMs { get; init; } = 600;
    public string? Token { get; init; }

    public static WatchdogArgs Parse(string[] args)
    {
        var host = "http://127.0.0.1:7710";
        var hotkey = "Ctrl+Alt+Pause";
        var corner = true;
        var dwell = 600;
        string? token = null;

        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (a)
            {
                case "--host":
                    host = Next() ?? host;
                    break;
                case "--hotkey":
                    hotkey = Next() ?? hotkey;
                    break;
                case "--corner-enabled":
                    corner = !string.Equals(Next(), "false", StringComparison.OrdinalIgnoreCase);
                    break;
                case "--corner-dwell-ms":
                    if (int.TryParse(Next(), out var ms))
                        dwell = Math.Max(50, ms);
                    break;
                case "--token":
                    token = Next();
                    break;
            }
        }

        return new WatchdogArgs
        {
            HostBaseUrl = host.TrimEnd('/'),
            Hotkey = hotkey,
            CornerEnabled = corner,
            CornerDwellMs = dwell,
            Token = token,
        };
    }
}

internal sealed class FailsafeWatchdogRuntime : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int WmMouseMove = 0x0200;
    private const int WmQuit = 0x0012;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const int LlkHfInjected = 0x10;
    private const int LlmHfInjected = 0x01;

    private readonly WatchdogArgs _args;
    private readonly FailsafeChordDetector _chord = new();
    private readonly FailsafeCornerDetector _corner = new();
    private readonly HttpClient _http = new();
    private readonly object _notifyGate = new();
    private int _notifyQueued;
    private Thread? _thread;
    private IntPtr _kbdHook;
    private IntPtr _mouseHook;
    private LowLevelProc? _kbdProc;
    private LowLevelProc? _mouseProc;
    private int _win32ThreadId;
    private volatile bool _running;

    public FailsafeWatchdogRuntime(WatchdogArgs args)
    {
        _args = args;
        _chord.Configure(args.Hotkey);
        _corner.DwellMs = args.CornerDwellMs;
        _chord.Tripped += () => QueueTrip("panic-chord");
        _corner.Tripped += () => QueueTrip("corner-kill");
        if (!string.IsNullOrWhiteSpace(args.Token))
        {
            _http.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", args.Token);
            _http.DefaultRequestHeaders.TryAddWithoutValidation("X-Api-Key", args.Token);
        }
    }

    public void Start()
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("House.Failsafe: Windows-only; idle.");
            // Stay alive so Host does not flap-restart on Linux.
            _running = true;
            return;
        }

        _running = true;
        _thread = new Thread(HookThreadMain)
        {
            IsBackground = true,
            Name = "House-Failsafe-Hooks",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public int RunMessagePump()
    {
        if (!OperatingSystem.IsWindows())
        {
            while (_running)
                Thread.Sleep(1000);
            return 0;
        }

        // Hook thread owns the pump; this process waits for it.
        _thread?.Join();
        return 0;
    }

    public void Dispose()
    {
        _running = false;
        var tid = _win32ThreadId;
        if (tid != 0)
            PostThreadMessage(tid, WmQuit, IntPtr.Zero, IntPtr.Zero);
        _thread?.Join(2000);
        _http.Dispose();
    }

    private void HookThreadMain()
    {
        _win32ThreadId = GetCurrentThreadId();
        _kbdProc = KeyboardHook;
        _mouseProc = MouseHook;
        _kbdHook = SetWindowsHookEx(WhKeyboardLl, _kbdProc, GetModuleHandle(null), 0);
        if (_args.CornerEnabled)
            _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseProc, GetModuleHandle(null), 0);

        if (_kbdHook == IntPtr.Zero)
        {
            Console.Error.WriteLine("House.Failsafe: failed to install WH_KEYBOARD_LL");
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
            if (_kbdHook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_kbdHook);
                _kbdHook = IntPtr.Zero;
            }

            if (_mouseHook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }
        }
    }

    private IntPtr KeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            if (msg is WmKeyDown or WmSysKeyDown or WmKeyUp or WmSysKeyUp)
            {
                var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                var injected = (info.flags & LlkHfInjected) != 0;
                var down = msg is WmKeyDown or WmSysKeyDown;
                // Keep the callback tiny — detector itself is lock+hashset only.
                _chord.ApplyKey(info.vkCode, down, injected);
            }
        }

        return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
    }

    private IntPtr MouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam.ToInt32() == WmMouseMove && _args.CornerEnabled)
        {
            var info = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
            var injected = (info.flags & LlmHfInjected) != 0;
            var vx = GetSystemMetrics(SmXVirtualScreen);
            var vy = GetSystemMetrics(SmYVirtualScreen);
            var vw = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
            var vh = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));
            _corner.Observe(
                info.pt_x,
                info.pt_y,
                vx,
                vy,
                vw,
                vh,
                DateTimeOffset.UtcNow,
                injected,
                HostPointerPark.IsActive);
        }

        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void QueueTrip(string reason)
    {
        // Single outstanding notify — avoid Host spam if chord repeats.
        if (Interlocked.Exchange(ref _notifyQueued, 1) == 1)
            return;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                NotifyHost(reason);
            }
            finally
            {
                Interlocked.Exchange(ref _notifyQueued, 0);
            }
        });
    }

    private void NotifyHost(string reason)
    {
        lock (_notifyGate)
        {
            try
            {
                var url = _args.HostBaseUrl + "/api/failsafe/trip";
                using var content = new StringContent(
                    JsonSerializer.Serialize(new { reason }),
                    Encoding.UTF8,
                    "application/json");
                using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
                using var resp = _http.Send(req);
                Console.WriteLine($"failsafe trip ({reason}) → {(int)resp.StatusCode}");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"failsafe notify failed: {ex.Message}");
            }
        }
    }

    private delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);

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
    private struct MsLlHookStruct
    {
        public int pt_x;
        public int pt_y;
        public int mouseData;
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
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);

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

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
