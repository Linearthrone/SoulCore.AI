---
type: task
id: TASK-20261220-252
to: OPSHOME
from: PM-01
created: 2026-12-20
status: accepted-pass-pending-live-qa
depends_on: TASK-20261220-251
issue: ISSUE-20261220-002
sibling: TASK-20261220-253
---

# TASK-20261220-252 → OPS-HOME

## Goal

Put Presence on the TASK-247/250 BE103 continuity and matcher-cleanup code. Live Host is still the 08:17 TASK-244 Release binary. QA-251 source Pass stands. TASK-246 live lesson look failed because KsDevice was powered off.

## Contract

[Task] Release-rebuild SoulCore.Host and restart it on `127.0.0.1:7710`
[Seat] OPS-HOME
[Change Description] Host source now names BE103 as current classwork, keeps last-lesson continuity, and uses one lesson/mail matcher path
[Action]
1. Record current Host PID, health, and Release DLL LastWrite. Host is expected up on PID 48676.
2. `dotnet build SoulCore/SoulCore.Host/SoulCore.Host.csproj -c Release`
3. Stop the old Host cleanly, then start one Release Host on `http://127.0.0.1:7710`. Do not leave two Host processes.
4. Keep ChatDesktop running if it reconnects. If Presence stays disconnected, start one ChatDesktop against `:7710`.
[Verification]
- `GET http://127.0.0.1:7710/health` 200
- One Host listener on `127.0.0.1:7710`
- Release `SoulCore.Host.dll` LastWrite is after this rebuild
- Release Host / Inference binary contains `Current classwork is BE103, databases`
- Release binary does **not** contain `BE102 and Maestro classwork are finished`
- Release Inference.dll does **not** contain `LessonLook`
- ChatDesktop has an established connection to `:7710` or a fresh Presence process is up
- Do not paste secrets

## Do not

- Do not ALLSTOP unless Host cannot bind `:7710`
- Do not start, stop, or snapshot KsDevice (VBOX-01 owns that)
- Do not echo `.env` values
- Do not purge or delete live mail
- Do not claim QA Pass
- Do not commit

## Report

`docs/agents/reports/TASK-20261220-252-OPSHOME-to-PM01.md` with command output, PIDs, health JSON, and DLL timestamps / string-scan results.
