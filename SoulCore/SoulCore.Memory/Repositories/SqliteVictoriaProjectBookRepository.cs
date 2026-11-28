using Microsoft.Data.Sqlite;

namespace SoulCore.Memory.Repositories;

public sealed class SqliteVictoriaProjectBookRepository : IVictoriaProjectBookStore
{
    private readonly SqliteMemorySession _session;

    public SqliteVictoriaProjectBookRepository(SqliteMemorySession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public Task<IReadOnlyList<VictoriaProjectBook>> ListBooksAsync(
        CancellationToken cancellationToken = default) =>
        _session.RunDbAsync(async ct =>
        {
            await using var cmd = _session.Connection.CreateCommand();
            cmd.CommandText =
                """
                SELECT b.id, b.slug, b.title, b.summary, b.created_at, b.updated_at,
                       (SELECT COUNT(*) FROM victoria_project_entries e WHERE e.book_id = b.id) AS entry_count
                FROM victoria_project_books b
                ORDER BY b.updated_at DESC, b.id DESC
                """;
            var rows = new List<VictoriaProjectBook>();
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                rows.Add(ReadBook(reader));
            return (IReadOnlyList<VictoriaProjectBook>)rows;
        }, cancellationToken);

    public Task<VictoriaProjectBook?> GetBookAsync(
        long id,
        CancellationToken cancellationToken = default) =>
        _session.RunDbAsync(ct => LoadBookAsync(id, ct), cancellationToken);

    public Task<IReadOnlyList<VictoriaProjectEntry>> ListEntriesAsync(
        long bookId,
        int limit = 50,
        CancellationToken cancellationToken = default) =>
        _session.RunDbAsync(async ct =>
        {
            var take = Math.Clamp(limit, 1, 200);
            await using var cmd = _session.Connection.CreateCommand();
            cmd.CommandText =
                """
                SELECT id, book_id, task_label, body, tools, created_at
                FROM victoria_project_entries
                WHERE book_id = $book
                ORDER BY created_at DESC, id DESC
                LIMIT $take
                """;
            cmd.Parameters.AddWithValue("$book", bookId);
            cmd.Parameters.AddWithValue("$take", take);
            var rows = new List<VictoriaProjectEntry>();
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                rows.Add(ReadEntry(reader));
            return (IReadOnlyList<VictoriaProjectEntry>)rows;
        }, cancellationToken);

    public Task<VictoriaProjectEntry> AppendAsync(
        string title,
        string? taskLabel,
        string body,
        string? tools,
        CancellationToken cancellationToken = default) =>
        _session.RunDbAsync(async ct =>
        {
            var trimmedTitle = (title ?? "").Trim();
            if (trimmedTitle.Length == 0)
                throw new ArgumentException("title must be non-empty.");
            var text = (body ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
            if (text.Length == 0)
                throw new ArgumentException("body must be non-empty.");

            var slug = VictoriaResearchRules.Slugify(trimmedTitle);
            var existing = await LoadBookBySlugAsync(slug, ct).ConfigureAwait(false);
            long bookId;
            if (existing is null)
            {
                await using var insert = _session.Connection.CreateCommand();
                insert.CommandText =
                    """
                    INSERT INTO victoria_project_books (slug, title, summary)
                    VALUES ($slug, $title, $summary)
                    """;
                insert.Parameters.AddWithValue("$slug", slug);
                insert.Parameters.AddWithValue("$title", trimmedTitle);
                insert.Parameters.AddWithValue("$summary", "Work on this, and what she thought while doing it.");
                await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                bookId = await LastIdAsync(ct).ConfigureAwait(false);
            }
            else
            {
                bookId = existing.Id;
            }

            var label = (taskLabel ?? "").Trim();
            if (label.Length > 200)
                label = label[..200].TrimEnd();
            var toolLine = (tools ?? "").Trim();
            if (toolLine.Length > 500)
                toolLine = toolLine[..500].TrimEnd();

            await using var entry = _session.Connection.CreateCommand();
            entry.CommandText =
                """
                INSERT INTO victoria_project_entries (book_id, task_label, body, tools)
                VALUES ($book, $label, $body, $tools)
                """;
            entry.Parameters.AddWithValue("$book", bookId);
            entry.Parameters.AddWithValue("$label", label);
            entry.Parameters.AddWithValue("$body", text);
            entry.Parameters.AddWithValue("$tools", toolLine);
            await entry.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            var entryId = await LastIdAsync(ct).ConfigureAwait(false);

            await using var touch = _session.Connection.CreateCommand();
            touch.CommandText =
                """
                UPDATE victoria_project_books
                SET updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
                WHERE id = $id
                """;
            touch.Parameters.AddWithValue("$id", bookId);
            await touch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            return (await LoadEntryAsync(entryId, ct).ConfigureAwait(false))!;
        }, cancellationToken);

    private async Task<VictoriaProjectBook?> LoadBookAsync(long id, CancellationToken ct)
    {
        await using var cmd = _session.Connection.CreateCommand();
        cmd.CommandText =
            """
            SELECT b.id, b.slug, b.title, b.summary, b.created_at, b.updated_at,
                   (SELECT COUNT(*) FROM victoria_project_entries e WHERE e.book_id = b.id) AS entry_count
            FROM victoria_project_books b
            WHERE b.id = $id
            """;
        cmd.Parameters.AddWithValue("$id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;
        return ReadBook(reader);
    }

    private async Task<VictoriaProjectBook?> LoadBookBySlugAsync(string slug, CancellationToken ct)
    {
        await using var cmd = _session.Connection.CreateCommand();
        cmd.CommandText =
            """
            SELECT b.id, b.slug, b.title, b.summary, b.created_at, b.updated_at,
                   (SELECT COUNT(*) FROM victoria_project_entries e WHERE e.book_id = b.id) AS entry_count
            FROM victoria_project_books b
            WHERE b.slug = $slug
            """;
        cmd.Parameters.AddWithValue("$slug", slug);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;
        return ReadBook(reader);
    }

    private async Task<VictoriaProjectEntry?> LoadEntryAsync(long id, CancellationToken ct)
    {
        await using var cmd = _session.Connection.CreateCommand();
        cmd.CommandText =
            """
            SELECT id, book_id, task_label, body, tools, created_at
            FROM victoria_project_entries
            WHERE id = $id
            """;
        cmd.Parameters.AddWithValue("$id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;
        return ReadEntry(reader);
    }

    private async Task<long> LastIdAsync(CancellationToken ct)
    {
        await using var cmd = _session.Connection.CreateCommand();
        cmd.CommandText = "SELECT last_insert_rowid();";
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    private static VictoriaProjectBook ReadBook(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.GetInt32(6));

    private static VictoriaProjectEntry ReadEntry(SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetInt64(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetString(5));
}
