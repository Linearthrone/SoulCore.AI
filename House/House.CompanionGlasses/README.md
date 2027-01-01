# House.CompanionGlasses — Victoria Lens (Even Realities G2)

Talk to Victoria from the glasses. Push-to-talk on the temple → glasses mic →
SoulCore's own `/api/stt` → Victoria's existing `/ws` chat → her reply paginated
onto the 576x288 display.

It is a **thin client over the same Host surfaces `House.CompanionAndroid`
uses** — no second backend, no second persona, no prompt of its own. Anything
Victoria says here, the desk and the phone see too, because the glasses join
One Thread (`presence-local`).

| Item | Value |
| --- | --- |
| Package id | `com.housevictoria.glasses` |
| Display name | Victoria Lens |
| Shape | Even Hub app: Vite + TypeScript web app in the phone's Even Realities WebView, driving the glasses over `@evenrealities/even_hub_sdk` |
| Chat | `GET /ws` → `chat.send` / `chat.delta` / `chat.done` / `presence.status` / `error` |
| Speech | `POST /api/stt` (multipart `audio`, 16 kHz mono WAV) → the Host's Soniox async model |
| Probe | `GET /health`, `GET /api/voice/health` (settings screen's **Test connection**) |
| Auth | `Authorization: Bearer <SOULCORE_COMPANION_API_TOKEN>` on HTTP; `?token=` on the `/ws` upgrade |
| Conversation | `presence-local` (One Thread) by default |

## Host APIs it uses

| Method | Path | Why |
| --- | --- | --- |
| WS | `/ws` | Send the transcript, stream Victoria's reply, and show her activity line |
| POST | `/api/stt` | Turn a push-to-talk clip into text with whatever STT the Host is already configured for |
| GET | `/health` | Reachability and version for **Test connection** |
| GET | `/api/voice/health` | Warn early when `SONIOX_API_KEY` is unset, before the first push-to-talk fails |

## Gestures

| Gesture | Effect |
| --- | --- |
| **Tap** | Start listening; tap again to send |
| **Hold / release** | Push-to-talk for exactly as long as you hold |
| **Swipe up / down** | Previous / next page of her reply |
| **Double-tap** | Exit (`shutDownPageContainer(1)`) |

The bottom strip shows the state: `○ Offline`, `● Listening 2.4s`,
`· · · Transcribing`, `· · · Thinking` (replaced by the Host's own activity line
when it sends one), `Victoria · 1/3 · swipe to page`, or `! <error>`.

A proactive `chat.done` — Victoria reaching out on her own — renders the same
way, so the glasses light up without being asked.

## Phone-side settings

Open the app on the phone and fill in the first card. Everything is stored on
the device (the Even App key-value store, with WebView `localStorage` as a
fallback) and nothing is baked into the bundle.

- **SoulCore Host base URL** — e.g. `https://kaia-reimagined.tailbf9ec2.ts.net:8443`.
  The Host binds loopback only (SEC-004), so this is the Tailscale serve address
  from `docs/runbooks/tailscale-serve-soulcore.md`. An `https://` base makes the
  glasses app talk `wss://`, which is what you want from a phone.
- **Companion API token** — `SOULCORE_COMPANION_API_TOKEN`. Leave blank if the
  Host runs without one.
- **Conversation** — `presence-local` unless you deliberately want the glasses
  on their own thread.

**Test connection** proves the URL and reports the Host version, the live chat
model, and whether STT is actually ready. **Send from phone** runs the same path
as push-to-talk minus the mic, which is the quickest way to check the glasses
display without putting them on.

## Host configuration this app needs

Two things on the Host side, both added with this app:

1. **`Companion:AllowedWebOrigins`** — the app is a web page, so its `fetch` to
   `/api/stt` is cross-origin and is blocked without CORS. Set the **exact**
   origin the WebView loads from (wildcard `*` is rejected at Host startup):

   ```jsonc
   // SoulCore/SoulCore.Host/appsettings.json
   "Companion": { "AllowedWebOrigins": ["http://192.168.1.50:5173"] }
   ```

   Use the dev-server origin (`http://<your-ip>:5173`) while developing, or the
   packaged app's origin once it is installed from the Even Hub portal. Empty
   (the default) means no CORS headers at all. CORS is scoped to the routes this
   app uses — `/ws`, `/api/stt`, `/health`, `/api/voice/health` — not journals,
   `/api/voice/last.wav`, or operator surfaces. `/api/stt` also requires the
   companion token whenever `SOULCORE_COMPANION_API_TOKEN` is set.

2. **`?token=` on `/ws`** — the browser WebSocket API cannot set headers, so the
   Host accepts the companion token as a query parameter on the `/ws` upgrade
   only. HTTP endpoints (including `/api/stt`) stay header-only.

Also make sure `AllowedHosts` covers the MagicDNS name you connect to, or
Kestrel answers `400 Invalid Hostname` — see the Tailscale runbook, §4.

## Run

```bash
cd House/House.CompanionGlasses
npm install
npm run dev            # Vite on :5173, listening on the LAN
```

### In the desktop simulator

```bash
npm run simulate                      # evenhub-simulator http://localhost:5173
```

On Linux the simulator needs WebKitGTK: `sudo apt install libwebkit2gtk-4.1-0`.
If npm did not link the binary, run it directly:

```bash
./node_modules/@evenrealities/sim-linux-x64/bin/evenhub-simulator \
  http://localhost:5173 --automation-port 9898
```

`--automation-port` exposes `GET /api/screenshot/glasses`,
`GET /api/console` and `POST /api/input` for scripted testing.

### On real glasses

```bash
npm run dev
npx evenhub qr --url http://<your-lan-ip>:5173
```

Scan the QR code in the Even app's developer tools, with the phone on the same
network as the dev machine and paired with your G2.

### Package

```bash
npm run pack           # -> victoria-lens.ehpk
```

`app.json` carries a `network` permission whose `whitelist` must list the exact
SoulCore origins the app may reach — `evenhub pack` rejects an empty whitelist.
The checked-in entries are the owner's Tailscale and loopback addresses; replace
them with yours before packing for the portal.

### Tests

```bash
npm test               # node --test over the pure logic
```

Covers the settings/URL derivation, the SoulCore frame envelope, WAV encoding of
the glasses PCM, and pagination against the real `@evenrealities/pretext` glyph
metrics.

## Layout

| File | Purpose |
| --- | --- |
| `src/main.ts` | State machine: gestures, push-to-talk, streaming reply, error states |
| `src/soulcore/settings.ts` | Settings model and URL derivation (`/ws`, `/api/stt`, token redaction) |
| `src/soulcore/frames.ts` | `SoulCoreFrame` envelope — mirrors `SoulCore.Protocol` and the Kotlin port |
| `src/soulcore/chatClient.ts` | `/ws` transport with reconnect backoff |
| `src/soulcore/stt.ts` | `/api/stt` upload and the health probe |
| `src/soulcore/storage.ts` | Even App key-value store with a `localStorage` fallback |
| `src/audio/wav.ts` | Push-to-talk buffer and RIFF/WAVE encoding of 16 kHz mono PCM |
| `src/glasses/paginate.ts` | Pixel-accurate paging via `@evenrealities/pretext` |
| `src/glasses/display.ts` | The two text containers and serialized, debounced writes |
| `src/ui/panel.ts` | Phone-side settings screen, state mirror and activity log |

## G2 specifics worth remembering

- Display is 576x288, 4-bit greyscale rendered green. This app reserves 576x240
  for the body and a 576x30 strip for state.
- Mic is PCM s16le, 16 kHz, mono, delivered 100 ms at a time as
  `event.audioEvent.audioPcm`.
- You cannot scroll a text container — you turn pages. Replies are pre-paginated.
- `textContainerUpgrade` is flicker-free; `rebuildPageContainer` flashes. Writes
  are debounced to 120 ms because the BLE queue cannot take per-token updates.
- `CLICK_EVENT` is `0` and protobuf omits zero-value fields, so a tap arrives
  with **no** `eventType`. The default has to be resolved inside the envelope
  check or every 100 ms of speech fires the tap handler.

## Not in this version

- No TTS — Victoria answers in text. The G2 has no speaker; audio would have to
  come out of the phone, which is a separate decision.
- No realtime STT. Push-to-talk uploads one clip per turn through `/api/stt`
  rather than holding open the Host's `SonioxRealtimeSttSession`.
- No history hydration. The glasses show the current turn, not the backlog from
  `/api/companion/v1/messages`.
- No media, no video call, no MediaGen — those stay on `House.CompanionAndroid`.
