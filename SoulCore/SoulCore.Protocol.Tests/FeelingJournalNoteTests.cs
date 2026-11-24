using SoulCore.Core;

namespace SoulCore.Protocol.Tests;

public class FeelingJournalNoteTests
{
    [Fact]
    public void ScaffoldRecall_IsNotAFeeling()
    {
        var recent = new[]
        {
            "In this moment I feel content (v=0.34, a=0.40). want[recall]: recall the recent thread (emotion=content v=0.34 a=0.40 d=0.44 f=0.70); recent=[Reflection] I am feeling content."
        };

        Assert.False(FeelingJournalNote.TryCompose("content", recent, out _, out _));
    }

    [Fact]
    public void RealExchange_IsLabelThenCause()
    {
        var recent = new[]
        {
            "[Reflection] I am feeling content (v=0.34, a=0.40). want[recall]: recall the recent thread.",
            "Kayleigh said: the feeling journal should say why\nI replied: I will write the cause.\nI used: none"
        };

        Assert.True(FeelingJournalNote.TryCompose("content", recent, out var body, out var cause));
        Assert.Equal("content\n\nKayleigh said: the feeling journal should say why.", body);
        Assert.Equal("Kayleigh said: the feeling journal should say why.", cause);
        Assert.DoesNotContain("want[", body, StringComparison.Ordinal);
        Assert.DoesNotContain("v=", body, StringComparison.Ordinal);
        Assert.DoesNotContain("I replied", body, StringComparison.Ordinal);
    }
}
