namespace SoulCore.Inference.Tools.Desktop;

/// <summary>
/// Pure panic-chord evaluator (Ctrl+Alt+Pause by default). Ignores injected input
/// when the caller passes <paramref name="injected"/> = true.
/// </summary>
public sealed class FailsafeChordDetector
{
    public const int VkPause = 0x13;
    public const int VkControl = 0x11;
    public const int VkLControl = 0xA2;
    public const int VkRControl = 0xA3;
    public const int VkMenu = 0x12;
    public const int VkLMenu = 0xA4;
    public const int VkRMenu = 0xA5;
    public const int VkShift = 0x10;
    public const int VkLShift = 0xA0;
    public const int VkRShift = 0xA1;
    public const int VkLWin = 0x5B;
    public const int VkRWin = 0x5C;

    private readonly object _gate = new();
    private readonly HashSet<int> _down = new();
    private ModifierMask _requiredMods = ModifierMask.Ctrl | ModifierMask.Alt;
    private int _triggerVk = VkPause;
    private bool _firedWhileHeld;

    public event Action? Tripped;

    public ModifierMask RequiredModifiers
    {
        get { lock (_gate) return _requiredMods; }
    }

    public int TriggerVk
    {
        get { lock (_gate) return _triggerVk; }
    }

    /// <summary>
    /// Parse <c>Ctrl+Alt+Pause</c> (modifiers + one non-modifier trigger key).
    /// Empty → Ctrl+Alt+Pause.
    /// </summary>
    public static bool TryParseChord(string? text, out ModifierMask mods, out int triggerVk, out string? error)
    {
        mods = ModifierMask.None;
        triggerVk = 0;
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            mods = ModifierMask.Ctrl | ModifierMask.Alt;
            triggerVk = VkPause;
            return true;
        }

        int? key = null;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)
                || part.Equals("Control", StringComparison.OrdinalIgnoreCase))
                mods |= ModifierMask.Ctrl;
            else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase)
                     || part.Equals("Menu", StringComparison.OrdinalIgnoreCase))
                mods |= ModifierMask.Alt;
            else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                mods |= ModifierMask.Shift;
            else if (part.Equals("Win", StringComparison.OrdinalIgnoreCase)
                     || part.Equals("Windows", StringComparison.OrdinalIgnoreCase))
                mods |= ModifierMask.Win;
            else if (part.Equals("Pause", StringComparison.OrdinalIgnoreCase)
                     || part.Equals("Break", StringComparison.OrdinalIgnoreCase))
            {
                if (key is not null)
                {
                    error = "Chord may include only one non-modifier key.";
                    mods = ModifierMask.None;
                    return false;
                }

                key = VkPause;
            }
            else if (part.Length == 1 && char.IsLetterOrDigit(part[0]))
            {
                if (key is not null)
                {
                    error = "Chord may include only one non-modifier key.";
                    mods = ModifierMask.None;
                    return false;
                }

                key = char.ToUpperInvariant(part[0]);
            }
            else
            {
                error = $"Unsupported hotkey token '{part}'.";
                mods = ModifierMask.None;
                return false;
            }
        }

        if (mods == ModifierMask.None || key is null)
        {
            error = "Hotkey needs modifiers plus a trigger key (e.g. Ctrl+Alt+Pause).";
            mods = ModifierMask.None;
            triggerVk = 0;
            return false;
        }

        triggerVk = key.Value;
        return true;
    }

    public void Configure(string? chord)
    {
        if (!TryParseChord(chord, out var mods, out var vk, out _))
        {
            mods = ModifierMask.Ctrl | ModifierMask.Alt;
            vk = VkPause;
        }

        lock (_gate)
        {
            _requiredMods = mods;
            _triggerVk = vk;
            _firedWhileHeld = false;
        }
    }

    /// <summary>
    /// Apply one LL-keyboard transition. Injected events are ignored.
    /// Returns true when this event newly trips the chord.
    /// </summary>
    public bool ApplyKey(int vkCode, bool keyDown, bool injected)
    {
        if (injected)
            return false;

        Action? raise = null;
        lock (_gate)
        {
            if (keyDown)
                _down.Add(vkCode);
            else
            {
                _down.Remove(vkCode);
                if (vkCode == _triggerVk)
                    _firedWhileHeld = false;
            }

            var held = ReadModifiersUnlocked();
            var modsOk = _requiredMods != ModifierMask.None
                         && (held & _requiredMods) == _requiredMods
                         && (held & ~_requiredMods) == ModifierMask.None;
            var triggerDown = _down.Contains(_triggerVk);

            if (modsOk && triggerDown && keyDown && vkCode == _triggerVk && !_firedWhileHeld)
            {
                _firedWhileHeld = true;
                raise = Tripped;
            }
        }

        if (raise is null)
            return false;

        try { raise.Invoke(); }
        catch { /* sink */ }
        return true;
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

    public static ModifierMask? BitForVk(int vk) => vk switch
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
}
