using System.Text.Json;

namespace SoulCore.Inference.Tools.Desktop;

/// <summary>
/// Process + disk sticky failsafe flag under %LOCALAPPDATA%/SoulCore/failsafe.state.json.
/// </summary>
public sealed class FailsafeState : IFailsafeState
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly object _gate = new();
    private readonly string _path;
    private bool _tripped;
    private string? _reason;
    private DateTimeOffset? _trippedAtUtc;
    private bool _promptPending;

    public FailsafeState(string? storePath = null)
    {
        _path = string.IsNullOrWhiteSpace(storePath)
            ? DefaultStorePath()
            : storePath;
        LoadUnlocked();
    }

    public bool IsTripped
    {
        get { lock (_gate) return _tripped; }
    }

    public string? Reason
    {
        get { lock (_gate) return _reason; }
    }

    public DateTimeOffset? TrippedAtUtc
    {
        get { lock (_gate) return _trippedAtUtc; }
    }

    public bool Trip(string reason)
    {
        var cleaned = string.IsNullOrWhiteSpace(reason) ? "failsafe" : reason.Trim();
        lock (_gate)
        {
            if (_tripped)
                return false;

            _tripped = true;
            _reason = cleaned;
            _trippedAtUtc = DateTimeOffset.UtcNow;
            _promptPending = true;
            PersistUnlocked();
            return true;
        }
    }

    public bool Reset()
    {
        lock (_gate)
        {
            if (!_tripped)
                return false;

            _tripped = false;
            _reason = null;
            _trippedAtUtc = null;
            _promptPending = false;
            PersistUnlocked();
            return true;
        }
    }

    public string? ConsumePromptNotice()
    {
        lock (_gate)
        {
            if (!_promptPending || !_tripped)
                return null;

            _promptPending = false;
            PersistUnlocked();
            var reason = _reason ?? "failsafe";
            var at = _trippedAtUtc?.ToString("u") ?? "just now";
            return
                "[Failsafe]\n" +
                "Kayleigh stopped you with the desktop-control failsafe (" + reason + " at " + at + "). " +
                "Computer control is OFF until she re-enables it. Acknowledge briefly — do not retry desktop_* / browser_* control tools.";
        }
    }

    public static string DefaultStorePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SoulCore",
            "failsafe.state.json");

    private void LoadUnlocked()
    {
        try
        {
            if (!File.Exists(_path))
                return;

            var json = File.ReadAllText(_path);
            var dto = JsonSerializer.Deserialize<PersistDto>(json, JsonOptions);
            if (dto is null || !dto.Tripped)
                return;

            _tripped = true;
            _reason = string.IsNullOrWhiteSpace(dto.Reason) ? "failsafe" : dto.Reason.Trim();
            _trippedAtUtc = dto.TrippedAtUtc ?? DateTimeOffset.UtcNow;
            _promptPending = dto.PromptPending;
        }
        catch
        {
            // Corrupt file → start clear; next trip rewrites.
        }
    }

    private void PersistUnlocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var dto = new PersistDto
            {
                Tripped = _tripped,
                Reason = _reason,
                TrippedAtUtc = _trippedAtUtc,
                PromptPending = _promptPending,
            };
            File.WriteAllText(_path, JsonSerializer.Serialize(dto, JsonOptions));
        }
        catch
        {
            // Disk failure must not block the in-memory trip.
        }
    }

    private sealed class PersistDto
    {
        public bool Tripped { get; set; }
        public string? Reason { get; set; }
        public DateTimeOffset? TrippedAtUtc { get; set; }
        public bool PromptPending { get; set; }
    }
}
