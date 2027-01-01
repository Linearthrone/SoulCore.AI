# Clients

## ChatDesktop (desk)

- Avalonia app: `House/House.ChatDesktop`
- Connects to Host `/ws` with companion token (`.env` wins over stale User env)
- Shows One Thread (`presence-local`) including SMS channel bubbles

## Victoria Link (phone app)

- `House/House.CompanionAndroid` — Compose client
- Not launched by ALLSTART; build/install separately
- Long-term Link shrink (PROP-1.6 / PROP-3) parked until SMS QA Pass

## Victoria Lens (G2 glasses)

- `House/House.CompanionGlasses` — Even Hub app (Vite + TypeScript) running in
  the phone's Even Realities WebView, driving the glasses over
  `@evenrealities/even_hub_sdk`
- Thin client over the same Host surfaces as Victoria Link: `/ws` for chat and
  `/api/stt` for push-to-talk audio; joins One Thread (`presence-local`)
- Needs `Companion:AllowedWebOrigins` set to the exact WebView origin (CORS is
  scoped to `/ws`, `/api/stt`, `/health`, `/api/voice/health`; `*` is rejected),
  and uses `?token=` on the `/ws` upgrade because a browser cannot set headers
  on a WebSocket
- Not launched by ALLSTART; see `House/House.CompanionGlasses/README.md`

## SMS gateway (tablet)

- Device: Samsung Tab **SM-X218U** cellular MDN
- **Temporary:** Tasker HTTP inbound + Termux `sms-outbound-poll.sh`
- **Goal:** self-sufficient House gateway app (no Tasker/Play babysitting)

See [SMS workflow](../workflows/sms-gateway.md) and `docs/runbooks/sms-gateway-inbound.md`.
