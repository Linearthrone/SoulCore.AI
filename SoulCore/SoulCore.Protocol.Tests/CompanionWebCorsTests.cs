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
    public void NormalizeOrigins_KeepsWildcardAndOrder()
    {
        Assert.Equal(
            new[] { "http://127.0.0.1:5173", CompanionWebCors.AnyOrigin },
            CompanionWebCors.NormalizeOrigins(new[] { "http://127.0.0.1:5173", "*" }));
    }
}
