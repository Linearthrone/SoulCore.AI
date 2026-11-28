namespace SoulCore.Config;

/// <summary>
/// Shadow desktop agent (<c>shadow-desk</c> on Tailscale). The bearer token is
/// never stored in appsettings — <c>SOULCORE_SHADOW_DESK_TOKEN</c> only.
/// </summary>
public sealed class ShadowDeskOptions
{
    public const string SectionName = "ShadowDesk";

    public const string DefaultBaseUrl = "http://house-victoria:8091";

    public string BaseUrl { get; set; } = DefaultBaseUrl;

    /// <summary>Filled from <c>SOULCORE_SHADOW_DESK_TOKEN</c> at host startup.</summary>
    public string Token { get; set; } = "";
}
