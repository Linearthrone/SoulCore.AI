using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SoulCore.Config;

namespace SoulCore.Host.Voice;

public sealed class SonioxRealtimeSttSessionFactory : IRealtimeSttSessionFactory
{
    private readonly IOptions<VoiceOptions> _options;
    private readonly ILoggerFactory _loggerFactory;

    public SonioxRealtimeSttSessionFactory(IOptions<VoiceOptions> options, ILoggerFactory loggerFactory)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
    }

    public async Task<IRealtimeSttSession> StartAsync(
        Func<string, bool, CancellationToken, Task> onTranscript,
        CancellationToken cancellationToken = default)
    {
        var session = new SonioxRealtimeSttSession(
            _options.Value,
            onTranscript,
            _loggerFactory.CreateLogger<SonioxRealtimeSttSession>());
        await session.ConnectAsync(cancellationToken).ConfigureAwait(false);
        return session;
    }
}

/// <summary>PROP-21: Call-mode Soniox realtime STT over WebSocket.</summary>
public sealed class SonioxRealtimeSttSession : IRealtimeSttSession
{
    private readonly VoiceOptions _options;
    private readonly Func<string, bool, CancellationToken, Task> _onTranscript;
    private readonly ILogger _logger;
    private readonly ClientWebSocket _ws = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly SonioxUtteranceAccumulator _utterance;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private Task? _receiveLoop;
    private Task? _silenceLoop;
    private TaskCompletionSource<bool>? _finalizeWait;
    private bool _started;

    public SonioxRealtimeSttSession(
        VoiceOptions options,
        Func<string, bool, CancellationToken, Task> onTranscript,
        ILogger logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _onTranscript = onTranscript ?? throw new ArgumentNullException(nameof(onTranscript));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _utterance = new SonioxUtteranceAccumulator(
            TimeSpan.FromMilliseconds(Math.Max(200, _options.SttUtteranceSilenceMs)));
    }

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (!_options.HasApiKey)
            throw new InvalidOperationException("Voice:ApiKey / SONIOX_API_KEY is not configured");

        _ws.Options.SetRequestHeader("Authorization", "Bearer " + _options.ApiKey.Trim());
        await _ws.ConnectAsync(new Uri(_options.SttWsUrl), cancellationToken).ConfigureAwait(false);

        var start = JsonSerializer.Serialize(new
        {
            model = _options.SttRealtimeModel,
            audio_format = "auto",
            language_hints = new[] { "en" },
            enable_endpoint_detection = true
        });
        var bytes = Encoding.UTF8.GetBytes(start);
        await SendLockedAsync(bytes, WebSocketMessageType.Text, cancellationToken).ConfigureAwait(false);
        _started = true;
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_cts.Token), CancellationToken.None);
        _silenceLoop = Task.Run(() => SilenceLoopAsync(_cts.Token), CancellationToken.None);
    }

    public async Task SendAudioAsync(ReadOnlyMemory<byte> pcmOrEncoded, CancellationToken cancellationToken = default)
    {
        if (!_started || _ws.State != WebSocketState.Open || pcmOrEncoded.Length == 0)
            return;
        await SendLockedAsync(pcmOrEncoded, WebSocketMessageType.Binary, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task FlushUtteranceAsync(CancellationToken cancellationToken = default)
    {
        // PTT release can beat Soniox's last finals. Ask the server to finalize
        // (session stays open) and wait for <fin> before dispatching.
        if (_started && _ws.State == WebSocketState.Open)
        {
            var wait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _finalizeWait = wait;
            try
            {
                // ~200ms of 16 kHz s16le silence so the model can close the utterance.
                var silence = new byte[16000 * 2 / 5];
                await SendLockedAsync(silence, WebSocketMessageType.Binary, cancellationToken)
                    .ConfigureAwait(false);
                var finalize = Encoding.UTF8.GetBytes("{\"type\":\"finalize\"}");
                await SendLockedAsync(finalize, WebSocketMessageType.Text, cancellationToken)
                    .ConfigureAwait(false);
                await wait.Task.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _logger.LogDebug("Soniox finalize wait timed out; flushing local accumulator");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                /* wait timed out via WaitAsync cancel from timeout token */
            }
            finally
            {
                if (ReferenceEquals(_finalizeWait, wait))
                    _finalizeWait = null;
            }
        }

        var text = _utterance.Flush();
        if (text is null)
            return;
        await EmitUtteranceAsync(text, cancellationToken).ConfigureAwait(false);
    }

    public async Task FinishAsync(CancellationToken cancellationToken = default)
    {
        // Whatever she already said belongs to this turn, even if Soniox never
        // reported the endpoint before the call ended.
        await FlushUtteranceAsync(cancellationToken).ConfigureAwait(false);

        if (_ws.State == WebSocketState.Open)
        {
            // Empty text frame ends the stream per Soniox docs.
            await SendLockedAsync(ReadOnlyMemory<byte>.Empty, WebSocketMessageType.Text, cancellationToken)
                .ConfigureAwait(false);
        }

        try
        {
            _cts.Cancel();
            if (_receiveLoop is not null)
                await Task.WhenAny(_receiveLoop, Task.Delay(2000, CancellationToken.None)).ConfigureAwait(false);
            if (_silenceLoop is not null)
                await Task.WhenAny(_silenceLoop, Task.Delay(500, CancellationToken.None)).ConfigureAwait(false);
        }
        catch
        {
            /* ignore */
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await FinishAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            /* ignore */
        }

        _cts.Dispose();
        _sendGate.Dispose();
        _ws.Dispose();
    }

    private async Task SendLockedAsync(
        ReadOnlyMemory<byte> payload,
        WebSocketMessageType type,
        CancellationToken cancellationToken)
    {
        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ws.State != WebSocketState.Open)
                return;
            await _ws.SendAsync(payload, type, true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    /// <summary>
    /// Soniox does not always send an endpoint marker (background noise, a trailing
    /// word clipped by the mic closing). A quiet gap closes the utterance instead.
    /// </summary>
    private async Task SilenceLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(200, ct).ConfigureAwait(false);
                var text = _utterance.TakeIfSilent(DateTimeOffset.UtcNow);
                if (text is not null)
                    await EmitUtteranceAsync(text, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            /* normal */
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Soniox utterance silence watch ended");
        }
    }

    private async Task EmitUtteranceAsync(string text, CancellationToken ct)
    {
        try
        {
            await _onTranscript(text, true, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            /* caller went away */
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Soniox utterance dispatch failed");
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (_ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await _ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                        return;
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text)
                    continue;

                var json = Encoding.UTF8.GetString(ms.ToArray());
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("tokens", out var tokens)
                    || tokens.ValueKind != JsonValueKind.Array)
                    continue;

                var parsed = new List<SonioxUtteranceAccumulator.Token>();
                foreach (var t in tokens.EnumerateArray())
                {
                    var piece = t.TryGetProperty("text", out var tt) ? tt.GetString() ?? "" : "";
                    var isFinal = t.TryGetProperty("is_final", out var f) && f.ValueKind == JsonValueKind.True;
                    parsed.Add(new SonioxUtteranceAccumulator.Token(piece, isFinal));
                }

                // One chat turn per utterance: finals are held until Soniox's endpoint
                // marker, a quiet gap, or push-to-talk release.
                var update = _utterance.Ingest(parsed, DateTimeOffset.UtcNow);
                if (update.Utterance is { } utterance)
                    await EmitUtteranceAsync(utterance, ct).ConfigureAwait(false);
                else if (update.Partial is { } partial)
                    await _onTranscript(partial, false, ct).ConfigureAwait(false);

                foreach (var token in parsed)
                {
                    if (SonioxUtteranceAccumulator.IsTurnMarker(token.Text)
                        && (token.Text ?? string.Empty).Trim()
                            .Equals(SonioxUtteranceAccumulator.StreamFinishedMarker, StringComparison.Ordinal))
                    {
                        _finalizeWait?.TrySetResult(true);
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            /* normal */
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Soniox realtime STT receive ended");
        }
    }
}
