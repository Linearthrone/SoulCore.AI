using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace House.ChatDesktop.Services;

public sealed class ProjectBookRow
{
    public long Id { get; init; }
    public string Title { get; init; } = "";
    public string Summary { get; init; } = "";
    public int EntryCount { get; init; }

    public string Line =>
        EntryCount == 1
            ? $"{Title} — 1 entry"
            : $"{Title} — {EntryCount} entries";
}

public sealed class ProjectEntryRow
{
    public long Id { get; init; }
    public string TaskLabel { get; init; } = "";
    public string Body { get; init; } = "";
    public string Tools { get; init; } = "";
    public string CreatedAt { get; init; } = "";

    public string When =>
        string.IsNullOrWhiteSpace(CreatedAt) ? "" : CreatedAt;

    public string Line
    {
        get
        {
            var label = string.IsNullOrWhiteSpace(TaskLabel) ? "" : TaskLabel + " — ";
            var preview = Body.Replace('\n', ' ').Trim();
            if (preview.Length > 90)
                preview = preview[..90].TrimEnd() + "…";
            return label + preview;
        }
    }
}

public sealed record ProjectBooksFetch(IReadOnlyList<ProjectBookRow> Books, string? Problem);
public sealed record ProjectEntriesFetch(IReadOnlyList<ProjectEntryRow> Entries, string? Problem, string? BookTitle);

/// <summary>Presence client for project books. Not journals, not research.</summary>
public sealed class SoulCoreProjectBookClient : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(6) };

    public async Task<ProjectBooksFetch> ListBooksAsync(CancellationToken cancellationToken = default)
    {
        if (!ConnectionDefaults.IsLocalLoopback(ConnectionDefaults.Host))
            return new ProjectBooksFetch(Array.Empty<ProjectBookRow>(), "Project books stay on this machine.");

        try
        {
            using var response = await _http.GetAsync(Uri("/projects/books"), cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new ProjectBooksFetch(
                    Array.Empty<ProjectBookRow>(),
                    response.StatusCode == System.Net.HttpStatusCode.NotFound
                        ? "Project books need a Host restart."
                        : $"Projects HTTP {(int)response.StatusCode}");
            }

            var dto = await response.Content.ReadFromJsonAsync<BooksDto>(cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            var rows = (dto?.Books ?? new List<BookDto>())
                .Select(b => new ProjectBookRow
                {
                    Id = b.Id,
                    Title = b.Title ?? "",
                    Summary = b.Summary ?? "",
                    EntryCount = b.EntryCount
                })
                .ToList();
            return new ProjectBooksFetch(rows, null);
        }
        catch (Exception ex) when (
            ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return new ProjectBooksFetch(Array.Empty<ProjectBookRow>(), "Project books unavailable.");
        }
    }

    public async Task<ProjectEntriesFetch> ListEntriesAsync(
        long bookId,
        CancellationToken cancellationToken = default)
    {
        if (bookId <= 0 || !ConnectionDefaults.IsLocalLoopback(ConnectionDefaults.Host))
            return new ProjectEntriesFetch(Array.Empty<ProjectEntryRow>(), "Invalid book.", null);

        try
        {
            using var response = await _http.GetAsync(Uri($"/projects/books/{bookId}/entries"), cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new ProjectEntriesFetch(
                    Array.Empty<ProjectEntryRow>(),
                    response.StatusCode == System.Net.HttpStatusCode.NotFound
                        ? "Book not found (or Host needs restart)."
                        : $"Projects HTTP {(int)response.StatusCode}",
                    null);
            }

            var dto = await response.Content.ReadFromJsonAsync<EntriesDto>(cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            var rows = (dto?.Entries ?? new List<EntryDto>())
                .Select(e => new ProjectEntryRow
                {
                    Id = e.Id,
                    TaskLabel = e.TaskLabel ?? "",
                    Body = e.Body ?? "",
                    Tools = e.Tools ?? "",
                    CreatedAt = e.CreatedAt ?? ""
                })
                .ToList();
            return new ProjectEntriesFetch(rows, null, dto?.Book?.Title);
        }
        catch (Exception ex) when (
            ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return new ProjectEntriesFetch(Array.Empty<ProjectEntryRow>(), "Project books unavailable.", null);
        }
    }

    public void Dispose() => _http.Dispose();

    private static Uri Uri(string path) =>
        new($"http://{ConnectionDefaults.Host}:{ConnectionDefaults.Port}{path}");

    private sealed class BooksDto
    {
        [JsonPropertyName("books")]
        public List<BookDto>? Books { get; set; }
    }

    private sealed class BookDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("summary")]
        public string? Summary { get; set; }

        [JsonPropertyName("entryCount")]
        public int EntryCount { get; set; }
    }

    private sealed class EntriesDto
    {
        [JsonPropertyName("book")]
        public BookDto? Book { get; set; }

        [JsonPropertyName("entries")]
        public List<EntryDto>? Entries { get; set; }
    }

    private sealed class EntryDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("taskLabel")]
        public string? TaskLabel { get; set; }

        [JsonPropertyName("body")]
        public string? Body { get; set; }

        [JsonPropertyName("tools")]
        public string? Tools { get; set; }

        [JsonPropertyName("createdAt")]
        public string? CreatedAt { get; set; }
    }
}
