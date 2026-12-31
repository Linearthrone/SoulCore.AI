// Connection settings for the owner's own SoulCore Host.
//
// The Host binds loopback only (SEC-004), so a phone reaches it through
// Tailscale serve — see docs/runbooks/tailscale-serve-soulcore.md. The glasses
// app therefore cannot ship a default server; the owner types their own base
// URL on the phone-side settings screen and it is stored on the device.

/** Shared operator <-> Victoria conversation ("One Thread"). */
export const ONE_THREAD_SESSION_ID = 'presence-local'

/** Storage key used with the Even App bridge and the WebView localStorage fallback. */
export const SETTINGS_STORAGE_KEY = 'soulcore.glasses.settings'

export interface SoulCoreSettings {
  /** Base URL of SoulCore.Host, e.g. `https://kaia-reimagined.tailbf9ec2.ts.net:8443`. */
  serverUrl: string
  /** `SOULCORE_COMPANION_API_TOKEN`. Empty when the Host runs without a token. */
  token: string
  /** Conversation the glasses join. Defaults to One Thread so desk, phone and glasses agree. */
  sessionId: string
}

export const DEFAULT_SETTINGS: SoulCoreSettings = {
  serverUrl: '',
  token: '',
  sessionId: ONE_THREAD_SESSION_ID,
}

/** Accepts `host:port` as well as a full URL, and drops any trailing slash. */
export function normalizeServerUrl(raw: string): string {
  const trimmed = (raw ?? '').trim()
  if (!trimmed) return ''
  const withScheme = /^[a-z][a-z0-9+.-]*:\/\//i.test(trimmed) ? trimmed : `http://${trimmed}`
  try {
    const url = new URL(withScheme)
    const path = url.pathname.replace(/\/+$/, '')
    return `${url.protocol}//${url.host}${path}`
  } catch {
    return withScheme.replace(/\/+$/, '')
  }
}

export function parseSettings(raw: string | null | undefined): SoulCoreSettings {
  if (!raw) return { ...DEFAULT_SETTINGS }
  try {
    const parsed = JSON.parse(raw) as Partial<SoulCoreSettings>
    return {
      serverUrl: normalizeServerUrl(String(parsed.serverUrl ?? '')),
      token: String(parsed.token ?? '').trim(),
      sessionId: String(parsed.sessionId ?? '').trim() || ONE_THREAD_SESSION_ID,
    }
  } catch {
    return { ...DEFAULT_SETTINGS }
  }
}

export function serializeSettings(settings: SoulCoreSettings): string {
  return JSON.stringify({
    serverUrl: normalizeServerUrl(settings.serverUrl),
    token: settings.token.trim(),
    sessionId: settings.sessionId.trim() || ONE_THREAD_SESSION_ID,
  })
}

export function isConfigured(settings: SoulCoreSettings): boolean {
  return normalizeServerUrl(settings.serverUrl).length > 0
}

export function httpUrl(settings: SoulCoreSettings, path: string): string {
  const base = normalizeServerUrl(settings.serverUrl)
  if (!base) throw new Error('SoulCore server URL is not set')
  return base + (path.startsWith('/') ? path : `/${path}`)
}

/**
 * WebSocket URL for `/ws`.
 *
 * The browser WebSocket API cannot set request headers, so the companion token
 * travels as a query parameter. `SoulCore.Host` accepts `?token=` on the `/ws`
 * upgrade only (see `CompanionWsAuth.Evaluate(..., allowQueryToken: true)`);
 * every HTTP endpoint still requires the header.
 */
export function wsUrl(settings: SoulCoreSettings): string {
  const base = normalizeServerUrl(settings.serverUrl)
  if (!base) throw new Error('SoulCore server URL is not set')
  const wsBase = base.replace(/^http:/i, 'ws:').replace(/^https:/i, 'wss:')
  const token = settings.token.trim()
  return token ? `${wsBase}/ws?token=${encodeURIComponent(token)}` : `${wsBase}/ws`
}

/** Strips the token before a URL reaches a log line or the on-screen status. */
export function redactUrl(url: string): string {
  return url.replace(/([?&]token=)[^&]*/gi, '$1[redacted]')
}

/** `Authorization: Bearer` is the Host's preferred companion header. */
export function authHeaders(settings: SoulCoreSettings): Record<string, string> {
  const token = settings.token.trim()
  return token ? { Authorization: `Bearer ${token}` } : {}
}
