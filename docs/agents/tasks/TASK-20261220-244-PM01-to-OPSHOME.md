---
type: task
id: TASK-20261220-244
to: OPSHOME
from: PM-01
created: 2026-12-20
status: accepted-pass
depends_on: TASK-20261220-243
issue: ISSUE-20261220-003
---

# TASK-20261220-244 → OPS-HOME

## Goal

Restore loopback Host and put Presence on the TASK-240/241/242 lesson + purge code. Live Host is down. Release DLL on disk is still the 06:56 1.1.18 binary.

## Contract

[Task] Release-rebuild SoulCore.Host and start it on `127.0.0.1:7710`
[Seat] OPS-HOME
[Change Description] Host source now allows current classwork, forces lesson screenshot, and tightens email_purge standing consent
[Action]
1. Confirm Host is down (`GET /health` fails; no SoulCore.Host process). Record why if a log/crash clue is obvious. Do not invent a cause.
2. `dotnet build SoulCore/SoulCore.Host/SoulCore.Host.csproj -c Release`
3. Start one Release Host on `http://127.0.0.1:7710`. Do not leave two Host processes.
4. Keep ChatDesktop PID running if it reconnects. If Presence stays disconnected, start one ChatDesktop against `:7710`.
[Verification]
- `GET http://127.0.0.1:7710/health` 200
- One Host listener on `127.0.0.1:7710`
- Release `SoulCore.Host.dll` LastWrite is after this rebuild
- Release Host `SoulCore.Inference.dll` / Host binary contains the new classwork guidance (Maestro-finished line absent from source is already QA-passed; confirm Release rebuild picked up current source)
- ChatDesktop has an established connection to `:7710` or a fresh Presence process is up
- Do not paste secrets

## Do not

- Do not ALLSTOP unless Host cannot bind `:7710`
- Do not echo `.env` values
- Do not purge or delete live mail
- Do not claim QA Pass
- Do not commit

## Report

`docs/agents/reports/TASK-20261220-244-OPSHOME-to-PM01.md` with command output, PIDs, health JSON, and DLL timestamps.
