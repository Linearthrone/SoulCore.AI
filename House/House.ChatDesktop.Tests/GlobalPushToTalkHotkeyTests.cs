using House.ChatDesktop.Services;

namespace House.ChatDesktop.Tests;

public class GlobalPushToTalkHotkeyTests
{
    [Theory]
    [InlineData(null, GlobalPushToTalkHotkey.ModifierMask.Ctrl | GlobalPushToTalkHotkey.ModifierMask.Alt)]
    [InlineData("", GlobalPushToTalkHotkey.ModifierMask.Ctrl | GlobalPushToTalkHotkey.ModifierMask.Alt)]
    [InlineData("Ctrl+Alt", GlobalPushToTalkHotkey.ModifierMask.Ctrl | GlobalPushToTalkHotkey.ModifierMask.Alt)]
    [InlineData("ctrl+shift", GlobalPushToTalkHotkey.ModifierMask.Ctrl | GlobalPushToTalkHotkey.ModifierMask.Shift)]
    [InlineData("Alt", GlobalPushToTalkHotkey.ModifierMask.Alt)]
    public void TryParseChord_AcceptsModifierOnlyChords(string? text, GlobalPushToTalkHotkey.ModifierMask expected)
    {
        Assert.True(GlobalPushToTalkHotkey.TryParseChord(text, out var mask, out var error));
        Assert.Null(error);
        Assert.Equal(expected, mask);
    }

    [Theory]
    [InlineData("Ctrl+A")]
    [InlineData("F4")]
    [InlineData("Ctrl+Alt+Space")]
    public void TryParseChord_RejectsLetterOrFunctionKeys(string text)
    {
        Assert.False(GlobalPushToTalkHotkey.TryParseChord(text, out var mask, out var error));
        Assert.Equal(GlobalPushToTalkHotkey.ModifierMask.None, mask);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
