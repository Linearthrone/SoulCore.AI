namespace SoulCore.Host.Companion;

/// <summary>
/// Model-authored Presence first-reach. Empty means stay silent — never a phrase-bank line.
/// </summary>
public interface IProactiveChatComposer
{
    /// <summary>
    /// Ask the desk chat model for one short Presence line, or empty when nothing warrants a reach.
    /// </summary>
    Task<string> ComposeAsync(
        string category,
        string emotionLabel,
        string want,
        CancellationToken cancellationToken = default);
}
