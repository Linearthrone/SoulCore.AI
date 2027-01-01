import {
  AudioInputSource,
  OsEventTypeList,
  waitForEvenAppBridge,
  type EvenAppBridge,
} from '@evenrealities/even_hub_sdk'
import { PttRecorder } from './audio/wav.ts'
import { GlassesDisplay } from './glasses/display.ts'
import { VictoriaChatClient, type ConnectionState } from './soulcore/chatClient.ts'
import {
  SETTINGS_STORAGE_KEY,
  isConfigured,
  normalizeServerUrl,
  parseSettings,
  type SoulCoreSettings,
} from './soulcore/settings.ts'
import { loadSettings, saveSettings, saveSettingsLocal } from './soulcore/storage.ts'
import { probeHost, transcribe } from './soulcore/stt.ts'
import { mountPanel, type Panel, type Tone } from './ui/panel.ts'

type AppState = 'offline' | 'ready' | 'listening' | 'transcribing' | 'thinking' | 'reading' | 'error'

/** Under ~0.4s of PCM is a mis-tap rather than a sentence. */
const MIN_SPEECH_BYTES = 12800

/** A long-press release can be followed by a stray tap; swallow it. */
const TAP_SUPPRESS_MS = 600

/** Repaginating on every 48-char delta is wasted work on a BLE display. */
const STREAM_THROTTLE_MS = 350

/** The bridge only exists in the Even App WebView and the simulator. */
const BRIDGE_TIMEOUT_MS = 3000

/** Give up waiting for chat.done so PTT is not stuck forever. */
const REPLY_TIMEOUT_MS = 45_000

const WELCOME =
  'Victoria Lens\n\n' +
  'Tap the temple to talk, tap again to send.\n' +
  'Hold to push-to-talk. Swipe to page. Double-tap to exit.'

let settings: SoulCoreSettings = readLocalSettings()
let state: AppState = 'offline'
let activity = ''
let errorText = ''
let streamTimer: ReturnType<typeof setTimeout> | null = null
let pendingStream: string | null = null
let listeningTicker: ReturnType<typeof setInterval> | null = null
let replyTimer: ReturnType<typeof setTimeout> | null = null
let suppressTapUntil = 0
let unsubscribeEvents: (() => void) | null = null
let cleanedUp = false

/** Serializes mic open/close so release-during-open and double-stop are safe. */
let micTransition: Promise<void> = Promise.resolve()
let micOpening = false
let stopWhileOpening = false
let micClosing = false

const recorder = new PttRecorder()
let display: GlassesDisplay | null = null
let bridge: EvenAppBridge | null = null

const panel: Panel = mountPanel(settings, {
  onSave: async next => {
    if (isTurnBusy()) {
      await cancelActiveTurn('Settings changed — previous turn cancelled.')
    }

    settings = {
      serverUrl: normalizeServerUrl(next.serverUrl),
      token: next.token.trim(),
      sessionId: next.sessionId.trim(),
    }
    if (bridge) await saveSettings(bridge, settings)
    else saveSettingsLocal(settings)
    panel.log(`Saved ${settings.serverUrl || '(no server URL)'}`)
    chat.updateSettings(settings)
    setState(isConfigured(settings) ? 'ready' : 'offline')
  },

  onTest: async () => {
    const candidate = panel.readSettings()
    if (!isConfigured(candidate)) {
      panel.setHealth('error', 'Enter a server URL first')
      return
    }
    panel.setHealth('busy', 'Testing…')
    try {
      const health = await probeHost(candidate)
      panel.setHealth(
        health.status === 'ok' ? 'live' : 'busy',
        `${health.status} · v${health.version} · ${health.inferenceModel} · stt ${health.voiceReady ? 'ready' : 'off'}`,
      )
      if (!health.voiceReady) {
        panel.log('Voice is off or SONIOX_API_KEY is unset — push-to-talk will fail until it is set.')
      }
    } catch (err) {
      panel.setHealth('error', describe(err))
      panel.log(`Health check failed: ${describe(err)}`)
    }
  },

  onSendText: async text => {
    if (isTurnBusy()) {
      panel.log('Busy — finish the current turn (or wait for reconnect) before sending.')
      return
    }
    panel.setTranscript(text)
    sendToVictoria(text)
  },
})

const chat = new VictoriaChatClient(settings, {
  onConnectionState: (connection, detail) => {
    panel.setConnection(connectionTone(connection), connection)
    panel.log(detail)

    if (connection === 'connected') {
      if (state === 'offline' || state === 'error') setState('ready')
      return
    }

    // Drop / reconnect mid-turn: clear waiting state so temple PTT works again.
    if (state === 'thinking' || state === 'transcribing') {
      failInterruptedTurn(
        connection === 'connecting'
          ? 'Reconnecting to SoulCore…'
          : detail || 'Connection lost while waiting for Victoria.',
      )
      return
    }

    if (state === 'ready') setState('offline')
  },

  onDelta: text => {
    if (state !== 'thinking') return
    pendingStream = text
    if (streamTimer !== null) return
    streamTimer = setTimeout(() => {
      streamTimer = null
      if (pendingStream === null) return
      display?.setBody(pendingStream, { jumpToLastPage: true })
      pendingStream = null
    }, STREAM_THROTTLE_MS)
  },

  // Also covers a proactive push: the Host sends `chat.done` with no turn of ours.
  onDone: text => {
    clearStream()
    clearReplyTimer()
    panel.setReply(text)
    display?.setBody(text)

    // Do not abandon an in-progress PTT/transcription for an unsolicited push.
    if (state === 'listening' || state === 'transcribing') {
      panel.log('Victoria reached out while you were recording — reply shown; keep talking.')
      renderStatus()
      return
    }

    setState('reading')
  },

  onError: message => fail(message),

  onPresence: phrase => {
    if (state !== 'thinking') return
    activity = phrase
    renderStatus()
  },
})

void start()

async function start(): Promise<void> {
  chat.connect()

  bridge = await waitForBridge(BRIDGE_TIMEOUT_MS)
  if (!bridge) {
    panel.setGlassesState('error', 'No Even App bridge')
    panel.log('No Even App bridge — phone-side only, nothing will reach the glasses.')
    return
  }

  settings = await loadSettings(bridge)
  panel.applySettings(settings)
  chat.updateSettings(settings)

  display = new GlassesDisplay(bridge)
  const created = await display.createPage(WELCOME, statusLine())
  if (created !== 0) panel.log(`createStartUpPageContainer returned ${created} (0 = success)`)

  unsubscribeEvents = bridge.onEvenHubEvent(handleGlassesEvent)
  window.addEventListener('beforeunload', cleanup)

  setState(isConfigured(settings) ? 'ready' : 'offline')
  if (!isConfigured(settings)) panel.log('Enter your SoulCore server URL above, then tap Save.')
}

// Reads the event type out of one envelope.
//
// CLICK_EVENT is 0 and protobuf omits zero-value fields, so a single tap
// arrives as an envelope whose `eventType` is undefined. The default has to be
// resolved INSIDE the envelope check — `event.sysEvent?.eventType ?? CLICK`
// would read CLICK on events carrying no `sysEvent` at all, and here that means
// every 100 ms of speech would fire the tap handler.
function eventTypeOf(envelope?: { eventType?: OsEventTypeList }): OsEventTypeList | null {
  if (!envelope) return null
  return envelope.eventType ?? OsEventTypeList.CLICK_EVENT
}

function handleGlassesEvent(event: {
  sysEvent?: { eventType?: OsEventTypeList }
  textEvent?: { eventType?: OsEventTypeList }
  audioEvent?: { audioPcm: Uint8Array }
}): void {
  const pcm = event.audioEvent?.audioPcm
  if (pcm) {
    if (state === 'listening') recorder.push(pcm)
    return
  }

  const sysType = eventTypeOf(event.sysEvent)
  const textType = eventTypeOf(event.textEvent)

  // Exit has to work from any envelope, so it is checked first.
  if (
    sysType === OsEventTypeList.DOUBLE_CLICK_EVENT ||
    textType === OsEventTypeList.DOUBLE_CLICK_EVENT
  ) {
    void bridge?.shutDownPageContainer(1)
    return
  }

  if (sysType === OsEventTypeList.LONG_PRESS_EVENT) {
    void startListening()
    return
  }
  if (sysType === OsEventTypeList.LONG_PRESS_RELEASE_EVENT) {
    suppressTapUntil = Date.now() + TAP_SUPPRESS_MS
    void stopListeningAndSend()
    return
  }

  if (textType === OsEventTypeList.SCROLL_TOP_EVENT) {
    if (display?.turnPage(-1)) renderStatus()
    return
  }
  if (textType === OsEventTypeList.SCROLL_BOTTOM_EVENT) {
    if (display?.turnPage(1)) renderStatus()
    return
  }

  // CLICK is the value an envelope falls back to, so it is matched last.
  if (sysType === OsEventTypeList.CLICK_EVENT || textType === OsEventTypeList.CLICK_EVENT) {
    if (Date.now() < suppressTapUntil) return
    void toggleListening()
    return
  }

  if (
    sysType === OsEventTypeList.SYSTEM_EXIT_EVENT ||
    sysType === OsEventTypeList.ABNORMAL_EXIT_EVENT
  ) {
    cleanup()
  }
}

async function toggleListening(): Promise<void> {
  if (state === 'listening' || micOpening) await stopListeningAndSend()
  else await startListening()
}

async function startListening(): Promise<void> {
  if (micOpening || micClosing || state === 'listening' || state === 'transcribing' || state === 'thinking') {
    return
  }
  if (!isConfigured(settings)) {
    fail('No SoulCore server URL — set one on the phone.')
    return
  }

  stopWhileOpening = false
  micOpening = true
  micTransition = micTransition
    .catch(() => undefined)
    .then(async () => {
      recorder.reset()
      const opened = await bridge?.audioControl(true, AudioInputSource.Glasses)
      if (opened === false) {
        fail('The glasses mic did not open.')
        return
      }

      if (stopWhileOpening) {
        stopWhileOpening = false
        await bridge?.audioControl(false)
        recorder.reset()
        return
      }

      setState('listening')
      listeningTicker = setInterval(renderStatus, 500)
    })
    .finally(() => {
      micOpening = false
    })

  await micTransition
  // Re-read via helper: `state` was narrowed before the await, but setState may have changed it.
  if (stopWhileOpening && inState('listening')) {
    stopWhileOpening = false
    await stopListeningAndSend()
  }
}

function inState(expected: AppState): boolean {
  return state === expected
}

async function stopListeningAndSend(): Promise<void> {
  if (micOpening) {
    stopWhileOpening = true
    return
  }
  if (micClosing || state !== 'listening') return

  micClosing = true
  micTransition = micTransition
    .catch(() => undefined)
    .then(async () => {
      stopTicker()
      await bridge?.audioControl(false)

      if (recorder.bytes < MIN_SPEECH_BYTES) {
        recorder.reset()
        fail('I did not hear anything.')
        return
      }

      setState('transcribing')
      const wav = recorder.takeWav()
      try {
        const text = await transcribe(settings, wav)
        if (!text) {
          fail('No speech recognised.')
          return
        }
        panel.setTranscript(text)
        panel.log(`Heard: ${text}`)
        sendToVictoria(text)
      } catch (err) {
        fail(`Speech-to-text failed: ${describe(err)}`)
      }
    })
    .finally(() => {
      micClosing = false
    })

  await micTransition
}

function sendToVictoria(text: string): void {
  clearStream()
  clearReplyTimer()
  activity = ''
  try {
    chat.send(text)
    setState('thinking')
    replyTimer = setTimeout(() => {
      replyTimer = null
      if (state === 'thinking') {
        fail('Victoria did not reply in time. Tap to talk again.')
      }
    }, REPLY_TIMEOUT_MS)
  } catch (err) {
    fail(describe(err))
  }
}

function isTurnBusy(): boolean {
  return (
    micOpening ||
    micClosing ||
    state === 'listening' ||
    state === 'transcribing' ||
    state === 'thinking'
  )
}

async function cancelActiveTurn(reason: string): Promise<void> {
  stopWhileOpening = true
  clearReplyTimer()
  clearStream()
  stopTicker()
  try {
    await bridge?.audioControl(false)
  } catch {
    // best-effort mic close while applying settings
  }
  recorder.reset()
  micOpening = false
  micClosing = false
  stopWhileOpening = false
  fail(reason)
}

function failInterruptedTurn(message: string): void {
  clearReplyTimer()
  clearStream()
  stopTicker()
  errorText = message
  state = 'error'
  panel.setGlassesState('busy', message)
  panel.log(`Interrupted: ${message}`)
  renderStatus()
  display?.setStatus(statusLine())
}

function setState(next: AppState): void {
  state = next
  if (next !== 'error') errorText = ''
  if (next !== 'thinking') activity = ''
  if (next !== 'thinking') clearReplyTimer()
  panel.setGlassesState(stateTone(next), stateLabel(next))
  renderStatus()
}

function fail(message: string): void {
  clearStream()
  clearReplyTimer()
  stopTicker()
  errorText = message
  state = 'error'
  panel.setGlassesState('error', message)
  panel.log(`Error: ${message}`)
  renderStatus()
  display?.setBody(`Something went wrong.\n\n${message}`)
}

function renderStatus(): void {
  display?.setStatus(statusLine())
}

function statusLine(): string {
  switch (state) {
    case 'offline':
      return '○ Offline · open Victoria Lens on the phone'
    case 'listening':
      return `● Listening ${recorder.seconds.toFixed(1)}s · tap to send`
    case 'transcribing':
      return '· · · Transcribing'
    case 'thinking':
      return `· · · ${activity || 'Thinking'}`
    case 'reading':
      return display && display.pageCount > 1
        ? `Victoria · ${display.pageNumber}/${display.pageCount} · swipe to page · tap to talk`
        : 'Victoria · tap to talk'
    case 'error':
      return `! ${errorText}`
    case 'ready':
    default:
      return 'Victoria · tap to talk'
  }
}

function stateLabel(next: AppState): string {
  switch (next) {
    case 'offline':
      return 'Offline'
    case 'ready':
      return 'Ready'
    case 'listening':
      return 'Listening'
    case 'transcribing':
      return 'Transcribing'
    case 'thinking':
      return 'Thinking'
    case 'reading':
      return 'Showing reply'
    case 'error':
      return 'Error'
    default: {
      const exhaustive: never = next
      return exhaustive
    }
  }
}

function stateTone(next: AppState): Tone {
  switch (next) {
    case 'offline':
      return 'idle'
    case 'error':
      return 'error'
    case 'transcribing':
    case 'thinking':
      return 'busy'
    case 'ready':
    case 'listening':
    case 'reading':
      return 'live'
    default: {
      const exhaustive: never = next
      return exhaustive
    }
  }
}

function connectionTone(connection: ConnectionState): Tone {
  switch (connection) {
    case 'connected':
      return 'live'
    case 'connecting':
      return 'busy'
    case 'failed':
      return 'error'
    case 'idle':
    case 'disconnected':
      return 'idle'
    default: {
      const exhaustive: never = connection
      return exhaustive
    }
  }
}

function clearStream(): void {
  if (streamTimer !== null) {
    clearTimeout(streamTimer)
    streamTimer = null
  }
  pendingStream = null
}

function clearReplyTimer(): void {
  if (replyTimer === null) return
  clearTimeout(replyTimer)
  replyTimer = null
}

function stopTicker(): void {
  if (listeningTicker === null) return
  clearInterval(listeningTicker)
  listeningTicker = null
}

function cleanup(): void {
  if (cleanedUp) return
  cleanedUp = true
  stopTicker()
  clearStream()
  clearReplyTimer()
  void bridge?.audioControl(false)
  unsubscribeEvents?.()
  chat.disconnect()
}

function describe(err: unknown): string {
  return err instanceof Error ? err.message : String(err)
}

/**
 * In a plain browser the bridge promise never resolves, and the settings screen
 * is still worth having there, so stop waiting instead of hanging forever.
 */
async function waitForBridge(timeoutMs: number): Promise<EvenAppBridge | null> {
  let timer: ReturnType<typeof setTimeout> | undefined
  const timeout = new Promise<null>(resolve => {
    timer = setTimeout(() => resolve(null), timeoutMs)
  })
  try {
    return await Promise.race([waitForEvenAppBridge(), timeout])
  } finally {
    if (timer !== undefined) clearTimeout(timer)
  }
}

/** First paint of the settings form, before the bridge answers. */
function readLocalSettings(): SoulCoreSettings {
  try {
    return parseSettings(window.localStorage.getItem(SETTINGS_STORAGE_KEY))
  } catch {
    return parseSettings(null)
  }
}
