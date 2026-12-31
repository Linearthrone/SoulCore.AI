---
type: task
id: TASK-20261220-237
to: OPSHOME
from: PM-01
created: 2026-12-20
status: executing
depends_on: TASK-20261220-236
---

# TASK-20261220-237 → OPS-HOME

## Goal

Rebuild and restart home `SoulCore.Host` so the TASK-234/236 proactive Presence path is live. Presence ChatDesktop is already on the FED-235 build.

## Contract

[Task] Release-rebuild and restart home Host onto the proactive-chat code
[Seat] OPS-HOME
[Change Description] Host now has model-authored Presence proactive chat, 180s quiet window, one-reach counting
[Action] Rebuild `SoulCore.Host` Release; restart Host on `:7710` without leaving two Host processes. Keep ChatDesktop running if possible; if Host restart drops Presence, start one ChatDesktop against `:7710`.
[Verification] `GET /health` 200; health version/path shows the new Release binary; Release `appsettings.json` has `ProactiveChatEnabled: true`; `GET /settings/identity` still returns growth fields. Do not paste secrets.

## Do not

- Do not ALLSTOP unless a Host-only restart cannot bind `:7710`
- Do not echo `.env` values
- Do not claim QA Pass
- Do not commit

## Report

`docs/agents/reports/TASK-20261220-237-OPSHOME-to-PM01.md` with command output, PIDs, and health evidence. Update `deploy_history.json` only if this seat's runbook requires it for a Host restart.
