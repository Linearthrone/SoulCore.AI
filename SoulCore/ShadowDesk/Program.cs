using System.Security.Cryptography;
using System.Text;
using ShadowDesk;

var token = Environment.GetEnvironmentVariable("SHADOW_DESK_TOKEN")?.Trim() ?? "";
if (token.Length < 32)
{
    Console.Error.WriteLine("SHADOW_DESK_TOKEN must be at least 32 characters.");
    return 1;
}

var projectFile = FirstNonEmpty(
    Environment.GetEnvironmentVariable("SHADOW_DESK_PROJECT_FILE"),
    @"C:\Users\Shadow\housevictoria\MyProject.uproject");
var editorExe = FirstNonEmpty(
    Environment.GetEnvironmentVariable("SHADOW_DESK_EDITOR_EXE"),
    @"C:\Program Files\Epic Games\UE_5.8\Engine\Binaries\Win64\UnrealEditor.exe");

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://0.0.0.0:8091");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddSingleton(new ShadowDeskSession(projectFile, editorExe));

var app = builder.Build();
app.Use(async (ctx, next) =>
{
    if (HttpMethods.IsGet(ctx.Request.Method)
        && ctx.Request.Path.Equals("/health", StringComparison.OrdinalIgnoreCase))
    {
        await next().ConfigureAwait(false);
        return;
    }

    var header = ctx.Request.Headers.Authorization.ToString();
    if (!BearerMatches(header, token))
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    await next().ConfigureAwait(false);
});

app.MapGet("/health", () => Results.Json(new { ok = true, service = "shadow-desk" }));
app.MapPost("/v1/screenshot", (ShadowDeskSession desk) => desk.Screenshot().ToResult());
app.MapPost("/v1/windows", (ShadowDeskSession desk) => desk.Windows().ToResult());
app.MapPost("/v1/focus", (ShadowDeskSession desk, FocusBody? body) => desk.Focus(body?.Title).ToResult());
app.MapPost("/v1/open-editor", (ShadowDeskSession desk) => desk.OpenEditor().ToResult());
app.MapPost("/v1/click", (ShadowDeskSession desk, ClickBody body) =>
    desk.Click(body.X, body.Y, body.Button, body.Clicks ?? 1).ToResult());
app.MapPost("/v1/drag", (ShadowDeskSession desk, DragBody body) =>
    desk.Drag(body.X1, body.Y1, body.X2, body.Y2, body.Button).ToResult());
app.MapPost("/v1/scroll", (ShadowDeskSession desk, ScrollBody body) =>
    desk.Scroll(body.X, body.Y, body.DeltaY, body.DeltaX).ToResult());
app.MapPost("/v1/type", (ShadowDeskSession desk, TypeBody body) => desk.Type(body.Text).ToResult());
app.MapPost("/v1/key", (ShadowDeskSession desk, KeyBody body) => desk.Key(body.Key).ToResult());

Console.WriteLine("http://house-victoria:8091");
app.Run();
return 0;

static string FirstNonEmpty(string? value, string fallback) =>
    string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

static bool BearerMatches(string header, string expected)
{
    const string prefix = "Bearer ";
    if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        return false;
    var presented = header[prefix.Length..].Trim();
    var a = Encoding.UTF8.GetBytes(presented);
    var b = Encoding.UTF8.GetBytes(expected);
    return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
}

internal sealed record FocusBody(string? Title);
internal sealed record ClickBody(int X, int Y, string? Button, int? Clicks);
internal sealed record DragBody(int X1, int Y1, int X2, int Y2, string? Button);
internal sealed record ScrollBody(int X, int Y, int DeltaY, int DeltaX);
internal sealed record TypeBody(string? Text);
internal sealed record KeyBody(string? Key);
