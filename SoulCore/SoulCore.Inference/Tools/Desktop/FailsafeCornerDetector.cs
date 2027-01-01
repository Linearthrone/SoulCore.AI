namespace SoulCore.Inference.Tools.Desktop;

/// <summary>
/// Virtual-screen-aware corner dwell detector. Ignores injected mouse moves and
/// samples taken while <see cref="HostPointerPark"/> is active.
/// </summary>
public sealed class FailsafeCornerDetector
{
    public const int DefaultCornerSlackPx = 8;

    private readonly object _gate = new();
    private int _dwellMs = 600;
    private int _slackPx = DefaultCornerSlackPx;
    private DateTimeOffset? _enteredAt;
    private Corner? _activeCorner;
    private bool _fired;

    public event Action? Tripped;

    public int DwellMs
    {
        get { lock (_gate) return _dwellMs; }
        set { lock (_gate) _dwellMs = Math.Max(50, value); }
    }

    public int SlackPx
    {
        get { lock (_gate) return _slackPx; }
        set { lock (_gate) _slackPx = Math.Max(1, value); }
    }

    /// <summary>
    /// Feed a cursor sample. Returns true when this sample newly trips.
    /// </summary>
    public bool Observe(
        int x,
        int y,
        int virtualLeft,
        int virtualTop,
        int virtualWidth,
        int virtualHeight,
        DateTimeOffset now,
        bool injected,
        bool hostPointerParkActive)
    {
        if (injected || hostPointerParkActive)
        {
            ResetHold();
            return false;
        }

        if (virtualWidth <= 0 || virtualHeight <= 0)
        {
            ResetHold();
            return false;
        }

        Action? raise = null;
        lock (_gate)
        {
            var corner = ResolveCorner(x, y, virtualLeft, virtualTop, virtualWidth, virtualHeight, _slackPx);
            if (corner is null)
            {
                _enteredAt = null;
                _activeCorner = null;
                _fired = false;
                return false;
            }

            if (_activeCorner != corner)
            {
                _activeCorner = corner;
                _enteredAt = now;
                _fired = false;
                return false;
            }

            if (_fired || _enteredAt is null)
                return false;

            var heldMs = (now - _enteredAt.Value).TotalMilliseconds;
            if (heldMs < _dwellMs)
                return false;

            _fired = true;
            raise = Tripped;
        }

        if (raise is null)
            return false;

        try { raise.Invoke(); }
        catch { /* sink */ }
        return true;
    }

    public void ResetHold()
    {
        lock (_gate)
        {
            _enteredAt = null;
            _activeCorner = null;
            _fired = false;
        }
    }

    public static Corner? ResolveCorner(
        int x,
        int y,
        int virtualLeft,
        int virtualTop,
        int virtualWidth,
        int virtualHeight,
        int slackPx = DefaultCornerSlackPx)
    {
        var right = virtualLeft + virtualWidth - 1;
        var bottom = virtualTop + virtualHeight - 1;
        var nearLeft = x <= virtualLeft + slackPx;
        var nearRight = x >= right - slackPx;
        var nearTop = y <= virtualTop + slackPx;
        var nearBottom = y >= bottom - slackPx;

        if (nearLeft && nearTop) return Corner.TopLeft;
        if (nearRight && nearTop) return Corner.TopRight;
        if (nearLeft && nearBottom) return Corner.BottomLeft;
        if (nearRight && nearBottom) return Corner.BottomRight;
        return null;
    }

    public enum Corner
    {
        TopLeft,
        TopRight,
        BottomLeft,
        BottomRight,
    }
}
