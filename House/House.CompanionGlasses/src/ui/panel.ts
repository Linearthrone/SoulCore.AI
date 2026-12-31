import { ONE_THREAD_SESSION_ID, type SoulCoreSettings } from '../soulcore/settings.ts'
import { PANEL_CSS } from './styles.ts'

// The phone-side Plugin WebView. It is where the owner types their SoulCore
// server URL and companion token, and it mirrors whatever the glasses show so
// a failure is readable without putting the glasses on.

export type Tone = 'idle' | 'live' | 'busy' | 'error'

export interface PanelHandlers {
  onSave(settings: SoulCoreSettings): void | Promise<void>
  onTest(): void | Promise<void>
  onSendText(text: string): void | Promise<void>
}

export interface Panel {
  setConnection(tone: Tone, text: string): void
  setGlassesState(tone: Tone, text: string): void
  setTranscript(text: string): void
  setReply(text: string): void
  setHealth(tone: Tone, text: string): void
  log(line: string): void
  readSettings(): SoulCoreSettings
  /** Replaces the form values once the Even App's own storage has answered. */
  applySettings(settings: SoulCoreSettings): void
}

export function mountPanel(initial: SoulCoreSettings, handlers: PanelHandlers): Panel {
  injectStyles()

  const app = document.querySelector<HTMLDivElement>('#app')!
  app.innerHTML = `
    <main class="panel">
      <header>
        <div>
          <h1>Victoria Lens</h1>
          <p class="sub">SoulCore companion for Even Realities G2</p>
        </div>
        <div id="connection" class="chip chip-idle">Offline</div>
      </header>

      <section class="card">
        <h2>Connection</h2>
        <label for="serverUrl">SoulCore Host base URL</label>
        <input id="serverUrl" type="url" inputmode="url" autocomplete="off"
               autocapitalize="off" spellcheck="false"
               placeholder="https://your-machine.tailnet.ts.net:8443" />
        <p class="hint">
          The Host binds loopback only, so use the Tailscale serve address from
          <code>docs/runbooks/tailscale-serve-soulcore.md</code>. HTTPS here means
          the glasses app talks <code>wss://</code>.
        </p>

        <label for="token">Companion API token</label>
        <input id="token" type="password" autocomplete="off" placeholder="SOULCORE_COMPANION_API_TOKEN" />
        <p class="hint">Leave blank when the Host runs without a token. Stored on this device only.</p>

        <label for="sessionId">Conversation</label>
        <input id="sessionId" type="text" autocomplete="off" spellcheck="false" />
        <p class="hint">
          <code>${ONE_THREAD_SESSION_ID}</code> is One Thread — the same conversation
          as the desk and the phone.
        </p>

        <div class="row">
          <button id="save" class="primary" type="button">Save</button>
          <button id="test" type="button">Test connection</button>
        </div>
        <div id="health" class="chip chip-idle">Not tested</div>
      </section>

      <section class="card">
        <h2>Glasses</h2>
        <div id="glassesState" class="chip chip-idle">Starting…</div>
        <label>You said</label>
        <div id="transcript" class="readout muted">—</div>
        <label>Victoria</label>
        <div id="reply" class="readout">—</div>
      </section>

      <section class="card">
        <h2>Send from phone</h2>
        <p class="hint">Same path as push-to-talk, minus the mic — useful to test the glasses display.</p>
        <div class="row">
          <input id="textInput" type="text" placeholder="Type a message to Victoria" />
          <button id="send" class="primary" type="button">Send</button>
        </div>
      </section>

      <section class="card">
        <h2>Activity</h2>
        <pre id="log" class="log"></pre>
      </section>

      <footer>
        Glasses: <b>tap</b> talk / stop · <b>hold</b> push-to-talk ·
        <b>swipe up / down</b> page · <b>double-tap</b> exit
      </footer>
    </main>
  `

  const serverUrlEl = app.querySelector<HTMLInputElement>('#serverUrl')!
  const tokenEl = app.querySelector<HTMLInputElement>('#token')!
  const sessionIdEl = app.querySelector<HTMLInputElement>('#sessionId')!
  const connectionEl = app.querySelector<HTMLDivElement>('#connection')!
  const healthEl = app.querySelector<HTMLDivElement>('#health')!
  const glassesStateEl = app.querySelector<HTMLDivElement>('#glassesState')!
  const transcriptEl = app.querySelector<HTMLDivElement>('#transcript')!
  const replyEl = app.querySelector<HTMLDivElement>('#reply')!
  const textInputEl = app.querySelector<HTMLInputElement>('#textInput')!
  const logEl = app.querySelector<HTMLPreElement>('#log')!

  serverUrlEl.value = initial.serverUrl
  tokenEl.value = initial.token
  sessionIdEl.value = initial.sessionId || ONE_THREAD_SESSION_ID

  const readSettings = (): SoulCoreSettings => ({
    serverUrl: serverUrlEl.value,
    token: tokenEl.value,
    sessionId: sessionIdEl.value || ONE_THREAD_SESSION_ID,
  })

  app.querySelector<HTMLButtonElement>('#save')!.addEventListener('click', () => {
    void handlers.onSave(readSettings())
  })
  app.querySelector<HTMLButtonElement>('#test')!.addEventListener('click', () => {
    void handlers.onTest()
  })

  const submitText = () => {
    const text = textInputEl.value.trim()
    if (!text) return
    textInputEl.value = ''
    void handlers.onSendText(text)
  }
  app.querySelector<HTMLButtonElement>('#send')!.addEventListener('click', submitText)
  textInputEl.addEventListener('keydown', event => {
    if (event.key === 'Enter') submitText()
  })

  const setChip = (el: HTMLElement, tone: Tone, text: string) => {
    el.className = `chip chip-${tone}`
    el.textContent = text
  }

  return {
    setConnection: (tone, text) => setChip(connectionEl, tone, text),
    setGlassesState: (tone, text) => setChip(glassesStateEl, tone, text),
    setHealth: (tone, text) => setChip(healthEl, tone, text),
    setTranscript: text => {
      transcriptEl.textContent = text || '—'
      transcriptEl.classList.toggle('muted', !text)
    },
    setReply: text => {
      replyEl.textContent = text || '—'
    },
    log: line => {
      const stamp = new Date().toLocaleTimeString()
      logEl.textContent = `${stamp}  ${line}\n${logEl.textContent}`.split('\n').slice(0, 60).join('\n')
    },
    readSettings,
    applySettings: next => {
      serverUrlEl.value = next.serverUrl
      tokenEl.value = next.token
      sessionIdEl.value = next.sessionId || ONE_THREAD_SESSION_ID
    },
  }
}

function injectStyles(): void {
  const style = document.createElement('style')
  style.textContent = PANEL_CSS
  document.head.appendChild(style)
}
