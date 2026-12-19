using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace House.ChatDesktop.Services;

/// <summary>
/// Injects operator pointer and keyboard events into KsDevice through
/// VirtualBox COM. The reparented VirtualBox window receives Win32 input and
/// does not forward it into the guest; <c>IMouse.putMouseEventAbsolute</c> and
/// <c>IKeyboard.putScancodes</c> do. Moves, presses, and releases are mirrored
/// where the Windows cursor already is — this path does not call
/// <c>SetCursorPos</c>. A wheel is one <c>putMouseEventAbsolute</c> at the real
/// point with <c>dz</c> set to the notch count and no button down. The shared
/// console lock stays open across gestures. Locking and unlocking on every
/// click made VirtualBox strobe Num Lock and Scroll Lock and dropped the
/// button event before the guest saw it. The keyboard interface is touched
/// only when a key is sent. A failed call drops the lock so the next gesture
/// can reopen it, and is not retried.
/// </summary>
public static class VictoriaVmPointer
{
    private static readonly object Gate = new();
    private static readonly List<WorkItem> Pending = new();
    private static readonly AutoResetEvent Signal = new(false);
    private static Thread? _thread;
    private static string _vmName = LocalStackControl.SandboxVmName;
    private static int _guestWidth;
    private static int _guestHeight;
    private static bool _stop;
    private static string? _lastFault;
    private static int? _lockedSessionPid;
    private static long _lastConsoleCheckTicks;
    private static nint _embedHwnd;

    public static event Action<string>? Faulted;

    /// <summary>Fired after a successful Absolute / key delivery clears the last fault.</summary>
    public static event Action? FaultCleared;

    /// <summary>
    /// Embed parent (the window whose client pixels the overlay reports). Used to find
    /// the 1:1 picture child. Does not park the cursor.
    /// </summary>
    public static void NoteHostWindow(nint hwnd)
    {
        lock (Gate)
            _embedHwnd = hwnd;
    }

    /// <summary>Picture rect in embed-client pixels, or null when the 1:1 child is not there.</summary>
    public static VictoriaBrowserCoordMap.EmbedViewport? TryMeasureEmbedViewport(int guestWidth, int guestHeight)
    {
        nint hwnd;
        lock (Gate)
            hwnd = _embedHwnd;
        return VictoriaVmViewport.Measure(hwnd, guestWidth, guestHeight);
    }

    /// <summary>
    /// Last known guest framebuffer size (hub / screenshot seed). Display COM may override.
    /// </summary>
    public static void NoteGuestFrame(int width, int height)
    {
        if (width <= 0 || height <= 0)
            return;
        lock (Gate)
        {
            _guestWidth = width;
            _guestHeight = height;
        }
    }

    /// <summary>
    /// Cached guest framebuffer from the last successful display read or <see cref="NoteGuestFrame"/>.
    /// </summary>
    public static bool TryGetCachedGuestFrame(out int width, out int height)
    {
        lock (Gate)
        {
            width = _guestWidth;
            height = _guestHeight;
            return width > 0 && height > 0;
        }
    }

    /// <summary>
    /// Map Her-screen HWND client pixels → guest Absolute. Display size is read from
    /// VirtualBox COM on the inject thread (never treat the slot size as the FB).
    /// </summary>
    public static void PostFromSurface(
        int surfaceX,
        int surfaceY,
        int surfaceWidth,
        int surfaceHeight,
        int buttons,
        int wheelNotches)
    {
        if (!OperatingSystem.IsWindows())
            return;
        if (surfaceWidth <= 1 || surfaceHeight <= 1)
            return;
        if (surfaceX < 0 || surfaceY < 0)
            return;

        if (wheelNotches != 0)
        {
            Enqueue(new SurfaceWheelWork(surfaceX, surfaceY, surfaceWidth, surfaceHeight, wheelNotches));
            return;
        }

        Enqueue(new SurfacePointerWork(surfaceX, surfaceY, surfaceWidth, surfaceHeight, buttons));
    }

    public static void EnsureStarted(string vmName)
    {
        if (!OperatingSystem.IsWindows())
            return;
        lock (Gate)
        {
            _vmName = string.IsNullOrWhiteSpace(vmName)
                ? LocalStackControl.SandboxVmName
                : vmName.Trim();
            _stop = false;
            if (_thread is { IsAlive: true })
                return;
            _thread = new Thread(ThreadMain)
            {
                IsBackground = true,
                Name = "VictoriaVmPointer"
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }
    }

    public static void Stop()
    {
        Thread? thread;
        lock (Gate)
        {
            _stop = true;
            Pending.Clear();
            thread = _thread;
            _thread = null;
        }

        Signal.Set();
        if (thread is { IsAlive: true })
            thread.Join(TimeSpan.FromSeconds(2));
    }

    public static void Post(int guestX, int guestY, int buttons, int wheelNotches)
    {
        if (!OperatingSystem.IsWindows())
            return;
        if (guestX < 0 || guestY < 0)
            return;

        if (wheelNotches != 0)
        {
            Enqueue(new WheelKeyWork(guestX, guestY, wheelNotches));
            return;
        }

        Enqueue(new PointerWork(guestX, guestY, buttons));
    }

    public static void PostKeys(ReadOnlySpan<byte> scancodes)
    {
        if (!OperatingSystem.IsWindows() || scancodes.IsEmpty)
            return;

        Enqueue(new KeyWork(scancodes.ToArray()));
    }

    private static void Enqueue(WorkItem item)
    {
        lock (Gate)
        {
            if (item is SurfacePointerWork next
                && Pending.Count > 0
                && Pending[^1] is SurfacePointerWork prev
                && prev.Buttons == next.Buttons)
            {
                Pending[^1] = next;
            }
            else
            {
                Pending.Add(item);
            }

            while (Pending.Count > 32)
            {
                var drop = Pending.FindIndex(work =>
                    work is SurfacePointerWork { Buttons: 0 } or PointerWork { Buttons: 0 });
                Pending.RemoveAt(drop >= 0 ? drop : 0);
            }
        }

        Signal.Set();
    }

    [SupportedOSPlatform("windows")]
    private static void ThreadMain()
    {
        dynamic? vbox = null;
        dynamic? session = null;
        dynamic? mouse = null;
        dynamic? keyboard = null;
        try
        {
            while (true)
            {
                WorkItem? cmd = null;
                lock (Gate)
                {
                    if (_stop && Pending.Count == 0)
                        break;
                    if (Pending.Count > 0)
                    {
                        cmd = Pending[0];
                        Pending.RemoveAt(0);
                    }
                }

                if (cmd is null)
                {
                    Signal.WaitOne(200);
                    continue;
                }

                if (cmd is KeyWork keys)
                {
                    try
                    {
                        EnsureLiveConsole(ref vbox, ref session, ref mouse, ref keyboard);
                        if (session is null || !EnsureKeyboard(session, ref keyboard) || keyboard is null)
                            continue;
                        SendScancodes(keyboard, keys.Codes);
                        _lastFault = null;
                    }
                    catch (Exception ex)
                    {
                        ReportFault($"VM key failed: {ex.Message}");
                        DropConsole(ref vbox, ref session, ref mouse, ref keyboard);
                    }

                    continue;
                }

                if (cmd is WheelKeyWork wheel)
                {
                    DeliverWheel(ref vbox, ref session, ref mouse, ref keyboard, wheel);
                    continue;
                }

                if (cmd is SurfaceWheelWork surfaceWheel)
                {
                    DeliverSurfaceWheel(ref vbox, ref session, ref mouse, ref keyboard, surfaceWheel);
                    continue;
                }

                if (cmd is SurfacePointerWork surfacePointer)
                {
                    DeliverSurfacePointer(ref vbox, ref session, ref mouse, ref keyboard, surfacePointer);
                    continue;
                }

                if (cmd is PointerWork pointer)
                    DeliverPointer(ref vbox, ref session, ref mouse, ref keyboard, pointer);
            }
        }
        finally
        {
            DropConsole(ref vbox, ref session, ref mouse, ref keyboard);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void DeliverPointer(
        ref dynamic? vbox,
        ref dynamic? session,
        ref dynamic? mouse,
        ref dynamic? keyboard,
        PointerWork pointer)
    {
        var deliveryLogged = false;
        try
        {
            EnsureLiveConsole(ref vbox, ref session, ref mouse, ref keyboard);
            if (mouse is null)
            {
                PresenceStartupLog.Write(
                    VictoriaVmPointerPlan.FormatClickFailedBeforeInjectLine(
                        pointer.Buttons, "VirtualBox console has no mouse."));
                deliveryLogged = true;
                throw new InvalidOperationException("VirtualBox console has no mouse.");
            }

            InjectPointer(mouse, pointer.X, pointer.Y, pointer.Buttons, out deliveryLogged);
            ClearFault();
        }
        catch (Exception ex)
        {
            if (!deliveryLogged)
            {
                PresenceStartupLog.Write(
                    VictoriaVmPointerPlan.FormatClickDeliveryLine(
                        pointer.X, pointer.Y, pointer.Buttons,
                        sent: false, comError: FaultText(ex)));
            }

            ReportFault(VictoriaVmPointerPlan.FormatOperatorClickFault(FaultText(ex)));
            DropConsole(ref vbox, ref session, ref mouse, ref keyboard);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void DeliverSurfacePointer(
        ref dynamic? vbox,
        ref dynamic? session,
        ref dynamic? mouse,
        ref dynamic? keyboard,
        SurfacePointerWork surface)
    {
        var deliveryLogged = false;
        try
        {
            EnsureLiveConsole(ref vbox, ref session, ref mouse, ref keyboard);
            if (mouse is null || session is null)
            {
                PresenceStartupLog.Write(
                    VictoriaVmPointerPlan.FormatClickFailedBeforeInjectLine(
                        surface.Buttons, "VirtualBox console has no mouse."));
                deliveryLogged = true;
                throw new InvalidOperationException("VirtualBox console has no mouse.");
            }

            // Box the COM session so MapSurfaceFromSession is a static call.
            // A dynamic argument makes the nullable point come back as ValueTuple,
            // and .Value throws before PutMouseEventAbsolute.
            object? sessionObject = session;
            (int X, int Y)? mapped = MapSurfaceFromSession(
                sessionObject, surface.X, surface.Y, surface.Width, surface.Height);
            if (mapped is null)
            {
                PresenceStartupLog.Write(
                    VictoriaVmPointerPlan.FormatClickDroppedLine(
                        surface.X, surface.Y, surface.Width, surface.Height));
                deliveryLogged = true;
                ReportFault(VictoriaVmPointerPlan.FormatOperatorClickFault(
                    "surface point unmapped to guest framebuffer."));
                return;
            }

            InjectPointer(mouse, mapped.Value.X, mapped.Value.Y, surface.Buttons, out deliveryLogged);
            ClearFault();
        }
        catch (Exception ex)
        {
            if (!deliveryLogged)
            {
                PresenceStartupLog.Write(
                    VictoriaVmPointerPlan.IsNullablePointBinderFailure(ex)
                        ? VictoriaVmPointerPlan.FormatMappingResultNotNullablePoint(surface.Buttons)
                        : VictoriaVmPointerPlan.FormatClickFailedBeforeInjectLine(surface.Buttons, FaultText(ex)));
            }

            ReportFault(VictoriaVmPointerPlan.FormatOperatorClickFault(
                VictoriaVmPointerPlan.IsNullablePointBinderFailure(ex)
                    ? "mapping result was not a nullable point"
                    : FaultText(ex)));
            DropConsole(ref vbox, ref session, ref mouse, ref keyboard);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void DeliverSurfaceWheel(
        ref dynamic? vbox,
        ref dynamic? session,
        ref dynamic? mouse,
        ref dynamic? keyboard,
        SurfaceWheelWork surface)
    {
        try
        {
            EnsureLiveConsole(ref vbox, ref session, ref mouse, ref keyboard);
            if (mouse is null || session is null)
                throw new InvalidOperationException("VirtualBox console has no mouse.");

            object? sessionObject = session;
            (int X, int Y)? mapped = MapSurfaceFromSession(
                sessionObject, surface.X, surface.Y, surface.Width, surface.Height);
            if (mapped is null)
            {
                PresenceStartupLog.Write(
                    VictoriaVmPointerPlan.FormatWheelStartupLine(surface.Notches, null, null));
                return;
            }

            var steps = VictoriaVmPointerPlan.WheelSteps(mapped.Value.X, mapped.Value.Y, surface.Notches);
            for (var i = 0; i < steps.Length; i++)
            {
                var step = steps[i];
                mouse.PutMouseEventAbsolute(step.X, step.Y, step.Dz, step.Dw, step.Buttons);
                if (i == 0)
                    Thread.Sleep(30);
            }

            PresenceStartupLog.Write(
                VictoriaVmPointerPlan.FormatWheelDeliveryLine(
                    surface.Notches,
                    mapped.Value.X,
                    mapped.Value.Y,
                    sent: true,
                    comError: null));
            _lastFault = null;
        }
        catch (Exception ex)
        {
            if (VictoriaVmPointerPlan.IsNullablePointBinderFailure(ex))
            {
                ReportFault("VM wheel failed: mapping result was not a nullable point");
                PresenceStartupLog.Write(
                    VictoriaVmPointerPlan.FormatWheelMappingResultNotNullablePoint(surface.Notches));
            }
            else
            {
                ReportFault($"VM wheel failed: {FaultText(ex)}");
                PresenceStartupLog.Write(
                    VictoriaVmPointerPlan.FormatWheelDeliveryLine(
                        surface.Notches, surface.X, surface.Y, sent: false, comError: ex.Message));
            }

            DropConsole(ref vbox, ref session, ref mouse, ref keyboard);
        }
    }

    /// <summary>
    /// Dynamic stays inside this method. Callers pass <see cref="object"/> and
    /// receive <c>int?</c> width and height, so the mapper call is not dynamically bound.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static (int? Width, int? Height) ReadSessionDisplaySize(object? session)
    {
        if (session is null)
            return (null, null);

        try
        {
            dynamic dyn = session;
            dynamic console = dyn.Console;
            (int Width, int Height)? size = TryReadDisplaySize(console);
            if (size is not { } display)
                return (null, null);

            NoteGuestFrame(display.Width, display.Height);
            return (display.Width, display.Height);
        }
        catch
        {
            // Hub / default seed below.
            return (null, null);
        }
    }

    /// <summary>
    /// Maps a Her-screen point. <paramref name="session"/> is <see cref="object"/>
    /// so this return stays <c>(int, int)?</c>. Do not pass <c>dynamic</c> here.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static (int X, int Y)? MapSurfaceFromSession(
        object? session,
        int surfaceX,
        int surfaceY,
        int surfaceW,
        int surfaceH,
        VictoriaBrowserCoordMap.EmbedViewport? viewport = null)
    {
        int hubW;
        int hubH;
        lock (Gate)
        {
            hubW = _guestWidth;
            hubH = _guestHeight;
        }

        var display = ReadSessionDisplaySize(session);
        return MapSurfaceToGuest(
            display.Width,
            display.Height,
            hubW,
            hubH,
            surfaceX,
            surfaceY,
            surfaceW,
            surfaceH,
            viewport);
    }

    /// <summary>
    /// Embed client pixel → guest framebuffer. The picture is the 1:1 VirtualBox child,
    /// not a stretch of the whole slot. <paramref name="viewport"/> is for tests; live
    /// clicks measure it from <see cref="NoteHostWindow"/>.
    /// </summary>
    internal static (int X, int Y)? MapSurfaceToGuest(
        int? displayWidth,
        int? displayHeight,
        int hubWidth,
        int hubHeight,
        int surfaceX,
        int surfaceY,
        int surfaceW,
        int surfaceH,
        VictoriaBrowserCoordMap.EmbedViewport? viewport = null)
    {
        var fb = VictoriaBrowserCoordMap.ResolveGuestFramebuffer(
            hubWidth, hubHeight, displayWidth, displayHeight, surfaceW, surfaceH);
        var view = viewport ?? TryMeasureEmbedViewport(fb.Width, fb.Height);
        if (view is null)
            return null;

        var inject = VictoriaBrowserCoordMap.MapViewportToInject(
            surfaceX, surfaceY, view.Value, fb.Width, fb.Height);
        if (inject is null)
            return null;

        PresenceStartupLog.Write(
            $"her-screen click map surface={surfaceW}x{surfaceH} pt={surfaceX},{surfaceY} " +
            $"viewport={view.Value.Left},{view.Value.Top} {view.Value.Width}x{view.Value.Height} " +
            $"guest={fb.Width}x{fb.Height} guest0={inject.Value.GuestX},{inject.Value.GuestY} " +
            $"abs={inject.Value.AbsX},{inject.Value.AbsY}" +
            (displayWidth is > 0 ? " display=ok" : " display=fallback"));
        return (inject.Value.GuestX, inject.Value.GuestY);
    }

    [SupportedOSPlatform("windows")]
    private static (int Width, int Height)? TryReadDisplaySize(dynamic console)
    {
        try
        {
            dynamic display = console.Display;
            if (display is null)
                return null;

            // VBox 7+: getScreenResolution(..., out GuestMonitorStatus). Older: 6 args.
            var size = TryInvokeScreenResolution(display, includeMonitorStatus: true)
                       ?? TryInvokeScreenResolution(display, includeMonitorStatus: false);
            if (size is not null)
                return size;
        }
        catch
        {
            // Caller falls back to surface / hub size.
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static (int Width, int Height)? TryInvokeScreenResolution(
        dynamic display, bool includeMonitorStatus)
    {
        try
        {
            // screenId, w, h, bpp, xOrigin, yOrigin [, guestMonitorStatus]
            var args = includeMonitorStatus
                ? new object[] { 0, 0u, 0u, 0u, 0, 0, 0 }
                : new object[] { 0, 0u, 0u, 0u, 0, 0 };
            var modifiers = new ParameterModifier(args.Length);
            for (var i = 1; i < args.Length; i++)
                modifiers[i] = true;

            display.GetType().InvokeMember(
                "GetScreenResolution",
                BindingFlags.InvokeMethod,
                binder: null,
                target: display,
                args: args,
                modifiers: new[] { modifiers },
                culture: CultureInfo.InvariantCulture,
                namedParameters: null);

            var w = Convert.ToInt32(args[1], CultureInfo.InvariantCulture);
            var h = Convert.ToInt32(args[2], CultureInfo.InvariantCulture);
            if (w > 0 && h > 0)
                return (w, h);
        }
        catch
        {
            // Try the other arity.
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static void InjectPointer(
        dynamic mouse, int guestX, int guestY, int buttons, out bool deliveryLogged)
    {
        deliveryLogged = false;
        var (ax, ay) = VictoriaVmPointerPlan.ToAbsolute(guestX, guestY);
        try
        {
            // One sample at the operator's real point. Do not move the Windows cursor
            // and do not synthesize a click burst that disagrees with the host button.
            mouse.PutMouseEventAbsolute(ax, ay, 0, 0, buttons);
            if (buttons != 0)
            {
                PresenceStartupLog.Write(
                    VictoriaVmPointerPlan.FormatClickDeliveryLine(
                        guestX, guestY, buttons, sent: true, comError: null));
                deliveryLogged = true;
            }
        }
        catch (Exception ex)
        {
            var message = FaultText(ex);
            PresenceStartupLog.Write(
                VictoriaVmPointerPlan.FormatClickDeliveryLine(
                    guestX, guestY, buttons, sent: false, comError: message));
            deliveryLogged = true;
            throw new InvalidOperationException(message, ex);
        }
    }

    /// <summary>
    /// One move to the real point, then one wheel event there. No button.
    /// The console is released when this returns. A failure is not retried.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void DeliverWheel(
        ref dynamic? vbox,
        ref dynamic? session,
        ref dynamic? mouse,
        ref dynamic? keyboard,
        WheelKeyWork wheel)
    {
        try
        {
            EnsureLiveConsole(ref vbox, ref session, ref mouse, ref keyboard);
            if (mouse is null)
                throw new InvalidOperationException("VirtualBox console has no mouse.");

            var steps = VictoriaVmPointerPlan.WheelSteps(wheel.X, wheel.Y, wheel.Notches);
            for (var i = 0; i < steps.Length; i++)
            {
                var step = steps[i];
                mouse.PutMouseEventAbsolute(step.X, step.Y, step.Dz, step.Dw, step.Buttons);
                if (i == 0)
                    Thread.Sleep(30);
            }

            PresenceStartupLog.Write(
                VictoriaVmPointerPlan.FormatWheelDeliveryLine(
                    wheel.Notches,
                    wheel.X,
                    wheel.Y,
                    sent: true,
                    comError: null));
            _lastFault = null;
        }
        catch (Exception ex)
        {
            ReportFault($"VM wheel failed: {FaultText(ex)}");
            PresenceStartupLog.Write(
                VictoriaVmPointerPlan.FormatWheelDeliveryLine(
                    wheel.Notches,
                    wheel.X,
                    wheel.Y,
                    sent: false,
                    comError: ex.Message));
            DropConsole(ref vbox, ref session, ref mouse, ref keyboard);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void EnsureLiveConsole(
        ref dynamic? vbox, ref dynamic? session, ref dynamic? mouse, ref dynamic? keyboard)
    {
        if (session is not null && mouse is not null)
        {
            var now = Environment.TickCount64;
            if (now - _lastConsoleCheckTicks < 500)
                return;

            _lastConsoleCheckTicks = now;
            var view = ReadLockView(session);
            if (!VictoriaVmPointerPlan.NeedsConsoleReconnect(
                    view.MachineState,
                    view.SessionLocked,
                    view.ConsolePresent,
                    view.MousePresent,
                    _lockedSessionPid,
                    view.SessionPid))
            {
                if (view.Mouse is not null)
                    mouse = view.Mouse;
                if (view.Keyboard is not null)
                    keyboard = view.Keyboard;
                if (_lockedSessionPid is null && view.SessionPid is > 0)
                    _lockedSessionPid = view.SessionPid;
                return;
            }
        }

        DropConsole(ref vbox, ref session, ref mouse, ref keyboard);
        TryOpenConsole(ref vbox, ref session, ref mouse, ref keyboard);
    }

    [SupportedOSPlatform("windows")]
    private static bool EnsureKeyboard(dynamic session, ref dynamic? keyboard)
    {
        if (keyboard is not null)
            return true;

        try
        {
            dynamic console = session.Console;
            keyboard = console.Keyboard;
            return keyboard is not null;
        }
        catch (Exception ex)
        {
            keyboard = null;
            ReportFault($"VM key failed: {FaultText(ex)}");
            return false;
        }
    }

    private static bool _ledSyncDisabled;

    /// <summary>
    /// VirtualBox's default HID LED sync presses Num Lock and Scroll Lock on the
    /// host whenever the VM window takes keyboard focus. Turn that off once.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void DisableHostLedSync(dynamic vbox)
    {
        if (_ledSyncDisabled)
            return;

        try
        {
            vbox.SetExtraData("GUI/HidLedsSync", "0");
            _ledSyncDisabled = true;
        }
        catch
        {
            // The click path still works if the GUI keeps its LED sync.
        }
    }

    private static void SendScancodes(dynamic keyboard, byte[] codes)
    {
        foreach (var code in codes)
            keyboard.PutScancode((int)code);
    }

    [SupportedOSPlatform("windows")]
    private static void TryOpenConsole(
        ref dynamic? vbox, ref dynamic? session, ref dynamic? mouse, ref dynamic? keyboard)
    {
        var vboxType = Type.GetTypeFromProgID("VirtualBox.VirtualBox");
        var sessionType = Type.GetTypeFromProgID("VirtualBox.Session");
        if (vboxType is null || sessionType is null)
        {
            ReportFault("VM input failed: VirtualBox COM is not registered.");
            return;
        }

        vbox = Activator.CreateInstance(vboxType);
        session = Activator.CreateInstance(sessionType);
        if (vbox is null || session is null)
        {
            ReportFault("VM input failed: could not create the VirtualBox session.");
            DropConsole(ref vbox, ref session, ref mouse, ref keyboard);
            return;
        }

        try
        {
            dynamic machine = vbox.FindMachine(_vmName);
            machine.LockMachine(session, VictoriaVmPointerPlan.LockTypeShared);
            dynamic console = session.Console
                ?? throw new InvalidOperationException("VirtualBox session has no console.");
            mouse = console.Mouse
                ?? throw new InvalidOperationException("VirtualBox console has no mouse.");
            // Do not touch console.Keyboard here. Opening it on a click makes
            // VirtualBox strobe Num Lock and Scroll Lock on the host keyboard.
            keyboard = null;
            _lockedSessionPid = TryReadSessionPid(machine);
            DisableHostLedSync(vbox);
        }
        catch (Exception ex)
        {
            var message = FaultText(ex);
            DropConsole(ref vbox, ref session, ref mouse, ref keyboard);
            throw new InvalidOperationException(message, ex);
        }
    }

    private struct LockView
    {
        public int? MachineState;
        public bool SessionLocked;
        public bool ConsolePresent;
        public bool MousePresent;
        public int? SessionPid;
        public dynamic? Mouse;
        public dynamic? Keyboard;
    }

    [SupportedOSPlatform("windows")]
    private static LockView ReadLockView(dynamic session)
    {
        var view = new LockView
        {
            SessionLocked = TryReadSessionState(session) == VictoriaVmPointerPlan.SessionStateLocked
        };

        try
        {
            dynamic machine = session.Machine;
            if (machine is not null)
            {
                view.MachineState = TryReadMachineState(machine);
                view.SessionPid = TryReadSessionPid(machine);
            }
        }
        catch
        {
            view.MachineState = null;
            view.SessionPid = null;
        }

        if (!view.SessionLocked)
            return view;

        try
        {
            dynamic console = session.Console;
            if (console is null)
                return view;

            view.ConsolePresent = true;
            try
            {
                dynamic liveMouse = console.Mouse;
                if (liveMouse is not null)
                {
                    view.Mouse = liveMouse;
                    view.MousePresent = true;
                }
            }
            catch
            {
                view.Mouse = null;
                view.MousePresent = false;
            }
        }
        catch
        {
            view.ConsolePresent = false;
            view.MousePresent = false;
            view.Mouse = null;
            view.Keyboard = null;
        }

        return view;
    }

    private static int? TryReadSessionState(dynamic session)
    {
        try
        {
            object raw = session.State;
            return ReadComInt(raw);
        }
        catch
        {
            try
            {
                object raw = session.state;
                return ReadComInt(raw);
            }
            catch
            {
                return null;
            }
        }
    }

    private static int? TryReadMachineState(dynamic machine)
    {
        try
        {
            object raw = machine.State;
            return ReadComInt(raw);
        }
        catch
        {
            try
            {
                object raw = machine.state;
                return ReadComInt(raw);
            }
            catch
            {
                return null;
            }
        }
    }

    private static int? TryReadSessionPid(dynamic machine)
    {
        try
        {
            object raw = machine.SessionPID;
            return ReadComInt(raw);
        }
        catch
        {
            try
            {
                object raw = machine.sessionPID;
                return ReadComInt(raw);
            }
            catch
            {
                return null;
            }
        }
    }

    private static int? ReadComInt(object? value)
    {
        if (value is null)
            return null;
        try
        {
            return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch
        {
            string? text;
            try
            {
                text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(text))
                return null;
            if (int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                return parsed;
            if (string.Equals(text, "Running", StringComparison.OrdinalIgnoreCase))
                return VictoriaVmPointerPlan.MachineStateRunning;
            if (string.Equals(text, "Locked", StringComparison.OrdinalIgnoreCase))
                return VictoriaVmPointerPlan.SessionStateLocked;
            return null;
        }
    }

    private static void DropConsole(
        ref dynamic? vbox, ref dynamic? session, ref dynamic? mouse, ref dynamic? keyboard)
    {
        _lockedSessionPid = null;
        _lastConsoleCheckTicks = 0;
        mouse = null;
        keyboard = null;
        Release(ref session, ref vbox);
    }

    private static void Release(ref dynamic? session, ref dynamic? vbox)
    {
        if (session is not null)
        {
            try { session.UnlockMachine(); }
            catch { /* already unlocked */ }

            try { Marshal.FinalReleaseComObject(session); }
            catch { /* ignore */ }
            session = null;
        }

        if (vbox is not null)
        {
            try { Marshal.FinalReleaseComObject(vbox); }
            catch { /* ignore */ }
            vbox = null;
        }
    }

    private static string FaultText(Exception ex)
    {
        int? hr = ex is COMException com ? com.HResult : null;
        return VictoriaVmPointerPlan.DescribeConsoleFailure(ex.Message, hr);
    }

    private static void ReportFault(string message)
    {
        if (string.Equals(_lastFault, message, StringComparison.Ordinal))
            return;
        _lastFault = message;
        PresenceStartupLog.Write(message);
        try { Faulted?.Invoke(message); }
        catch { /* UI hook must not kill the STA thread */ }
    }

    private static void ClearFault()
    {
        if (_lastFault is null)
            return;
        _lastFault = null;
        try { FaultCleared?.Invoke(); }
        catch { /* UI hook must not kill the STA thread */ }
    }

    private abstract record WorkItem;

    private sealed record PointerWork(int X, int Y, int Buttons) : WorkItem;

    private sealed record SurfacePointerWork(int X, int Y, int Width, int Height, int Buttons) : WorkItem;

    private sealed record SurfaceWheelWork(int X, int Y, int Width, int Height, int Notches) : WorkItem;

    private sealed record KeyWork(byte[] Codes) : WorkItem;

    private sealed record WheelKeyWork(int X, int Y, int Notches) : WorkItem;

}
