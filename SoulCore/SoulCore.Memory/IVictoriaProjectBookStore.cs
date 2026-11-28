namespace SoulCore.Memory;

/// <summary>
/// Project books: one book per piece of work, with entries for what she did and thought.
/// Separate from private journals and from research subjects.
/// </summary>
public interface IVictoriaProjectBookStore
{
    Task<IReadOnlyList<VictoriaProjectBook>> ListBooksAsync(
        CancellationToken cancellationToken = default);

    Task<VictoriaProjectBook?> GetBookAsync(
        long id,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<VictoriaProjectEntry>> ListEntriesAsync(
        long bookId,
        int limit = 50,
        CancellationToken cancellationToken = default);

    /// <summary>Open the book for <paramref name="title"/> and append one entry.</summary>
    Task<VictoriaProjectEntry> AppendAsync(
        string title,
        string? taskLabel,
        string body,
        string? tools,
        CancellationToken cancellationToken = default);
}

public sealed record VictoriaProjectBook(
    long Id,
    string Slug,
    string Title,
    string Summary,
    string CreatedAt,
    string UpdatedAt,
    int EntryCount = 0);

public sealed record VictoriaProjectEntry(
    long Id,
    long BookId,
    string TaskLabel,
    string Body,
    string Tools,
    string CreatedAt);
