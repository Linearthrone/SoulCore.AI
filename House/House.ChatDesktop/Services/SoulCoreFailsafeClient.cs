using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace House.ChatDesktop.Services;

public sealed class FailsafeStatusSnapshot
{
    public bool Enabled { get; init; } = true;
    public bool Tripped { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset? TrippedAtUtc { get; init; }
    public string Hotkey { get; init; } = "Ctrl+Alt+Pause";
    public bool CornerKillEnabled { get; init; } = true;
    public int CornerDwellMs { get; init; } = 600;
    public bool AllowComputerControl { get; init; }
    public bool Reachable { get; init; }
    public string? Detail { get; init; }
}

/// <summary>Loopback client for Host <c>/api/failsafe/*</c>.</summary>
public sealed class SoulCoreFailsafeClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };

    public static Uri StatusUri =>
        new($"http://{ConnectionDefaults.Host}:{ConnectionDefaults.Port}/api/failsafe/status");

    public static Uri ResetUri =>
        new($"http://{ConnectionDefaults.Host}:{ConnectionDefaults.Port}/api/failsafe/reset");

    public async Task<FailsafeStatusSnapshot> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!ConnectionDefaults.IsLocalLoopback(ConnectionDefaults.Host))
        {
            return new FailsafeStatusSnapshot
            {
                Reachable = false,
                Detail = $"Non-loopback host blocked: {ConnectionDefaults.Host}"
            };
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, StatusUri);
            AttachAuth(request);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new FailsafeStatusSnapshot
                {
                    Reachable = true,
                    Detail = $"HTTP {(int)response.StatusCode}"
                };
            }

            var dto = await response.Content.ReadFromJsonAsync<StatusDto>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            return FromDto(dto, reachable: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return new FailsafeStatusSnapshot { Reachable = false, Detail = ex.Message };
        }
    }

    public async Task<FailsafeStatusSnapshot> ResetAsync(CancellationToken cancellationToken = default)
    {
        if (!ConnectionDefaults.IsLocalLoopback(ConnectionDefaults.Host))
        {
            return new FailsafeStatusSnapshot
            {
                Reachable = false,
                Detail = $"Non-loopback host blocked: {ConnectionDefaults.Host}"
            };
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, ResetUri)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
            AttachAuth(request);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new FailsafeStatusSnapshot
                {
                    Reachable = true,
                    Detail = $"HTTP {(int)response.StatusCode}"
                };
            }

            var dto = await response.Content.ReadFromJsonAsync<StatusDto>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            return FromDto(dto, reachable: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return new FailsafeStatusSnapshot { Reachable = false, Detail = ex.Message };
        }
    }

    private static void AttachAuth(HttpRequestMessage request)
    {
        var token = CompanionToken.Resolve();
        if (string.IsNullOrWhiteSpace(token))
            return;
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("X-Api-Key", token);
    }

    private static FailsafeStatusSnapshot FromDto(StatusDto? dto, bool reachable) => new()
    {
        Enabled = dto?.Enabled ?? true,
        Tripped = dto?.Tripped ?? false,
        Reason = dto?.Reason,
        TrippedAtUtc = dto?.TrippedAtUtc,
        Hotkey = string.IsNullOrWhiteSpace(dto?.Hotkey) ? "Ctrl+Alt+Pause" : dto!.Hotkey!.Trim(),
        CornerKillEnabled = dto?.CornerKillEnabled ?? true,
        CornerDwellMs = dto?.CornerDwellMs ?? 600,
        AllowComputerControl = dto?.AllowComputerControl ?? false,
        Reachable = reachable,
    };

    public void Dispose() => _http.Dispose();

    private sealed class StatusDto
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; }

        [JsonPropertyName("tripped")]
        public bool Tripped { get; set; }

        [JsonPropertyName("reason")]
        public string? Reason { get; set; }

        [JsonPropertyName("trippedAtUtc")]
        public DateTimeOffset? TrippedAtUtc { get; set; }

        [JsonPropertyName("hotkey")]
        public string? Hotkey { get; set; }

        [JsonPropertyName("cornerKillEnabled")]
        public bool CornerKillEnabled { get; set; }

        [JsonPropertyName("cornerDwellMs")]
        public int CornerDwellMs { get; set; }

        [JsonPropertyName("allowComputerControl")]
        public bool AllowComputerControl { get; set; }
    }
}
