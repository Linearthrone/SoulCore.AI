using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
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
/// <para>
/// CORS is applied only to the glasses companion routes (<see cref="CorsPaths"/>),
/// not every Host endpoint. Wildcard <c>*</c> is rejected so a reachable Host
/// cannot expose unauthenticated journal/voice responses to arbitrary websites.
/// </para>
/// </remarks>
public static class CompanionWebCors
{
    public const string PolicyName = "companion-web";

    /// <summary>Wildcard entry — rejected; set the exact WebView origin instead.</summary>
    public const string AnyOrigin = "*";

    /// <summary>
    /// Paths that may receive companion CORS headers. Keep this list aligned with
    /// what <c>House.CompanionGlasses</c> actually calls.
    /// </summary>
    public static readonly string[] CorsPaths =
    {
        "/ws",
        "/api/stt",
        "/health",
        "/api/voice/health",
    };

    public static IServiceCollection AddCompanionWebCors(
        this IServiceCollection services,
        CompanionOptions options)
    {
        var origins = NormalizeOrigins(options.AllowedWebOrigins);

        return services.AddCors(cors => cors.AddPolicy(PolicyName, policy =>
        {
            if (origins.Length == 0)
                return;

            policy.WithOrigins(origins);
            policy.AllowAnyHeader().AllowAnyMethod();
        }));
    }

    /// <summary>
    /// True when configuration listed <c>*</c>. Callers should log a startup warning
    /// and require an exact origin instead.
    /// </summary>
    public static bool ConfiguredWildcard(IEnumerable<string>? configured)
    {
        if (configured is null)
            return false;

        foreach (var raw in configured)
        {
            var origin = (raw ?? string.Empty).Trim().TrimEnd('/');
            if (string.Equals(origin, AnyOrigin, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Endpoint-routing CORS: call <c>app.UseCors()</c> with no default policy, then
    /// mark only the companion routes with <see cref="RequireCompanionCors"/>.
    /// </summary>
    public static bool IsCompanionCorsPath(PathString path)
    {
        var value = path.Value ?? string.Empty;
        foreach (var allowed in CorsPaths)
        {
            if (string.Equals(value, allowed, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>Attach the companion CORS policy to a mapped endpoint.</summary>
    public static TBuilder RequireCompanionCors<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
        => builder.RequireCors(PolicyName);

    /// <summary>
    /// Trims, drops blanks and duplicates, strips trailing slashes, and rejects
    /// wildcard <c>*</c>. A browser's <c>Origin</c> header never carries a trailing
    /// slash, so an entry with one would silently never match.
    /// </summary>
    public static string[] NormalizeOrigins(IEnumerable<string>? configured) =>
        NormalizeOriginsDetailed(configured).Origins;

    /// <summary>Same as <see cref="NormalizeOrigins"/> plus whether a wildcard was dropped.</summary>
    public static (string[] Origins, bool RejectedWildcard) NormalizeOriginsDetailed(
        IEnumerable<string>? configured)
    {
        if (configured is null)
            return (Array.Empty<string>(), false);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        var rejectedWildcard = false;
        foreach (var raw in configured)
        {
            var origin = (raw ?? string.Empty).Trim().TrimEnd('/');
            if (origin.Length == 0)
                continue;

            if (string.Equals(origin, AnyOrigin, StringComparison.Ordinal))
            {
                rejectedWildcard = true;
                continue;
            }

            if (!seen.Add(origin))
                continue;
            result.Add(origin);
        }

        return (result.ToArray(), rejectedWildcard);
    }
}
