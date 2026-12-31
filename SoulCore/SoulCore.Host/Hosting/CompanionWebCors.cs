using Microsoft.Extensions.DependencyInjection;
using SoulCore.Config;

namespace SoulCore.Host.Hosting;

/// <summary>
/// GLS-1: cross-origin access for browser companions — today the Even Hub glasses
/// app, which runs as a web page inside the phone's Even Realities WebView and so
/// cannot reach <c>/api/stt</c> same-origin.
/// </summary>
/// <remarks>
/// Off unless <c>Companion:AllowedWebOrigins</c> lists an origin, so an existing
/// install keeps sending no CORS headers. Credentials stay disallowed: companions
/// authenticate with the <c>Authorization</c> header, never a cookie, so there is
/// no reason to let a browser attach ambient credentials to these calls.
/// </remarks>
public static class CompanionWebCors
{
    public const string PolicyName = "companion-web";

    /// <summary>Wildcard entry in <see cref="CompanionOptions.AllowedWebOrigins"/>.</summary>
    public const string AnyOrigin = "*";

    public static IServiceCollection AddCompanionWebCors(
        this IServiceCollection services,
        CompanionOptions options)
    {
        var origins = NormalizeOrigins(options.AllowedWebOrigins);

        return services.AddCors(cors => cors.AddPolicy(PolicyName, policy =>
        {
            if (origins.Length == 0)
                return;

            if (Array.Exists(origins, o => string.Equals(o, AnyOrigin, StringComparison.Ordinal)))
                policy.AllowAnyOrigin();
            else
                policy.WithOrigins(origins);

            policy.AllowAnyHeader().AllowAnyMethod();
        }));
    }

    /// <summary>
    /// Trims, drops blanks and duplicates, and strips any trailing slash, because
    /// a browser's <c>Origin</c> header never carries one and an entry with one
    /// would silently never match.
    /// </summary>
    public static string[] NormalizeOrigins(IEnumerable<string>? configured)
    {
        if (configured is null)
            return Array.Empty<string>();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in configured)
        {
            var origin = (raw ?? string.Empty).Trim().TrimEnd('/');
            if (origin.Length == 0 || !seen.Add(origin))
                continue;
            result.Add(origin);
        }

        return result.ToArray();
    }
}
