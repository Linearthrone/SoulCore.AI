using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SoulCore.Adapters.Ws;
using SoulCore.Config;
using SoulCore.Host.Hosting;
using SoulCore.Host.Ws;

namespace SoulCore.Host.Voice;

public static class VoiceApiEndpoints
{
    public static IEndpointRouteBuilder MapVoiceApi(this IEndpointRouteBuilder app)
    {
        // GLS-1: glasses PTT is cross-origin; require the companion token whenever one is configured.
        app.MapPost("/api/stt", async (HttpRequest request, ISttClient stt, IOptions<VoiceOptions> options) =>
        {
            if (!options.Value.Enabled)
                return Results.Json(new { ok = false, error = "voice disabled" }, statusCode: 503);
            if (!options.Value.HasApiKey)
                return Results.Json(new { ok = false, error = "SONIOX_API_KEY not configured" }, statusCode: 503);

            if (!request.HasFormContentType)
                return Results.BadRequest(new { ok = false, error = "expected multipart form with 'audio' or 'file'" });

            var form = await request.ReadFormAsync().ConfigureAwait(false);
            var file = form.Files.GetFile("audio") ?? form.Files.GetFile("file");
            if (file is null || file.Length == 0)
                return Results.BadRequest(new { ok = false, error = "missing audio file" });

            await using var ms = new MemoryStream();
            await file.CopyToAsync(ms).ConfigureAwait(false);
            var bytes = ms.ToArray();

            try
            {
                var text = await stt.TranscribeAsync(bytes, file.FileName, request.HttpContext.RequestAborted)
                    .ConfigureAwait(false);
                return Results.Json(new { ok = true, text, provider = "soniox" });
            }
            catch (Exception ex)
            {
                return Results.Json(new { ok = false, error = ex.Message }, statusCode: 502);
            }
        })
            .AddEndpointFilter(CompanionSttAuthFilter)
            .RequireCompanionCors();

        app.MapGet("/api/voice/last.wav", (IVoiceSpeakService voice) =>
        {
            var wav = voice.LastWav;
            if (wav is null || wav.Length == 0)
                return Results.NotFound();
            return Results.File(wav, "audio/wav", "last.wav");
        });

        app.MapGet("/api/voice/health", (IOptions<VoiceOptions> options) =>
        {
            var opts = options.Value;
            var keyOk = opts.HasApiKey;
            return Results.Json(new
            {
                enabled = opts.Enabled,
                provider = "soniox",
                apiKeyConfigured = keyOk,
                stt = new
                {
                    url = opts.SttWsUrl,
                    asyncModel = opts.SttAsyncModel,
                    realtimeModel = opts.SttRealtimeModel,
                    ok = opts.Enabled && keyOk
                },
                tts = new
                {
                    url = opts.TtsWsUrl,
                    model = opts.TtsModel,
                    voice = opts.DefaultVoice,
                    ok = opts.Enabled && keyOk
                },
                playOnHostSpeakers = opts.PlayOnHostSpeakers,
                playInUnreal = opts.PlayInUnreal
            });
        }).RequireCompanionCors();

        return app;
    }

    /// <summary>
    /// Same fail-closed companion token gate as <c>/ws</c> / companion HTTP (header-only).
    /// Applied before CORS exposure so cross-origin STT is never anonymous when a token is set.
    /// </summary>
    internal static async ValueTask<object?> CompanionSttAuthFilter(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var config = http.RequestServices.GetService<IConfiguration>();
        var token = CompanionWsAuth.ResolveConfiguredToken(config);
        var outcome = CompanionWsAuth.Evaluate(http.Request, token);
        if (outcome is CompanionWsAuth.AuthOutcome.Missing or CompanionWsAuth.AuthOutcome.Invalid)
        {
            var logger = http.RequestServices
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger("SoulCore.Host.Voice.Stt.Auth");
            logger.LogWarning(
                "STT rejected ({Safe})",
                CompanionWsAuth.FormatLogSafe(outcome, CompanionWsAuth.DescribeHeaderSource(http.Request)));
            return Results.Unauthorized();
        }

        return await next(context).ConfigureAwait(false);
    }
}
