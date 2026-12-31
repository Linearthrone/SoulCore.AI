# [已修复 2026-12-27] ISSUE-20261227-001 — Lesson screenshots never showed in Presence chat

- **Date:** 2026-12-27
- **Severity:** P1
- **Reporter:** PM-01 (TINA), from operator report
- **Status:** Closed — QA-264 live Pass. Presence chat showed the desk still. SLOP-261 already clean on this code; live QA did not change source.
- **Surface:** Presence desk chat, `desktop_screenshot`, vision sidecar, Her screen / What she saw

## Operator report

Kayleigh said she saw zero screenshots while Victoria did several BE103 lessons. Victoria talked as if she might not be able to see. Kayleigh knew she could see, because the answers and lesson actions were correct.

## Live evidence (2026-12-27)

- Host `1.1.19` healthy. `desktop_screenshot ok=True` **521**. Gallery files exist through `20261227-232305493_0521_desktop.png` at 6:23 PM local.
- Presence chat for the lesson session has **69** messages. **0** have `MediaId` or `MediaPath`. Chat bubbles are text only.
- Desk `chat.done` payload is `{ text, stub, provider, continuing, speakText }` with no `hasMedia` / `mediaId` (`ChatSendHandler.SendReplyAsync`). Host transcript append also stores `media_id` null.
- Presence already renders an image when `chat.done` carries `mediaId` (MMS path). Desk turns never send that id.
- Vision sidecar: **294** ok, **227** `empty content`. Pixels were still attached to the model (`Ollama vision attach` 521). That matches correct lesson work plus her repeated “now I can finally see / clean frame” lines.
- Her screen live embed can show the VM. That is separate from chat stills.

## Root cause

1. Desk lesson turns capture screenshots for the model and gallery, then send a text-only chat reply. Presence chat has nothing to display.
2. Vision sidecar often returns empty, so she talks as if the frame was unreadable even when the screenshot succeeded and she could still act on it.

## Next

TASK-20261227-256 → BED-01. Do not restart Host in that ticket. After QA, OPS rebuilds Presence/Host as needed.

## PM review after TASK-256 (2026-12-27)

BED attached the latest desk screenshot to final `chat.done` and persisted `media_id`. Empty sidecar keeps the JPEG. Live Host is still the old binary, so chat stills will not appear until QA Pass and OPS rebuild.

Follow-up: TASK-20261227-257 → QA-01.

## QA-257 (2026-12-27)

Source + Protocol.Tests **Pass**. Ticket filter 6/6. Screenshot-turn `chat.done` carries `mediaId` in tests. ChatDesktop already renders assistant `mediaId`. Live Host is still Release 1.1.19 from 2026-12-22 (PID 14796); chat stills will not appear until OPS rebuilds and restarts Host. Report: `docs/agents/reports/TASK-20261227-257-QA01-to-PM01.md`.

## PM accept QA-257 (2026-12-27)

Source Pass accepted. Follow-up: TASK-20261227-258 → SLOP-01. After SLOP, OPS rebuilds and restarts Host, then live QA checks that a screenshot lesson turn shows the still in Presence chat.

## SLOP-258 (2026-12-27)

Findings: 6, highest P1. QA-257 Pass stands. F1 `TryReadRawImageBytes` aliases private `TryReadImageBytes`. F2 `Note` JPEG fallback cannot run. F3–F6 are P2 copies/aliases. Report: `docs/agents/reports/TASK-20261227-258-SLOP01-to-PM01.md`.

## PM review after SLOP-258 (2026-12-27)

P1 F1/F2 accepted. F3–F6 ride the same cleanup. Follow-up: TASK-20261227-259 → BED-01. Live Host stays on the old binary until cleanup QA Pass and OPS rebuild.

## BED-259 (2026-12-27)

Local verify Pass. F1–F6 closed in source. TASK-256 mediaId / text-only / empty-sidecar behavior unchanged. Host not restarted. Report: `docs/agents/reports/TASK-20261227-259-BED01-to-PM01.md`.

## PM accept BED-259 (2026-12-27)

Source cleanup accepted pending independent QA. Follow-up: TASK-20261227-260 → QA-01. Live Host stays on the old binary until QA Pass, SLOP, and OPS rebuild.

## QA-260 (2026-12-27)

Source + Protocol.Tests **Pass**. F1–F6 closed. Ticket filter 6/6. Screenshot-turn `chat.done` still carries `mediaId` in tests. Live Host is still Release 1.1.19 from 2026-12-22 (PID 14796). Report: `docs/agents/reports/TASK-20261227-260-QA01-to-PM01.md`.

## PM accept QA-260 (2026-12-27)

Source Pass accepted. Follow-up: TASK-20261227-261 → SLOP-01. After SLOP, OPS rebuilds and restarts Host, then live QA checks that a screenshot lesson turn shows the still in Presence chat.

## SLOP-261 (2026-12-27)

Clean. 0 findings. F1–F6 closed. Report: `docs/agents/reports/TASK-20261227-261-SLOP01-to-PM01.md`.

## PM accept SLOP-261 (2026-12-27)

Clean accepted. Follow-up: TASK-20261227-262 → OPS-HOME to Release-rebuild and restart Host. Live QA after that. ISSUE stays open until a live screenshot turn shows the still in Presence chat.

## OPS-262 (2026-12-27)

Success. Release Host rebuilt and restarted on `127.0.0.1:7710` as PID **31196**. Health HTTP 200, version 1.1.19. Release binaries contain TASK-256/259 markers. ChatDesktop PID 34568 reconnected. Report: `docs/agents/reports/TASK-20261227-262-OPSHOME-to-PM01.md`.

## PM accept OPS-262 (2026-12-27)

Rebuild accepted pending live QA. KsDevice is `saved` as of 2026-12-28T01:41:41Z, so a live screenshot turn cannot look at the guest yet. Follow-up: TASK-20261227-263 → VBOX-01 to start KsDevice, then live QA. ISSUE stays open until a live screenshot turn shows the still in Presence chat.

## VBOX-263 (2026-12-27)

Success. First GUI start hung; retry restored saved state. `VMState=running` since 2026-12-28T02:02:46Z. Guest shows Firefox on the Maestro SQL lesson. Report: `docs/agents/reports/TASK-20261227-263-VBOX01-to-PM01.md`.

## PM accept VBOX-263 (2026-12-27)

VM start accepted. Follow-up: TASK-20261227-264 → QA-01 for the live desk screenshot chat-still check. ISSUE stays open until that live Pass.

## QA-264 (2026-12-27)

Live **Pass**. Presence desk turn `Please look at the lesson on the screen and continue.` used `desktop_screenshot` successfully. Final assistant bubble stored `MediaId=2241f6f4a8f84fd7b18439f4ce3004d2` and `MediaPath`; media GET returned 228085 PNG bytes; Host transcript stored the same `media_id`; QA Presence capture showed the still in the chat bubble. She described the frame and did not claim she could not see. Report: `docs/agents/reports/TASK-20261227-264-QA01-to-PM01.md`.

## PM close (2026-12-27)

Live Pass accepted. ISSUE closed. Dec 27 screenshot chain TASK-256 through TASK-264 archived. Host PID 31196, ChatDesktop PID 34568, and KsDevice left running.
