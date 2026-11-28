namespace SoulCore.Config;

/// <summary>
/// Env / user-secret key names only — never store values in committed files.
/// </summary>
public static class SecretNames
{
    public const string A2eApiToken = "SOULCORE_A2E_TOKEN";
    public const string HermesApiKey = "SOULCORE_HERMES_API_KEY";
    public const string HuggingFaceToken = "SOULCORE_HF_TOKEN";

    /// <summary>
    /// Ollama Cloud API key for direct <c>https://ollama.com</c> inference (BED-187).
    /// Not required for local <c>:11434</c>. Never commit values.
    /// </summary>
    public const string OllamaApiKey = "SOULCORE_OLLAMA_API_KEY";

    /// <summary>
    /// Synthetic.new API key for OpenAI-compat vision
    /// (<c>https://api.synthetic.new/openai/v1</c>, model e.g. <c>syn:large:vision</c>).
    /// Env alias <c>SYNTHETIC_API_KEY</c> is also accepted. Never commit values.
    /// </summary>
    public const string SyntheticApiKey = "SOULCORE_SYNTHETIC_API_KEY";

    /// <summary>
    /// Companion phone / remote WS upgrade token (BED-155). When set, Host
    /// fail-closes <c>/ws</c> unless <c>Authorization: Bearer</c> or <c>X-Api-Key</c> matches.
    /// Prefer ≥ 32 random chars. Never commit values.
    /// </summary>
    public const string CompanionApiToken = "SOULCORE_COMPANION_API_TOKEN";

    /// <summary>
    /// Ubuntu guest password for VirtualBox Guest Additions <c>guestcontrol</c>
    /// (KsDevice). Never commit values. Optional alias: <c>VBOX_GUEST_PASS</c>.
    /// </summary>
    public const string VboxGuestPass = "SOULCORE_VBOX_GUEST_PASS";

    /// <summary>
    /// Bearer token for the Shadow desktop agent (<c>shadow-desk</c> on
    /// <c>house-victoria:8091</c>). Must match <c>SHADOW_DESK_TOKEN</c> on that
    /// machine. At least 32 characters. Never commit values.
    /// </summary>
    public const string ShadowDeskToken = "SOULCORE_SHADOW_DESK_TOKEN";
}
