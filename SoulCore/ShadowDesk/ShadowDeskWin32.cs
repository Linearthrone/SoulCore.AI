using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using SoulCore.Inference.Tools.Desktop;

namespace ShadowDesk;

internal sealed record DeskReply(bool Ok, int Status, object Body)
{
    public IResult ToResult() => Results.Json(Body, statusCode: Status);

    public static DeskReply Fail(int status, string error) =>
        new(false, status, new { ok = false, error });

    public static DeskReply Message(string message) =>
        new(true, StatusCodes.Status200OK, new { ok = true, message });
}

/// <summary>
/// Primary-monitor capture and real foreground input for Unreal Editor.
/// Pointer coordinates arrive as pixels of the latest JPEG.
/// </summary>
internal sealed class ShadowDeskSession
{
    private const int MaxTypeChars = 2000;

    private readonly string _projectFile;
    private readonly string _editorExe;
    private readonly object _scaleGate = new();
    private int _imageW;
    private int _imageH;
    private int _screenW;
    private int _screenH;
    private int _originX;
    private int _originY;
    private bool _hasShot;

    public ShadowDeskSession(string projectFile, string editorExe)
    {
        _projectFile = projectFile;
        _editorExe = editorExe;
    }

    public DeskReply Screenshot()
    {
        var bounds = Screen.PrimaryScreen?.Bounds ?? Rectangle.Empty;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return DeskReply.Fail(500, "primary monitor is not available");

        try
        {
            using var captured = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(captured))
                graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);

            var (width, height) = ShadowDeskCoordMap.Fit(bounds.Width, bounds.Height);
            Bitmap? scaled = null;
            byte[] jpeg;
            try
            {
                Image encoded = captured;
                if (width != bounds.Width || height != bounds.Height)
                {
                    scaled = new Bitmap(captured, new Size(width, height));
                    encoded = scaled;
                }

                using var stream = new MemoryStream();
                SaveJpeg(encoded, stream, 70L);
                jpeg = stream.ToArray();
            }
            finally
            {
                scaled?.Dispose();
            }

            lock (_scaleGate)
            {
                _imageW = width;
                _imageH = height;
                _screenW = bounds.Width;
                _screenH = bounds.Height;
                _originX = bounds.X;
                _originY = bounds.Y;
                _hasShot = true;
            }

            return new DeskReply(true, StatusCodes.Status200OK, new
            {
                ok = true,
                width,
                height,
                screenWidth = bounds.Width,
                screenHeight = bounds.Height,
                format = "jpeg",
                jpegBase64 = Convert.ToBase64String(jpeg)
            });
        }
        catch (Exception ex)
        {
            return DeskReply.Fail(500, "screenshot failed: " + ex.Message);
        }
    }

    public DeskReply Windows()
    {
        var rows = EnumerateVisible();
        return new DeskReply(true, StatusCodes.Status200OK, new
        {
            ok = true,
            windows = rows.Select(row => new
            {
                title = row.Title,
                x = row.X,
                y = row.Y,
                width = row.Width,
                height = row.Height,
                process = row.Process
            })
        });
    }

    public DeskReply Focus(string? title)
    {
        var rows = EnumerateVisible()
            .Where(row => UnrealEditorProcess.IsEditor(row.Process))
            .ToList();
        if (!string.IsNullOrWhiteSpace(title))
        {
            rows = rows
                .Where(row => row.Title.Contains(title.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (rows.Count == 0)
        {
            var wanted = string.IsNullOrWhiteSpace(title) ? "Unreal Editor" : title.Trim();
            return DeskReply.Fail(404, $"no Unreal Editor window matching '{wanted}'");
        }

        var hit = rows[0];
        ShowWindow(hit.Hwnd, SwRestore);
        if (!ForceForeground(hit.Hwnd))
            return DeskReply.Fail(500, $"could not focus '{hit.Title}'");

        return DeskReply.Message($"focused '{hit.Title}'");
    }

    public DeskReply OpenEditor()
    {
        var running = Process.GetProcessesByName(UnrealEditorProcess.ImageName);
        try
        {
            if (running.Length > 0)
                return DeskReply.Message("Unreal Editor is already running");
        }
        finally
        {
            foreach (var process in running)
                process.Dispose();
        }

        if (!File.Exists(_editorExe))
            return DeskReply.Fail(500, "editor exe not found: " + _editorExe);
        if (!File.Exists(_projectFile))
            return DeskReply.Fail(500, "project file not found: " + _projectFile);

        var quoted = _projectFile.Contains(' ', StringComparison.Ordinal)
            ? "\"" + _projectFile + "\""
            : _projectFile;
        Process.Start(new ProcessStartInfo
        {
            FileName = _editorExe,
            Arguments = quoted,
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(_projectFile) ?? ""
        });
        return DeskReply.Message("launched Unreal Editor");
    }

    public DeskReply Click(int x, int y, string? button, int clicks)
    {
        if (!TryButton(button, out var down, out var up, out var error))
            return DeskReply.Fail(400, error);
        if (clicks is not (1 or 2))
            return DeskReply.Fail(400, $"unsupported clicks={clicks} (use 1 or 2)");
        if (!TryMap(x, y, out var screen, out var mapError))
            return DeskReply.Fail(400, mapError);
        if (!TryRequireEditor(out var gate))
            return gate!;

        if (!SetCursorPos(screen.X, screen.Y))
            return DeskReply.Fail(500, $"SetCursorPos({screen.X},{screen.Y}) failed");

        for (var i = 0; i < clicks; i++)
        {
            if (!SendPair(down, up))
                return DeskReply.Fail(500, "SendInput click failed");
            if (i + 1 < clicks)
                Thread.Sleep(80);
        }

        var verb = clicks == 2 ? "double-clicked" : "clicked";
        return DeskReply.Message($"{verb} {button ?? "left"} at image ({x},{y})");
    }

    public DeskReply Drag(int x1, int y1, int x2, int y2, string? button)
    {
        if (!TryButton(button, out var down, out var up, out var error))
            return DeskReply.Fail(400, error);
        if (!TryMap(x1, y1, out var start, out var mapError) || !TryMap(x2, y2, out var end, out mapError))
            return DeskReply.Fail(400, mapError);
        if (!TryRequireEditor(out var gate))
            return gate!;

        if (!SetCursorPos(start.X, start.Y) || !SendFlags(down))
            return DeskReply.Fail(500, "SendInput drag failed");

        const int steps = 8;
        for (var i = 1; i <= steps; i++)
        {
            var x = start.X + (end.X - start.X) * i / steps;
            var y = start.Y + (end.Y - start.Y) * i / steps;
            SetCursorPos(x, y);
            Thread.Sleep(10);
        }

        if (!SendFlags(up))
            return DeskReply.Fail(500, "SendInput drag release failed");
        return DeskReply.Message($"dragged {button ?? "left"} from image ({x1},{y1}) to ({x2},{y2})");
    }

    public DeskReply Scroll(int x, int y, int deltaY, int deltaX)
    {
        if (deltaY == 0 && deltaX == 0)
            return DeskReply.Fail(400, "deltaY or deltaX must be non-zero");
        if (!TryMap(x, y, out var screen, out var mapError))
            return DeskReply.Fail(400, mapError);
        if (!TryRequireEditor(out var gate))
            return gate!;
        if (!SetCursorPos(screen.X, screen.Y))
            return DeskReply.Fail(500, $"SetCursorPos({screen.X},{screen.Y}) failed");

        if (deltaY != 0 && !SendWheel(MouseeventfWheel, unchecked((uint)deltaY)))
            return DeskReply.Fail(500, "SendInput wheel failed");
        if (deltaX != 0 && !SendWheel(MouseeventfHwheel, unchecked((uint)deltaX)))
            return DeskReply.Fail(500, "SendInput hwheel failed");
        return DeskReply.Message($"scrolled at image ({x},{y}) deltaY={deltaY} deltaX={deltaX}");
    }

    public DeskReply Type(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxTypeChars)
            return DeskReply.Fail(400, $"text must be 1-{MaxTypeChars} characters");
        if (!TryRequireEditor(out var gate))
            return gate!;

        foreach (var ch in text)
        {
            if (ch == '\r')
                continue;
            if (ch == '\n')
            {
                if (!SendVk(0x0D))
                    return DeskReply.Fail(500, "SendInput enter failed");
                continue;
            }

            if (!SendUnicode(ch))
                return DeskReply.Fail(500, "SendInput type failed");
        }

        return DeskReply.Message($"typed {text.Length} characters");
    }

    public DeskReply Key(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return DeskReply.Fail(400, "key must be non-empty");
        if (!TryBuildChord(key.Trim(), out var inputs, out var error))
            return DeskReply.Fail(400, error);
        if (!TryRequireEditor(out var gate))
            return gate!;
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
            return DeskReply.Fail(500, $"SendInput key failed (sent {sent}/{inputs.Length})");
        return DeskReply.Message("pressed " + key.Trim());
    }

    private bool TryMap(int x, int y, out Point screen, out string error)
    {
        int imageW, imageH, screenW, screenH, originX, originY;
        lock (_scaleGate)
        {
            if (_hasShot)
            {
                imageW = _imageW;
                imageH = _imageH;
                screenW = _screenW;
                screenH = _screenH;
                originX = _originX;
                originY = _originY;
            }
            else
            {
                var bounds = Screen.PrimaryScreen?.Bounds ?? Rectangle.Empty;
                imageW = bounds.Width;
                imageH = bounds.Height;
                screenW = bounds.Width;
                screenH = bounds.Height;
                originX = bounds.X;
                originY = bounds.Y;
            }
        }

        if (!ShadowDeskCoordMap.Inside(x, y, imageW, imageH))
        {
            screen = Point.Empty;
            error = ShadowDeskCoordMap.OutsideImage(x, y, imageW, imageH);
            return false;
        }

        var mapped = ShadowDeskCoordMap.ToScreen(x, y, imageW, imageH, screenW, screenH);
        screen = new Point(originX + mapped.ScreenX, originY + mapped.ScreenY);
        error = "";
        return true;
    }

    private bool TryRequireEditor(out DeskReply? failure)
    {
        var hwnd = GetForegroundWindow();
        var title = WindowTitle(hwnd);
        var process = ProcessImage(hwnd);
        if (UnrealEditorProcess.IsEditor(process))
        {
            failure = null;
            return true;
        }

        failure = DeskReply.Fail(409, UnrealEditorProcess.WrongForeground(title, process));
        return false;
    }

    private static List<WinRow> EnumerateVisible()
    {
        var rows = new List<WinRow>();
        EnumWindowsProc callback = (hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd))
                return true;
            var title = WindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title))
                return true;
            if (!GetWindowRect(hwnd, out var rect))
                return true;
            rows.Add(new WinRow(
                hwnd,
                title,
                rect.Left,
                rect.Top,
                Math.Max(0, rect.Right - rect.Left),
                Math.Max(0, rect.Bottom - rect.Top),
                ProcessImage(hwnd)));
            return true;
        };
        EnumWindows(callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return rows;
    }

    private static string WindowTitle(IntPtr hwnd)
    {
        var length = GetWindowTextLength(hwnd);
        if (length <= 0)
            return "";
        var buffer = new StringBuilder(length + 1);
        _ = GetWindowText(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private static string ProcessImage(IntPtr hwnd)
    {
        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
            return "";
        try
        {
            using var process = Process.GetProcessById((int)pid);
            var name = process.ProcessName;
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return name;
            return name + ".exe";
        }
        catch
        {
            return "";
        }
    }

    private static bool ForceForeground(IntPtr hwnd)
    {
        var foreground = GetForegroundWindow();
        var foregroundThread = GetWindowThreadProcessId(foreground, out _);
        var thisThread = GetCurrentThreadId();
        var targetThread = GetWindowThreadProcessId(hwnd, out _);
        AttachThreadInput(foregroundThread, thisThread, true);
        AttachThreadInput(targetThread, thisThread, true);
        var ok = SetForegroundWindow(hwnd);
        AttachThreadInput(targetThread, thisThread, false);
        AttachThreadInput(foregroundThread, thisThread, false);
        return ok;
    }

    private static bool TryButton(string? button, out uint down, out uint up, out string error)
    {
        switch ((button ?? "left").Trim().ToLowerInvariant())
        {
            case "left":
                down = MouseeventfLeftdown;
                up = MouseeventfLeftup;
                error = "";
                return true;
            case "right":
                down = MouseeventfRightdown;
                up = MouseeventfRightup;
                error = "";
                return true;
            case "middle":
                down = MouseeventfMiddledown;
                up = MouseeventfMiddleup;
                error = "";
                return true;
            default:
                down = 0;
                up = 0;
                error = $"unsupported button '{button}' (use left|right|middle)";
                return false;
        }
    }

    private static bool SendPair(uint down, uint up) =>
        SendFlags(down) && SendFlags(up);

    private static bool SendFlags(uint flags)
    {
        var inputs = new[] { Mouse(flags, 0) };
        return SendInput(1, inputs, Marshal.SizeOf<INPUT>()) == 1;
    }

    private static bool SendWheel(uint flags, uint delta)
    {
        var inputs = new[] { Mouse(flags, delta) };
        return SendInput(1, inputs, Marshal.SizeOf<INPUT>()) == 1;
    }

    private static bool SendUnicode(char ch)
    {
        var inputs = new[] { Unicode(ch, false), Unicode(ch, true) };
        return SendInput(2, inputs, Marshal.SizeOf<INPUT>()) == 2;
    }

    private static bool SendVk(ushort vk)
    {
        var inputs = new[] { VKey(vk, false), VKey(vk, true) };
        return SendInput(2, inputs, Marshal.SizeOf<INPUT>()) == 2;
    }

    private static bool TryBuildChord(string key, out INPUT[] inputs, out string error)
    {
        inputs = Array.Empty<INPUT>();
        var parts = key.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            error = "key must be non-empty";
            return false;
        }

        var modifiers = new List<ushort>();
        string? main = null;
        foreach (var part in parts)
        {
            if (TryModifier(part, out var mod))
            {
                modifiers.Add(mod);
                continue;
            }

            if (main is not null)
            {
                error = $"unsupported key chord '{key}' (multiple non-modifier keys)";
                return false;
            }

            main = part;
        }

        if (main is null)
        {
            error = $"unsupported key chord '{key}' (modifier-only)";
            return false;
        }

        if (!TryVirtualKey(main, out var mainVk))
        {
            error = $"unsupported key '{key}'";
            return false;
        }

        var list = new List<INPUT>(modifiers.Count * 2 + 2);
        foreach (var mod in modifiers)
            list.Add(VKey(mod, false));
        list.Add(VKey(mainVk, false));
        list.Add(VKey(mainVk, true));
        for (var i = modifiers.Count - 1; i >= 0; i--)
            list.Add(VKey(modifiers[i], true));
        inputs = list.ToArray();
        error = "";
        return true;
    }

    private static bool TryModifier(string token, out ushort vk)
    {
        vk = token.ToLowerInvariant() switch
        {
            "ctrl" or "control" => 0x11,
            "alt" or "menu" => 0x12,
            "shift" => 0x10,
            "win" or "meta" or "cmd" or "super" => 0x5B,
            _ => 0
        };
        return vk != 0;
    }

    private static bool TryVirtualKey(string key, out ushort vk)
    {
        var token = key.ToLowerInvariant();
        if (token.Length == 1)
        {
            var ch = token[0];
            if (ch is >= 'a' and <= 'z')
            {
                vk = (ushort)char.ToUpperInvariant(ch);
                return true;
            }

            if (ch is >= '0' and <= '9')
            {
                vk = ch;
                return true;
            }
        }

        vk = token switch
        {
            "enter" or "return" => 0x0D,
            "escape" or "esc" => 0x1B,
            "tab" => 0x09,
            "space" => 0x20,
            "backspace" => 0x08,
            "delete" or "del" => 0x2E,
            "up" => 0x26,
            "down" => 0x28,
            "left" => 0x25,
            "right" => 0x27,
            "home" => 0x24,
            "end" => 0x23,
            "pageup" => 0x21,
            "pagedown" => 0x22,
            "f1" => 0x70,
            "f2" => 0x71,
            "f3" => 0x72,
            "f4" => 0x73,
            "f5" => 0x74,
            "f6" => 0x75,
            "f7" => 0x76,
            "f8" => 0x77,
            "f9" => 0x78,
            "f10" => 0x79,
            "f11" => 0x7A,
            "f12" => 0x7B,
            _ => 0
        };
        return vk != 0;
    }

    private static void SaveJpeg(Image image, Stream stream, long quality)
    {
        var codec = ImageCodecInfo.GetImageEncoders().First(item => item.FormatID == ImageFormat.Jpeg.Guid);
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        image.Save(stream, codec, parameters);
    }

    private static INPUT Mouse(uint flags, uint mouseData) => new()
    {
        type = InputMouse,
        U = new InputUnion
        {
            mi = new MOUSEINPUT { dwFlags = flags, mouseData = mouseData }
        }
    };

    private static INPUT Unicode(char ch, bool keyUp) => new()
    {
        type = InputKeyboard,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wScan = ch,
                dwFlags = KeyeventfUnicode | (keyUp ? KeyeventfKeyup : 0)
            }
        }
    };

    private static INPUT VKey(ushort vk, bool keyUp) => new()
    {
        type = InputKeyboard,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                dwFlags = keyUp ? KeyeventfKeyup : 0
            }
        }
    };

    private sealed record WinRow(IntPtr Hwnd, string Title, int X, int Y, int Width, int Height, string Process);

    private const int SwRestore = 9;
    private const int InputMouse = 0;
    private const int InputKeyboard = 1;
    private const uint MouseeventfLeftdown = 0x0002;
    private const uint MouseeventfLeftup = 0x0004;
    private const uint MouseeventfRightdown = 0x0008;
    private const uint MouseeventfRightup = 0x0010;
    private const uint MouseeventfMiddledown = 0x0020;
    private const uint MouseeventfMiddleup = 0x0040;
    private const uint MouseeventfWheel = 0x0800;
    private const uint MouseeventfHwheel = 0x1000;
    private const uint KeyeventfKeyup = 0x0002;
    private const uint KeyeventfUnicode = 0x0004;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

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
}
