using SoulCore.Inference.Presence;
using SoulCore.Inference.Tools.Desktop;

namespace SoulCore.Protocol.Tests;

public class PresenceActivityHubTests
{
    [Fact]
    public void GetSnapshot_WhenNothingIsOpen_PhraseIsEmpty()
    {
        var hub = new PresenceActivityHub(new DesktopViewHub(() => true, Path.Combine(Path.GetTempPath(), "pa-" + Guid.NewGuid().ToString("N"))));
        var snap = hub.GetSnapshot();
        Assert.True(string.IsNullOrWhiteSpace(snap.Phrase));
        Assert.Equal("life", snap.Source);
    }

    [Theory]
    [InlineData("Between talks · quiet")]
    [InlineData("No open assignment")]
    [InlineData("Nothing right now")]
    public void Idle_phrases_are_not_doing_something(string phrase)
    {
        var hub = new PresenceActivityHub(new DesktopViewHub(() => true, Path.Combine(Path.GetTempPath(), "pa-" + Guid.NewGuid().ToString("N"))));
        hub.NoteTool(phrase);
        Assert.True(string.IsNullOrWhiteSpace(hub.GetSnapshot().Phrase));
    }

    [Fact]
    public void NoteIdle_ClearsToolWork_ButKeepsALiveChat()
    {
        var hub = new PresenceActivityHub(new DesktopViewHub(() => true, Path.Combine(Path.GetTempPath(), "pa-" + Guid.NewGuid().ToString("N"))));
        hub.NoteTool("Reading about neural interfaces · local");
        hub.NoteIdle();
        Assert.True(string.IsNullOrWhiteSpace(hub.GetSnapshot().Phrase));

        hub.NoteChat("user");
        hub.NoteTool("Looking at the screen");
        hub.NoteIdle();
        Assert.Equal("Listening", hub.GetSnapshot().Phrase);
    }

    [Fact]
    public void NoteChat_UserWinsOverLifeLine()
    {
        var hub = new PresenceActivityHub(new DesktopViewHub(() => true, Path.Combine(Path.GetTempPath(), "pa-" + Guid.NewGuid().ToString("N"))));
        hub.NoteChat("user");
        var snap = hub.GetSnapshot();
        Assert.Equal("Listening", snap.Phrase);
        Assert.Equal("chat", snap.Source);
    }

    [Fact]
    public void NoteChat_AssistantIsInConversation()
    {
        var hub = new PresenceActivityHub(new DesktopViewHub(() => true, Path.Combine(Path.GetTempPath(), "pa-" + Guid.NewGuid().ToString("N"))));
        hub.NoteChat("assistant");
        Assert.Equal("In conversation", hub.GetSnapshot().Phrase);
    }

    [Fact]
    public void NoteTool_AfterChat_ShowsTheWork()
    {
        var hub = new PresenceActivityHub(new DesktopViewHub(() => true, Path.Combine(Path.GetTempPath(), "pa-" + Guid.NewGuid().ToString("N"))));
        hub.NoteChat("user");
        hub.NoteTool("Looking at the screen");
        Assert.Equal("Looking at the screen", hub.GetSnapshot().Phrase);
        Assert.Equal("tool", hub.GetSnapshot().Source);
    }

    [Fact]
    public void HumanizeDesktop_EyesPrefix()
    {
        var phrase = PresenceActivityHub.HumanizeDesktop("eyes", "eye_capture");
        Assert.Contains("Looking", phrase);
        Assert.Contains("eye_capture", phrase);
    }

    [Fact]
    public void MemorySightDir_IsNotScratchGallery()
    {
        var gallery = DesktopViewHub.DefaultGalleryDirectory();
        var memory = DesktopViewHub.DefaultMemorySightDirectory();
        Assert.NotEqual(gallery, memory);
        Assert.Contains("scratch", gallery);
        Assert.Contains("memory", memory);
        Assert.Contains("sight", memory);
    }
}
