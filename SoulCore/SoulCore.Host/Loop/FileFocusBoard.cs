using System.Text.Json;
using SoulCore.Core;

namespace SoulCore.Host.Loop;

/// <summary>
/// Persists <see cref="FocusBoard"/> beside the other SoulCore state files
/// so a restart does not drop the live threads.
/// </summary>
public sealed class FileFocusBoard : IFocusBoard
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _path;
    private readonly object _gate = new();
    private readonly FocusBoard _board = new();

    public FileFocusBoard(string? path = null)
    {
        _path = string.IsNullOrWhiteSpace(path)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SoulCore",
                "focus-points.json")
            : path;
        Load();
    }

    public bool HasPoints
    {
        get
        {
            lock (_gate)
                return _board.HasPoints;
        }
    }

    public void Note(string? userText, string? reply, DateTimeOffset utc)
    {
        lock (_gate)
        {
            _board.Note(userText, reply, utc);
            Save();
        }
    }

    public void NoteEpisode(string? episode, DateTimeOffset utc)
    {
        lock (_gate)
        {
            _board.NoteEpisode(episode, utc);
            Save();
        }
    }

    public string Render(DateTimeOffset utc)
    {
        lock (_gate)
        {
            var text = _board.Render(utc);
            Save();
            return text;
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path))
                return;
            var dto = JsonSerializer.Deserialize<Saved>(File.ReadAllText(_path), Json);
            if (dto?.Points is null)
                return;
            _board.ReplaceAll(dto.Points.Select(p => new FocusPoint
            {
                Hold = string.Equals(p.Hold, "brief", StringComparison.OrdinalIgnoreCase)
                    ? FocusHold.Brief
                    : FocusHold.Standing,
                What = p.What ?? "",
                Now = p.Now ?? "",
                TouchedAt = p.TouchedAt
            }));
        }
        catch
        {
            // A bad file must not block chat. The next note rewrites it.
        }
    }

    private void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var dto = new Saved
            {
                Points = _board.Points.Select(p => new SavedPoint
                {
                    Hold = p.Hold == FocusHold.Brief ? "brief" : "standing",
                    What = p.What,
                    Now = p.Now,
                    TouchedAt = p.TouchedAt
                }).ToList()
            };
            File.WriteAllText(_path, JsonSerializer.Serialize(dto, Json));
        }
        catch
        {
            // Chat still has the in-memory board for this process.
        }
    }

    private sealed class Saved
    {
        public List<SavedPoint>? Points { get; set; }
    }

    private sealed class SavedPoint
    {
        public string? Hold { get; set; }
        public string? What { get; set; }
        public string? Now { get; set; }
        public DateTimeOffset TouchedAt { get; set; }
    }
}

public interface IFocusBoard
{
    bool HasPoints { get; }
    void Note(string? userText, string? reply, DateTimeOffset utc);
    void NoteEpisode(string? episode, DateTimeOffset utc);
    string Render(DateTimeOffset utc);
}
