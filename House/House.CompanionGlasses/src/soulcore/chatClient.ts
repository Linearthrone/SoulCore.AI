import {
  FrameType,
  chatSendFrame,
  deltaText,
  errorMessage,
  parseFrame,
  payloadString,
  type SoulCoreFrame,
} from './frames.ts'
import { redactUrl, wsUrl, type SoulCoreSettings } from './settings.ts'

export type ConnectionState = 'idle' | 'connecting' | 'connected' | 'disconnected' | 'failed'

export interface ChatClientHandlers {
  onConnectionState?(state: ConnectionState, detail: string): void
  /** Cumulative reply text so far (SoulCore sends prefixes, not fragments). */
  onDelta?(text: string, frameId: string): void
  onDone?(text: string, frame: SoulCoreFrame): void
  /** Host activity line: "Thinking", "Reading the desk", … */
  onPresence?(activity: string, state: string): void
  onError?(message: string, frameId: string): void
}

const RECONNECT_DELAYS_MS = [1000, 2000, 4000, 8000, 15000]

/**
 * Chat transport for `SoulCore.Host` `/ws`.
 *
 * Outbound `chat.send`; inbound `chat.delta` / `chat.done` / `presence.status`
 * / `error`. A `chat.done` that matches no outbound frame is a proactive push
 * from the Host and is surfaced the same way.
 */
export class VictoriaChatClient {
  private socket: WebSocket | null = null
  private settings: SoulCoreSettings
  private readonly handlers: ChatClientHandlers
  private reconnectTimer: ReturnType<typeof setTimeout> | null = null
  private attempt = 0
  private closedByUs = false
  /** Bumped on every connect/disconnect so stale socket events are ignored. */
  private generation = 0
  private connectInFlight = false

  state: ConnectionState = 'idle'
  lastDetail = ''

  constructor(settings: SoulCoreSettings, handlers: ChatClientHandlers = {}) {
    this.settings = settings
    this.handlers = handlers
  }

  get connected(): boolean {
    return this.state === 'connected' && this.socket?.readyState === WebSocket.OPEN
  }

  /** Reconnects against the new settings; safe to call when nothing is open. */
  updateSettings(settings: SoulCoreSettings): void {
    this.settings = settings
    this.disconnect()
    this.connect()
  }

  connect(): void {
    if (this.connectInFlight) return
    this.connectInFlight = true
    try {
      this.closedByUs = false
      this.clearReconnect()
      this.disposeSocket(/* intentional */ true)

      let endpoint: string
      try {
        endpoint = wsUrl(this.settings)
      } catch (err) {
        this.setState('failed', (err as Error).message)
        return
      }

      this.setState('connecting', `Connecting ${redactUrl(endpoint)}`)

      const generation = ++this.generation
      let socket: WebSocket
      try {
        socket = new WebSocket(endpoint)
      } catch (err) {
        this.setState('failed', `WebSocket refused: ${(err as Error).message}`)
        this.scheduleReconnect()
        return
      }
      this.socket = socket

      socket.onopen = () => {
        if (generation !== this.generation || this.socket !== socket) return
        this.attempt = 0
        this.setState('connected', `Connected to ${redactUrl(endpoint)}`)
      }

      socket.onmessage = event => {
        if (generation !== this.generation || this.socket !== socket) return
        if (typeof event.data !== 'string') return
        const frame = parseFrame(event.data)
        if (frame) this.dispatch(frame)
      }

      socket.onerror = () => {
        if (generation !== this.generation || this.socket !== socket) return
        // The browser hides the reason; onclose carries the usable detail.
        this.lastDetail = `WebSocket error on ${redactUrl(endpoint)}`
      }

      socket.onclose = event => {
        if (generation !== this.generation || this.socket !== socket) {
          // Replaced or disposed — do not flip the live connection's state.
          return
        }
        this.socket = null
        if (this.closedByUs) {
          this.setState('disconnected', 'Disconnected')
          return
        }
        const reason =
          event.code === 1006
            ? 'Host unreachable, or it rejected the companion token (HTTP 401).'
            : `Host closed the socket (${event.code}).`
        this.setState('disconnected', reason)
        this.scheduleReconnect()
      }
    } finally {
      this.connectInFlight = false
    }
  }

  disconnect(): void {
    this.closedByUs = true
    this.clearReconnect()
    this.generation += 1
    this.disposeSocket(/* intentional */ true)
    if (this.state !== 'disconnected' && this.state !== 'idle') {
      this.setState('disconnected', 'Disconnected')
    }
  }

  /** @returns the frame id, so the caller can tie replies back to its own turn. */
  send(text: string): string {
    const socket = this.socket
    if (!socket || socket.readyState !== WebSocket.OPEN) {
      throw new Error(this.lastDetail || 'Not connected to SoulCore')
    }
    const frame = chatSendFrame(text, this.settings.sessionId)
    socket.send(JSON.stringify(frame))
    return frame.id
  }

  private disposeSocket(intentional: boolean): void {
    const socket = this.socket
    this.socket = null
    if (!socket) return
    socket.onopen = null
    socket.onmessage = null
    socket.onerror = null
    socket.onclose = null
    try {
      if (
        socket.readyState === WebSocket.CONNECTING ||
        socket.readyState === WebSocket.OPEN
      ) {
        socket.close(1000, intentional ? 'client close' : 'replaced')
      }
    } catch {
      // close on a already-closing socket is fine to ignore
    }
  }

  private dispatch(frame: SoulCoreFrame): void {
    switch (frame.type) {
      case FrameType.ChatDelta:
        this.handlers.onDelta?.(deltaText(frame), frame.id)
        break
      case FrameType.ChatDone:
        this.handlers.onDone?.(payloadString(frame, 'text'), frame)
        break
      case FrameType.PresenceStatus:
        this.handlers.onPresence?.(payloadString(frame, 'activity'), payloadString(frame, 'state'))
        break
      case FrameType.Error:
        this.handlers.onError?.(errorMessage(frame), frame.id)
        break
      default:
        break
    }
  }

  private scheduleReconnect(): void {
    if (this.closedByUs || this.reconnectTimer !== null) return
    const delay = RECONNECT_DELAYS_MS[Math.min(this.attempt, RECONNECT_DELAYS_MS.length - 1)]
    this.attempt += 1
    this.reconnectTimer = setTimeout(() => {
      this.reconnectTimer = null
      this.connect()
    }, delay)
  }

  private clearReconnect(): void {
    if (this.reconnectTimer === null) return
    clearTimeout(this.reconnectTimer)
    this.reconnectTimer = null
  }

  private setState(state: ConnectionState, detail: string): void {
    this.state = state
    this.lastDetail = detail
    this.handlers.onConnectionState?.(state, detail)
  }
}
