using System.Text.Json;
using SoulCore.Core;
using SoulCore.Inference.Tooling;
using SoulCore.Memory;

namespace SoulCore.Inference.Tools;

/// <summary>
/// Victoria writes a private journal note when she chooses to keep one.
/// </summary>
public sealed class JournalWriteTool : ITool
{
    private static readonly JsonElement ParametersSchema = BuildParametersSchema();
    private readonly IVictoriaJournalStore _journals;

    public JournalWriteTool(IVictoriaJournalStore journals)
    {
        _journals = journals ?? throw new ArgumentNullException(nameof(journals));
    }

    public ToolDefinition Definition { get; } = new(
        Name: "journal_write",
        Description:
            "Keep a private journal note in your own words. " +
            "book is feeling, thoughts, wants, dreams, animation, environment, or life_hacks. " +
            "For feeling, body is the feeling word, a blank line, then what is causing it. " +
            "Other books are the note itself. Write only when you want to keep it. " +
            "Do not write a transcript, numbers, or a status line.",
        Parameters: ParametersSchema);

    public async Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (args.ValueKind != JsonValueKind.Object)
        {
            return new ToolResult(false, "error: journal_write expects an object with book and body.", null);
        }

        var book = args.TryGetProperty("book", out var bookEl) ? bookEl.GetString() : null;
        var body = args.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() : null;
        if (!JournalNote.TryAccept(book, body, out var normalized, out var error))
            return new ToolResult(false, "error: " + error, null);

        try
        {
            var id = await _journals.WriteEntryAsync(
                    book!.Trim().ToLowerInvariant(),
                    normalized,
                    moodJson: null,
                    tagsJson: null,
                    source: "self",
                    occurredAt: null,
                    cancellationToken: ct)
                .ConfigureAwait(false);
            return new ToolResult(true, $"kept in {book!.Trim().ToLowerInvariant()} as #{id}", null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ToolResult(false, "error: journal_write failed: " + ex.Message, null);
        }
    }

    private static JsonElement BuildParametersSchema()
    {
        var json = """
        {
          "type": "object",
          "properties": {
            "book": {
              "type": "string",
              "enum": ["feeling", "thoughts", "wants", "dreams", "animation", "environment", "life_hacks"],
              "description": "Which private book this note belongs in."
            },
            "body": {
              "type": "string",
              "description": "Your words. Feeling: the word, a blank line, then the cause. Other books: the note."
            }
          },
          "required": ["book", "body"]
        }
        """;
        return JsonDocument.Parse(json).RootElement.Clone();
    }
}
