using System.Net.WebSockets;
using System.Text;
using Microsoft.Extensions.Logging;
using SoulCore.Adapters.Ws;
using SoulCore.Protocol;

namespace SoulCore.Host.Ws;

/// <summary>
/// WebSocket session loop: handshake, frame receive, route to focused handlers.
/// </summary>
public sealed class ChatWebSocketSessionRunner
{
    private readonly PresenceWsHub _hub;
    private readonly EmotionSnapshotSender _emotionSnapshot;
    private readonly ChatSendHandler _chatSend;
    private readonly EmotionCorrectHandler _emotionCorrect;
    private readonly LoopTickHandler _loopTick;
    private readonly VoiceCallHandler _voiceCall;
    private readonly ILogger<ChatWebSocketSessionRunner> _logger;

    public ChatWebSocketSessionRunner(
        PresenceWsHub hub,
        EmotionSnapshotSender emotionSnapshot,
        ChatSendHandler chatSend,
        EmotionCorrectHandler emotionCorrect,
        LoopTickHandler loopTick,
        VoiceCallHandler voiceCall,
        ILogger<ChatWebSocketSessionRunner> logger)
    {
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _emotionSnapshot = emotionSnapshot ?? throw new ArgumentNullException(nameof(emotionSnapshot));
        _chatSend = chatSend ?? throw new ArgumentNullException(nameof(chatSend));
        _emotionCorrect = emotionCorrect ?? throw new ArgumentNullException(nameof(emotionCorrect));
        _loopTick = loopTick ?? throw new ArgumentNullException(nameof(loopTick));
        _voiceCall = voiceCall ?? throw new ArgumentNullException(nameof(voiceCall));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task RunAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var sessionId = _hub.Register(socket);
        _logger.LogInformation("WS session {SessionId} accepted", sessionId);
        var chatSerial = new SemaphoreSlim(1, 1);
        var inflight = new List<Task>();

        try
        {
            await WsFrameSender.SendFrameAsync(
                socket,
                SoulCoreFrame.Create(
                    SoulCoreFrameTypes.PresenceStatus,
                    new { alive = true, warm = true, phase = 1 }),
                cancellationToken).ConfigureAwait(false);

            await _emotionSnapshot.SendAsync(socket, correlationId: null, cancellationToken)
                .ConfigureAwait(false);

            var buffer = new byte[64 * 1024];
            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await DrainChatAsync(inflight).ConfigureAwait(false);
                        await socket.CloseAsync(
                            WebSocketCloseStatus.NormalClosure,
                            "bye",
                            CancellationToken.None).ConfigureAwait(false);
                        return;
                    }

                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text)
                    continue;

                var json = Encoding.UTF8.GetString(ms.ToArray());
                await HandleTextAsync(socket, json, sessionId, chatSerial, inflight, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            await DrainChatAsync(inflight).ConfigureAwait(false);
            chatSerial.Dispose();
            WsFrameSender.ReleaseSocket(socket);
            _hub.Unregister(sessionId);
            _logger.LogInformation("WS session {SessionId} closed", sessionId);
        }
    }

    private async Task HandleTextAsync(
        WebSocket socket,
        string json,
        Guid connectionSessionId,
        SemaphoreSlim chatSerial,
        List<Task> inflight,
        CancellationToken cancellationToken)
    {
        if (!SoulCoreFrame.TryParse(json, out var frame) || frame is null)
        {
            await WsFrameSender.SendFrameAsync(
                socket,
                SoulCoreFrame.Create(
                    SoulCoreFrameTypes.Error,
                    new { code = "frame.invalid", message = "Expected SoulCore JSON envelope {v,type,id,ts,payload}" }),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        switch (frame.Type)
        {
            case SoulCoreFrameTypes.Ping:
                await WsFrameSender.SendFrameAsync(
                    socket,
                    SoulCoreFrame.Create(SoulCoreFrameTypes.Pong, new { }, id: frame.Id),
                    cancellationToken).ConfigureAwait(false);
                break;

            case SoulCoreFrameTypes.ChatSend:
                // Keep the receive loop free so barge-in, flush, and mic audio
                // can arrive while inference / Call TTS is still running.
                inflight.Add(RunChatTurnAsync(socket, frame, connectionSessionId, chatSerial, cancellationToken));
                break;

            case SoulCoreFrameTypes.EmotionCorrect:
                await _emotionCorrect.HandleAsync(socket, frame, cancellationToken).ConfigureAwait(false);
                break;

            case SoulCoreFrameTypes.LoopTick:
                await _loopTick.HandleAsync(socket, frame, cancellationToken).ConfigureAwait(false);
                break;

            case SoulCoreFrameTypes.VoiceCallStart:
                await _voiceCall.HandleStartAsync(socket, frame, connectionSessionId, cancellationToken)
                    .ConfigureAwait(false);
                break;

            case SoulCoreFrameTypes.VoiceCallAudio:
                await _voiceCall.HandleAudioAsync(socket, frame, connectionSessionId, cancellationToken)
                    .ConfigureAwait(false);
                break;

            case SoulCoreFrameTypes.VoiceCallEnd:
                await _voiceCall.HandleEndAsync(socket, frame, connectionSessionId, cancellationToken)
                    .ConfigureAwait(false);
                break;

            case SoulCoreFrameTypes.VoiceCallFlush:
                await _voiceCall.HandleFlushAsync(socket, frame, connectionSessionId, cancellationToken)
                    .ConfigureAwait(false);
                break;

            case SoulCoreFrameTypes.VoiceCallBargeIn:
                await _voiceCall.HandleBargeInAsync(socket, frame, connectionSessionId, cancellationToken)
                    .ConfigureAwait(false);
                break;

            default:
                await WsFrameSender.SendFrameAsync(
                    socket,
                    SoulCoreFrame.Create(
                        SoulCoreFrameTypes.Error,
                        new { code = "frame.unsupported", message = $"Unsupported type '{frame.Type}'" },
                        id: frame.Id),
                    cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private async Task RunChatTurnAsync(
        WebSocket socket,
        SoulCoreFrame frame,
        Guid connectionSessionId,
        SemaphoreSlim chatSerial,
        CancellationToken cancellationToken)
    {
        await chatSerial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _chatSend.HandleAsync(socket, frame, connectionSessionId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            /* session closing */
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "chat.send failed for session {SessionId}", connectionSessionId);
        }
        finally
        {
            chatSerial.Release();
        }
    }

    private static async Task DrainChatAsync(List<Task> inflight)
    {
        Task[] pending;
        lock (inflight)
            pending = inflight.ToArray();
        if (pending.Length == 0)
            return;
        try
        {
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
        catch
        {
            /* individual turns already logged */
        }
    }
}
