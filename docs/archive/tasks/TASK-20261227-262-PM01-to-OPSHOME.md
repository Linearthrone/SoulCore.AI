---
type: task
id: TASK-20261227-262
to: OPSHOME
from: PM-01
created: 2026-12-27
status: accepted-pass-pending-live-qa
depends_on: TASK-20261227-261
issue: ISSUE-20261227-001
priority: P1
---

# TASK-20261227-262 → OPS-HOME

## Goal

Put Presence on the TASK-256/259 desk screenshot chat-media code. Live Host is still the 2026-12-22 Release 1.1.19 binary (PID 14796). QA-260 source Pass and SLOP-261 clean stand. ChatDesktop already renders assistant `mediaId`; this ticket rebuilds and restarts Host.

## Contract

[Task] Release-rebuild SoulCore.Host and restart it on `127.0.0.1:7710`
[Seat] OPS-HOME
[Change Description] Desk screenshot turns now store companion media and send `hasMedia`/`mediaId` on final `chat.done`. Empty vision-sidecar content keeps the JPEG attached.
[Action]
1. Record current Host PID, health, ChatDesktop PID, and Release DLL LastWrite. Host is expected up on PID 14796, version 1.1.19.
2. `dotnet build SoulCore/SoulCore.Host/SoulCore.Host.csproj -c Release`. If the live Host locks the output DLLs, stop Host only, rebuild, then start one Release Host.
3. Stop the old Host cleanly if still running, then start one Release Host on `http://127.0.0.1:7710`. Do not leave two Host processes.
4. Keep ChatDesktop running if it reconnects. If Presence stays disconnected, start one ChatDesktop against `:7710`. ChatDesktop source was not changed; do not rebuild ChatDesktop unless it will not reconnect.
[Verification]
- `GET http://127.0.0.1:7710/health` 200
- One Host listener on `127.0.0.1:7710`
- Release `SoulCore.Host.dll` LastWrite is after this rebuild
- Release Host.dll contains `StoreDeskTurnScreenshotAsync`, `IsVisionCaptureTool`, and `MaxInboundImageBytes`
- Release Inference.dll contains `Sidecar returned no description` and `IsVisionCaptureTool`
- Release Inference.dll does **not** contain `TryReadRawImageBytes`
- ChatDesktop has an established connection to `:7710` or a fresh Presence process is up
- Do not paste secrets

## Do not

- Do not ALLSTOP unless Host cannot bind `:7710`
- Do not start, stop, or snapshot KsDevice (VBOX-01 owns that)
- Do not send a Presence lesson / screenshot desk turn (QA owns the live check)
- Do not echo `.env` values, tokens, mailbox passwords, or guest passwords
- Do not purge or delete live mail
- Do not claim QA Pass
- Do not commit
- Do not write the operator's personal name; use LinearThrone

## Report

`docs/agents/reports/TASK-20261227-262-OPSHOME-to-PM01.md` with command output, PIDs, health JSON, and DLL timestamps / string-scan results. If `deploy_history.json` exists, update it. Update `docs/版本变更记录.md` if that file is the live changelog for Host restarts.
