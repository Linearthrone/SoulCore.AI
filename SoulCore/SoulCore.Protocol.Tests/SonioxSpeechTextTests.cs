using SoulCore.Host.Voice;
using Xunit;

namespace SoulCore.Protocol.Tests;

public class SonioxSpeechTextTests
{
    [Fact]
    public void StripAudioTagsForDisplay_RemovesBracketTags_KeepsWords()
    {
        var raw = "[warm] Hey. [chuckles] *That* was something...";
        var display = SonioxSpeechText.StripAudioTagsForDisplay(raw);
        Assert.DoesNotContain("[warm]", display);
        Assert.DoesNotContain("[chuckles]", display);
        Assert.Contains("Hey", display);
        Assert.Contains("*That*", display);
    }

    [Fact]
    public void StripAudioTagsForDisplay_KeepsParagraphBreaks_AndDropsMarkdownBold()
    {
        var raw = "[warm] First paragraph.\n\nSecond **bold** paragraph.\n\n\nThird.";
        var display = SonioxSpeechText.StripAudioTagsForDisplay(raw);
        Assert.DoesNotContain("[warm]", display);
        Assert.DoesNotContain("**", display);
        Assert.Contains("First paragraph.\n\nSecond bold paragraph.\n\nThird.", display);
    }

    [Fact]
    public void NormalizeForSpeak_DropsMarkdownBoldAndStageParens()
    {
        var raw = "[softly] Hello **dear** (smiles) friend";
        var speak = SonioxSpeechText.NormalizeForSpeak(raw);
        Assert.Contains("[softly]", speak);
        Assert.DoesNotContain("**", speak);
        Assert.DoesNotContain("(smiles)", speak);
        Assert.Contains("dear", speak);
    }

    [Fact]
    public void SpeechFormatGuidance_AllowsCurrentClasswork_AndKeepsCourseClosedStop()
    {
        var block = SonioxSpeechText.SpeechFormatGuidanceBlock;
        Assert.DoesNotContain(
            "BE102 and Maestro classwork are finished until Kayleigh says the next course is open",
            block,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Do not open Maestro or the Learn tab on your own", block, StringComparison.Ordinal);
        Assert.Contains("If Kayleigh asks for classwork", block, StringComparison.Ordinal);
        Assert.Contains("If she says the current course is finished", block, StringComparison.Ordinal);
        Assert.Contains("Current classwork is BE103, databases", block, StringComparison.Ordinal);
        Assert.Contains("BE102 is a finished earlier class, not the current course", block, StringComparison.Ordinal);
        Assert.Contains("Do not ask which lesson or what is first", block, StringComparison.Ordinal);
    }
}
