import { authHeaders, httpUrl, type SoulCoreSettings } from './settings.ts'

/**
 * `POST /api/stt` on SoulCore.Host: multipart form with an `audio` file, which
 * the Host forwards to its configured Soniox async model and answers with
 * `{ ok, text, provider }` or `{ ok: false, error }`.
 */
export async function transcribe(
  settings: SoulCoreSettings,
  wav: Uint8Array,
  signal?: AbortSignal,
): Promise<string> {
  const form = new FormData()
  form.append('audio', new Blob([wav.slice().buffer], { type: 'audio/wav' }), 'glasses-ptt.wav')

  const response = await fetch(httpUrl(settings, '/api/stt'), {
    method: 'POST',
    headers: authHeaders(settings),
    body: form,
    signal,
  })

  const body = (await response.json().catch(() => null)) as
    | { ok?: boolean; text?: string; error?: string }
    | null

  if (!response.ok || !body?.ok) {
    throw new Error(body?.error ?? `STT failed (HTTP ${response.status})`)
  }
  return (body.text ?? '').trim()
}

export interface HostHealth {
  status: string
  version: string
  wsUrl: string
  inferenceModel: string
  voiceReady: boolean
}

/** Reachability probe for the settings screen. `/health` needs no companion token. */
export async function probeHost(
  settings: SoulCoreSettings,
  signal?: AbortSignal,
): Promise<HostHealth> {
  const response = await fetch(httpUrl(settings, '/health'), {
    headers: authHeaders(settings),
    signal,
  })
  if (!response.ok) throw new Error(`Host answered HTTP ${response.status}`)
  const body = (await response.json()) as Record<string, any>

  let voiceReady = false
  try {
    const voice = await fetch(httpUrl(settings, '/api/voice/health'), {
      headers: authHeaders(settings),
      signal,
    })
    if (voice.ok) {
      const voiceBody = (await voice.json()) as { enabled?: boolean; apiKeyConfigured?: boolean }
      voiceReady = Boolean(voiceBody.enabled && voiceBody.apiKeyConfigured)
    }
  } catch {
    voiceReady = false
  }

  return {
    status: String(body.status ?? 'unknown'),
    version: String(body.version ?? ''),
    wsUrl: String(body.ws?.url ?? ''),
    inferenceModel: String(body.inference?.model ?? ''),
    voiceReady,
  }
}
