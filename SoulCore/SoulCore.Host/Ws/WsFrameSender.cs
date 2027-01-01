using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using SoulCore.Protocol;

namespace SoulCore.Host.Ws;

internal static class WsFrameSender
{
    private static readonly ConcurrentDictionary<WebSocket, SemaphoreSlim> SendGates = new();

    internal static async Task SendFrameAsync(
        WebSocket socket,
        SoulCoreFrame frame,
        CancellationToken cancellationToken)
    {
        if (socket.State != WebSocketState.Open)
            return;

        var gate = SendGates.GetOrAdd(socket, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (socket.State != WebSocketState.Open)
                return;

            var bytes = Encoding.UTF8.GetBytes(frame.ToJson());
            await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    internal static void ReleaseSocket(WebSocket socket)
    {
        if (SendGates.TryRemove(socket, out var gate))
            gate.Dispose();
    }
}
