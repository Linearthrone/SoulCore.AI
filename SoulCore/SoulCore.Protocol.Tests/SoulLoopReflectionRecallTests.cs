using SoulCore.Host.Companion;
using SoulCore.Memory;
using SoulCore.Memory.Repositories;

namespace SoulCore.Protocol.Tests;

/// <summary>
/// SoulLoop writes <c>[Reflection]</c> rows with <c>source=self</c> every few ticks.
/// Chat/SMS/[Focus] recency must not surface them; SoulLoop itself still can.
/// </summary>
public class SoulLoopReflectionRecallTests
{
    [Fact]
    public async Task RecallRecentDatedAsync_OmitsSelfReflections()
    {
        var path = Path.Combine(Path.GetTempPath(), $"soulcore-refl-{Guid.NewGuid():N}.db");
        try
        {
            await using var store = new SqliteMemoryStore(path);
            await store.WriteEpisodicAsync(
                "Kayleigh said: ship the build.\nI replied: On it.",
                "chat");
            await store.WriteEpisodicAsync(
                "[Reflection] I am feeling calm (v=0.10, a=0.20). want[reflect]: sit with it.",
                "self");

            var hits = await store.RecallRecentDatedAsync(limit: 10);

            Assert.Single(hits);
            Assert.Contains("Kayleigh said:", hits[0].Content, StringComparison.Ordinal);
            Assert.DoesNotContain("[Reflection]", hits[0].Content, StringComparison.Ordinal);
        }
        finally
        {
            try { File.Delete(path); } catch { /* best-effort */ }
        }
    }

    [Fact]
    public async Task RecallRecentDatedForLoopAsync_KeepsSelfReflections()
    {
        var path = Path.Combine(Path.GetTempPath(), $"soulcore-refl-loop-{Guid.NewGuid():N}.db");
        try
        {
            await using var store = new SqliteMemoryStore(path);
            await store.WriteEpisodicAsync(
                "[Reflection] I am feeling calm (v=0.10, a=0.20). want[reflect]: sit with it.",
                "self");

            var hits = await store.RecallRecentDatedForLoopAsync(limit: 10);

            Assert.Single(hits);
            Assert.StartsWith("[Reflection]", hits[0].Content, StringComparison.Ordinal);
        }
        finally
        {
            try { File.Delete(path); } catch { /* best-effort */ }
        }
    }

    [Fact]
    public async Task GetNewestHumanContactUtc_UsesUserTranscriptNotReflection()
    {
        var path = Path.Combine(Path.GetTempPath(), $"soulcore-contact-{Guid.NewGuid():N}.db");
        try
        {
            await using var store = new SqliteMemoryStore(path);
            // Reflection would look "newer" if we wrongly used episodic recall.
            await store.WriteEpisodicAsync(
                "[Reflection] I am feeling calm (v=0.10, a=0.20). want[reflect]: sit with it.",
                "self");

            await using var session = new SqliteMemorySession(path);
            var transcript = new SqliteChatTranscriptRepository(session);
            await transcript.AppendAsync(
                "presence-local",
                "user",
                "hello from the desk",
                channel: "desk",
                frameId: "frame-user-1");

            var contact = await transcript.GetNewestHumanContactUtcAsync();
            Assert.NotNull(contact);
            Assert.True(DateTimeOffset.UtcNow - contact.Value < TimeSpan.FromMinutes(2));
        }
        finally
        {
            try { File.Delete(path); } catch { /* best-effort */ }
        }
    }

    [Theory]
    [InlineData("Kayleigh said: hi\nI replied: hey", true)]
    [InlineData("[SMS] Kayleigh → Victoria: ping | Victoria: pong", true)]
    [InlineData("[Reflection] I am feeling calm.", false)]
    [InlineData("store_memory authored row", false)]
    public void IsHumanContactEpisode_MatchesChatAndSmsOnly(string content, bool expected) =>
        Assert.Equal(expected, VictoriaMindBlockBuilder.IsHumanContactEpisode(content));
}
