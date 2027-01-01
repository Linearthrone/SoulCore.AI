using SoulCore.Host.Hosting;

namespace SoulCore.Protocol.Tests;

/// <summary>
/// GLS-1: cross-origin access for the Even Hub glasses app's WebView.
/// </summary>
public class CompanionWebCorsTests
{
    [Fact]
    public void NormalizeOrigins_NullOrEmpty_IsEmpty()
    {
        Assert.Empty(CompanionWebCors.NormalizeOrigins(null));
        Assert.Empty(CompanionWebCors.NormalizeOrigins(Array.Empty<string>()));
        Assert.Empty(CompanionWebCors.NormalizeOrigins(new[] { "", "   " }));
    }

    [Fact]
    public void NormalizeOrigins_StripsTrailingSlash()
    {
        // A browser's Origin header never has one, so an entry with one would never match.
        Assert.Equal(
            new[] { "http://192.168.1.50:5173" },
            CompanionWebCors.NormalizeOrigins(new[] { " http://192.168.1.50:5173/ " }));
    }

    [Fact]
    public void NormalizeOrigins_DropsDuplicatesCaseInsensitively()
    {
        Assert.Equal(
            new[] { "https://App.Example.ts.net:8443" },
            CompanionWebCors.NormalizeOrigins(new[]
            {
                "https://App.Example.ts.net:8443",
                "https://app.example.ts.net:8443/",
            }));
    }

    [Fact]
    public void NormalizeOrigins_RejectsWildcard()
    {
        var (origins, rejected) = CompanionWebCors.NormalizeOriginsDetailed(new[]
        {
            "http://127.0.0.1:5173",
            "*",
            " https://glasses.local ",
        });

        Assert.True(rejected);
        Assert.Equal(new[] { "http://127.0.0.1:5173", "https://glasses.local" }, origins);
        Assert.True(CompanionWebCors.ConfiguredWildcard(new[] { "*" }));
        Assert.False(CompanionWebCors.ConfiguredWildcard(new[] { "http://127.0.0.1:5173" }));
    }

    [Fact]
    public void NormalizeOrigins_WildcardOnly_LeavesCorsDisabled()
    {
        var (origins, rejected) = CompanionWebCors.NormalizeOriginsDetailed(new[] { "*" });
        Assert.True(rejected);
        Assert.Empty(origins);
    }

    [Fact]
    public void IsCompanionCorsPath_OnlyGlassesRoutes()
    {
        Assert.True(CompanionWebCors.IsCompanionCorsPath("/ws"));
        Assert.True(CompanionWebCors.IsCompanionCorsPath("/api/stt"));
        Assert.True(CompanionWebCors.IsCompanionCorsPath("/health"));
        Assert.True(CompanionWebCors.IsCompanionCorsPath("/api/voice/health"));
        Assert.True(CompanionWebCors.IsCompanionCorsPath("/Health"));

        Assert.False(CompanionWebCors.IsCompanionCorsPath("/journals/books"));
        Assert.False(CompanionWebCors.IsCompanionCorsPath("/api/voice/last.wav"));
        Assert.False(CompanionWebCors.IsCompanionCorsPath("/api/companion/v1/messages"));
        Assert.False(CompanionWebCors.IsCompanionCorsPath("/tasks"));
    }

    [Fact]
    public void CorsPaths_MatchDocumentedGlassesSurface()
    {
        Assert.Equal(
            new[] { "/ws", "/api/stt", "/health", "/api/voice/health" },
            CompanionWebCors.CorsPaths);
    }
}
