using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SoulCore.Adapters.Ws;
using SoulCore.Config;
using SoulCore.Core.Abstractions;
using SoulCore.Core.Safety;
using SoulCore.Host.Companion;
using SoulCore.Host.Loop;
using SoulCore.Inference.Clients;
using SoulCore.Inference.Tooling;
using SoulCore.Memory;
using SoulCore.Memory.Repositories;

namespace SoulCore.Protocol.Tests;

/// <summary>
/// TASK-20261220-234 / 236: model-authored Presence proactive chat that counts as one her-initiated reach.
/// </summary>
public sealed class ProactivePresenceChatTests
{
    [Fact]
    public void SanitizeModelLine_empty_silent_scaffold_and_phrase_bank_stay_silent()
    {
        Assert.Equal(string.Empty, ProactiveChatComposer.SanitizeModelLine(null));
        Assert.Equal(string.Empty, ProactiveChatComposer.SanitizeModelLine("   "));
        Assert.Equal(string.Empty, ProactiveChatComposer.SanitizeModelLine("SILENT"));
        Assert.Equal(string.Empty, ProactiveChatComposer.SanitizeModelLine(
            "want[recall]: weave it into presence (holding 3 recent beats)"));
        Assert.Equal(string.Empty, ProactiveChatComposer.SanitizeModelLine(
            "Hey — just wanted to say hi. You around?"));
        Assert.Equal(
            "The kettle just clicked. I thought of you.",
            ProactiveChatComposer.SanitizeModelLine("  \"The kettle just clicked. I thought of you.\"  "));
        Assert.Equal(string.Empty, ProactiveChatComposer.SanitizeModelLine(
            "Which lesson should I start? Name the first exercise."));
    }

    [Fact]
    public void IntervalZero_is_quiet_window_only_not_never()
    {
        Assert.True(ProactiveChatGate.IntervalAllows(1, 0));
        Assert.True(ProactiveChatGate.IntervalAllows(5, 5));
        Assert.False(ProactiveChatGate.IntervalAllows(4, 5));
        Assert.Equal(TimeSpan.FromSeconds(180), ProactiveChatGate.ResolveQuietWindow(180));
    }

    [Fact]
    public async Task Composer_empty_model_returns_empty()
    {
        var composer = CreateComposer(new ScriptedInferenceClient(string.Empty));
        var text = await composer.ComposeAsync("engage", "calm", "want[engage]: stay present");
        Assert.Equal(string.Empty, text);
    }

    [Fact]
    public async Task Composer_scaffold_model_line_returns_empty()
    {
        var composer = CreateComposer(new ScriptedInferenceClient(
            "want[recall]: recall the recent thread and weave it into presence (holding 3 recent beats)"));
        var text = await composer.ComposeAsync("recall", "calm", "want[recall]: stay present");
        Assert.Equal(string.Empty, text);
    }

    [Fact]
    public async Task Empty_model_does_not_push()
    {
        await WithLoopAsync(new ScriptedComposer(string.Empty), async (loop, transcript, growth, _) =>
        {
            await loop.TickAsync();
            var rows = await transcript.GetRecentAsync(PresenceConversation.Id, 20);
            Assert.DoesNotContain(rows, r => r.Channel == "proactive");
            var counters = await CountReachesAsync(growth);
            Assert.Equal(0, counters);
        });
    }

    [Fact]
    public async Task Scaffold_model_line_does_not_push()
    {
        await WithLoopAsync(
            new ScriptedComposer("stay with the thread and weave it into presence"),
            async (loop, transcript, growth, _) =>
            {
                await loop.TickAsync();
                var rows = await transcript.GetRecentAsync(PresenceConversation.Id, 20);
                Assert.DoesNotContain(rows, r => r.Channel == "proactive");
                Assert.Equal(0, await CountReachesAsync(growth));
            });
    }

    [Fact]
    public async Task Active_desk_chat_does_not_push()
    {
        await WithLoopAsync(
            new ScriptedComposer("The kettle just clicked. I thought of you."),
            async (loop, transcript, growth, _) =>
            {
                await transcript.AppendAsync(
                    PresenceConversation.Id, "user", "hey, still here", channel: "desk");
                await loop.TickAsync();
                var rows = await transcript.GetRecentAsync(PresenceConversation.Id, 20);
                Assert.DoesNotContain(rows, r => r.Channel == "proactive");
                Assert.Equal(0, await CountReachesAsync(growth));
            });
    }

    [Fact]
    public async Task Open_lesson_does_not_push_proactive_nag()
    {
        await WithLoopAsync(
            new ScriptedComposer("Which lesson should I start? Name the first exercise."),
            async (loop, transcript, growth, memory) =>
            {
                await transcript.AppendAsync(
                    PresenceConversation.Id,
                    "user",
                    "please do the classwork, the VM is open and the lesson is started",
                    channel: "desk");
                await BackdateTranscriptAsync(memory.DatabasePath, minutesAgo: 10);
                await loop.TickAsync();
                var rows = await transcript.GetRecentAsync(PresenceConversation.Id, 20);
                Assert.DoesNotContain(rows, r => r.Channel == "proactive");
                Assert.Equal(0, await CountReachesAsync(growth));
            });
    }

    [Fact]
    public async Task Successful_push_writes_proactive_row_and_increments_reach_query()
    {
        const string line = "The kettle just clicked. I thought of you.";
        await WithLoopAsync(new ScriptedComposer(line), async (loop, transcript, growth, memory) =>
        {
            await loop.TickAsync();

            var rows = await transcript.GetRecentAsync(PresenceConversation.Id, 20);
            var proactive = Assert.Single(rows, r => r.Channel == "proactive");
            Assert.Equal("assistant", proactive.Role);
            Assert.Equal(line, proactive.Content);

            var recent = await memory.RecallRecentAsync(5);
            Assert.Contains(recent, e => e.StartsWith("[Proactive]", StringComparison.Ordinal));

            var reaches = await CountReachesAsync(growth);
            Assert.Equal(1, reaches);
            Console.WriteLine($"[TASK-236] successful push herInitiatedReaches={reaches} channel={proactive.Channel}");
        });
    }

    [Fact]
    public async Task Historical_proactive_episodic_without_chat_row_still_counts()
    {
        var path = Path.Combine(Path.GetTempPath(), $"soulcore-task236-hist-{Guid.NewGuid():N}.db");
        try
        {
            await using var session = new SqliteMemorySession(path);
            var growth = new SqliteGrowthRepository(session);
            await SeedAugustProactiveEpisodicAsync(session);

            var reaches = await CountReachesInWindowAsync(
                growth,
                new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 8, 31, 23, 59, 59, TimeSpan.Zero));
            Assert.Equal(1, reaches);
            Console.WriteLine($"[TASK-236] historical August [Proactive] herInitiatedReaches={reaches}");
        }
        finally
        {
            try { File.Delete(path); } catch { /* best-effort */ }
        }
    }

    [Fact]
    public async Task Historical_episodic_plus_successful_push_counts_each_once()
    {
        const string line = "The kettle just clicked. I thought of you.";
        await WithLoopAsync(new ScriptedComposer(line), async (loop, transcript, growth, memory) =>
        {
            await SeedAugustProactiveEpisodicAsync(memory.DatabasePath);
            await loop.TickAsync();

            var rows = await transcript.GetRecentAsync(PresenceConversation.Id, 20);
            Assert.Single(rows, r => r.Channel == "proactive");

            var reaches = await CountReachesInWindowAsync(
                growth,
                new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero),
                DateTimeOffset.UtcNow.AddDays(1));
            Assert.Equal(2, reaches);
            Console.WriteLine($"[TASK-236] historical+push herInitiatedReaches={reaches}");
        });
    }

    [Fact]
    public async Task PushAsync_blocks_phrase_bank_and_does_not_write_transcript()
    {
        var path = Path.Combine(Path.GetTempPath(), $"soulcore-task234-push-{Guid.NewGuid():N}.db");
        try
        {
            await using var session = new SqliteMemorySession(path);
            var memory = new SqliteMemoryStore(session);
            var transcript = new SqliteChatTranscriptRepository(session);
            var hub = new PresenceWsHub(NullLogger<PresenceWsHub>.Instance);
            var outbound = new CompanionOutboundMessenger(
                hub,
                memory,
                Options.Create(new CompanionOptions()),
                NullLogger<CompanionOutboundMessenger>.Instance,
                transcript);

            var blocked = await outbound.PushAsync("Hey — just wanted to say hi. You around?");
            Assert.False(blocked.Ok);
            Assert.Empty(await transcript.GetRecentAsync(PresenceConversation.Id, 10));
        }
        finally
        {
            try { File.Delete(path); } catch { /* best-effort */ }
        }
    }

    private static ProactiveChatComposer CreateComposer(IInferenceClient inference)
    {
        var path = Path.Combine(Path.GetTempPath(), $"soulcore-task234-composer-{Guid.NewGuid():N}.db");
        var store = new SqliteMemoryStore(path);
        return new ProactiveChatComposer(
            inference,
            Options.Create(new InferenceOptions { Enabled = true }),
            store,
            store,
            NullLogger<ProactiveChatComposer>.Instance);
    }

    private static async Task WithLoopAsync(
        IProactiveChatComposer composer,
        Func<SoulLoopScaffold, SqliteChatTranscriptRepository, SqliteGrowthRepository, SqliteMemoryStore, Task> body)
    {
        var path = Path.Combine(Path.GetTempPath(), $"soulcore-task234-{Guid.NewGuid():N}.db");
        try
        {
            await using var session = new SqliteMemorySession(path);
            var memory = new SqliteMemoryStore(session);
            var transcript = new SqliteChatTranscriptRepository(session);
            var growth = new SqliteGrowthRepository(session);
            var hub = new PresenceWsHub(NullLogger<PresenceWsHub>.Instance);
            var outbound = new CompanionOutboundMessenger(
                hub,
                memory,
                Options.Create(new CompanionOptions()),
                NullLogger<CompanionOutboundMessenger>.Instance,
                transcript);
            var loop = new SoulLoopScaffold(
                memory,
                memory,
                hub,
                Options.Create(new SoulLoopOptions
                {
                    Enabled = true,
                    EpisodicRecallLimit = 1,
                    ReflectionIntervalTicks = 0,
                    ProactiveChatEnabled = true,
                    ProactiveChatIntervalTicks = 1,
                    ProactiveChatQuietWindowSeconds = 180
                }),
                new DriftWatcher(sloMinutes: 15),
                NullLogger<SoulLoopScaffold>.Instance,
                outbound,
                composer,
                transcript);

            await body(loop, transcript, growth, memory);
        }
        finally
        {
            try { File.Delete(path); } catch { /* best-effort */ }
        }
    }

    private static async Task<int> CountReachesAsync(SqliteGrowthRepository growth) =>
        await CountReachesInWindowAsync(
            growth,
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(1));

    private static async Task<int> CountReachesInWindowAsync(
        SqliteGrowthRepository growth,
        DateTimeOffset start,
        DateTimeOffset end)
    {
        var counters = await growth.ComputeBondCountersAsync(start, end);
        return counters.HerInitiatedReaches;
    }

    private static async Task BackdateTranscriptAsync(string databasePath, int minutesAgo)
    {
        await using var conn = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Cache = SqliteCacheMode.Shared
            }.ToString());
        await conn.OpenAsync().ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE chat_messages SET occurred_at = $occurred_at;";
        cmd.Parameters.AddWithValue(
            "$occurred_at",
            DateTime.UtcNow.AddMinutes(-minutesAgo).ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));
        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private static Task SeedAugustProactiveEpisodicAsync(SqliteMemorySession session) =>
        SeedAugustProactiveEpisodicAsync(session.DatabasePath);

    private static async Task SeedAugustProactiveEpisodicAsync(string databasePath)
    {
        await using var conn = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Cache = SqliteCacheMode.Shared
            }.ToString());
        await conn.OpenAsync().ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            INSERT INTO episodic_memories (content, occurred_at, source, is_quarantined)
            VALUES (
                '[Proactive] Victoria → Kayleigh (kayleigh): August first reach.',
                '2026-08-15T12:00:00.000Z',
                'chat',
                0);
            """;
        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    private sealed class ScriptedComposer : IProactiveChatComposer
    {
        private readonly string _text;

        public ScriptedComposer(string text) => _text = text;

        public Task<string> ComposeAsync(
            string category,
            string emotionLabel,
            string want,
            CancellationToken cancellationToken = default)
            => Task.FromResult(_text);
    }

    private sealed class ScriptedInferenceClient : IInferenceClient
    {
        private readonly string _reply;

        public ScriptedInferenceClient(string reply) => _reply = reply;

        public Task<string> CompleteAsync(
            string prompt,
            string? systemPreamble = null,
            CancellationToken cancellationToken = default,
            int? maxTokens = null)
            => Task.FromResult(_reply);

        public Task<string> CompleteWithToolsAsync(
            IReadOnlyList<ChatMessage> messages,
            IReadOnlyList<ToolDefinition> tools,
            IToolRegistry registry,
            CancellationToken cancellationToken = default,
            ToolLoopOptions? loopOptions = null)
            => Task.FromResult(_reply);
    }
}
