namespace SoulCore.Config;

/// <summary>
/// Chat WebSocket handler knobs (Presence → SoulCore protocol path).
/// </summary>
public sealed class ChatWsOptions
{
    public const string SectionName = "ChatWs";
    public string Path { get; set; } = "/ws";
    public bool StubWhenModelDown { get; set; } = false;
    public bool UseToolLoop { get; set; } = true;
    /// <summary>
    /// Dialogue turns kept for the model. A tool pass stores several messages,
    /// so a small ring drops the start of a project while she is still on one part of it.
    /// </summary>
    public int MaxSessionHistoryMessages { get; set; } = 240;
}
