// SoulCore WebSocket envelope — mirrors `SoulCore.Protocol.SoulCoreFrame` and
// the Kotlin port in House.CompanionAndroid.
//
//   { "v": 1, "type": "…", "id": "…", "ts": "…", "payload": { … } }

export const PROTOCOL_VERSION = 1

export const FrameType = {
  ChatSend: 'chat.send',
  ChatDelta: 'chat.delta',
  ChatDone: 'chat.done',
  PresenceStatus: 'presence.status',
  EmotionSnapshot: 'emotion.snapshot',
  Error: 'error',
  Ping: 'ping',
  Pong: 'pong',
} as const

export interface SoulCoreFrame {
  v: number
  type: string
  id: string
  ts: string
  payload?: Record<string, unknown>
}

export function newFrameId(): string {
  const bytes = new Uint8Array(16)
  crypto.getRandomValues(bytes)
  return Array.from(bytes, b => b.toString(16).padStart(2, '0')).join('')
}

export function createFrame(
  type: string,
  payload?: Record<string, unknown>,
  id: string = newFrameId(),
): SoulCoreFrame {
  return { v: PROTOCOL_VERSION, type, id, ts: new Date().toISOString(), payload }
}

export function chatSendFrame(text: string, sessionId: string): SoulCoreFrame {
  const payload: Record<string, unknown> = { text }
  if (sessionId.trim()) payload.sessionId = sessionId.trim()
  return createFrame(FrameType.ChatSend, payload)
}

export function parseFrame(raw: string): SoulCoreFrame | null {
  try {
    const root = JSON.parse(raw) as Record<string, unknown>
    const type = typeof root.type === 'string' ? root.type.trim() : ''
    if (!type) return null
    const payload =
      root.payload && typeof root.payload === 'object' && !Array.isArray(root.payload)
        ? (root.payload as Record<string, unknown>)
        : undefined
    return {
      v: typeof root.v === 'number' ? root.v : PROTOCOL_VERSION,
      type,
      id: typeof root.id === 'string' ? root.id : '',
      ts: typeof root.ts === 'string' ? root.ts : '',
      payload,
    }
  } catch {
    return null
  }
}

export function payloadString(frame: SoulCoreFrame, key: string): string {
  const value = frame.payload?.[key]
  return typeof value === 'string' ? value : ''
}

/**
 * A `chat.delta` carries the whole reply so far, not the new fragment, so the
 * latest delta replaces the previous one instead of being appended to it.
 */
export function deltaText(frame: SoulCoreFrame): string {
  return payloadString(frame, 'text')
}

export function errorMessage(frame: SoulCoreFrame): string {
  const code = payloadString(frame, 'code')
  const message = payloadString(frame, 'message')
  if (code && message) return `${code}: ${message}`
  return message || code || 'unknown error'
}
