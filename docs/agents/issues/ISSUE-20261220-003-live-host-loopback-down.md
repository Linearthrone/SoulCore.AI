---
issue_id: ISSUE-20261220-003
discovered: 2026-12-20
severity: P1
status: Closed — QA-246 live confirm
reporter: QA-01
found_during: TASK-20261220-243
---

# ISSUE-20261220-003 — Live Host is down; loopback `:7710` has no listener

- **Date:** 2026-12-20
- **Severity:** P1
- **Reporter:** QA-01
- **Status:** Closed 2026-12-20 — QA-246 confirmed Host PID 48676, health 200, ChatDesktop Established
- **Surface:** SoulCore.Host loopback `127.0.0.1:7710`, House.ChatDesktop Presence

## Problem Description

TASK-20261220-243 asked QA to `GET /health` and record that live Host was still the old 1.1.18 binary until OPS. At 08:14–08:15 local on 2026-12-20, Host was not running at all. Loopback health failed. ChatDesktop was still up and retrying `127.0.0.1:7710`.

This is separate from ISSUE-20261220-002. The lesson/purge source gate does not depend on live Host. Presence cannot chat until Host is listening on loopback again.

## Reproduction Steps

1. `Invoke-WebRequest http://127.0.0.1:7710/health -UseBasicParsing`
2. `Get-NetTCPConnection -LocalPort 7710 -State Listen`
3. Search processes whose command line contains `SoulCore.Host`
4. Inspect ChatDesktop PID 35324 TCP to port 7710

## Expected Result

`GET http://127.0.0.1:7710/health` returns HTTP 200 with Host version (this ticket expected old **1.1.18** until OPS rebuild/restart). One Host process listens on `127.0.0.1:7710`.

## Actual Result

- `GET http://127.0.0.1:7710/health` → `Unable to connect to the remote server`
- `GET http://127.0.0.1:7700/health` → same
- No `SoulCore.Host` process
- No `127.0.0.1:7710` listener
- Port 7710 Listen owners are Tailscale only (`tailscaled.exe` PID 26820 on `100.71.223.95` and `fd7a:115c:a1e0::f033:df60`)
- Tailscale health URLs closed the connection
- ChatDesktop PID 35324 started `12/20/2026 06:57:23` still has `SynSent` to `127.0.0.1:7710`
- On-disk Release `SoulCore.Host.dll` is still `FileVersion 1.1.18.0`, LastWrite `12/20/2026 06:56:43` (765440 bytes) — the old binary, not a rebuilt lesson/purge Host

QA-01 TASK-20261220-238 earlier the same morning recorded Host PID 48684 healthy as `version=1.1.18` on `127.0.0.1:7710`, started `12/20/2026 6:56:51 AM`. That process is gone now.

## Screenshots/Logs

```text
GET http://127.0.0.1:7710/health
HEALTH ERROR: Unable to connect to the remote server

NO loopback listener on 127.0.0.1:7710
NO SoulCore.Host process

TCP    100.71.223.95:7710     0.0.0.0:0              LISTENING       26820
TCP    127.0.0.1:64526        127.0.0.1:7710         SYN_SENT        35324

PID=26820 Name=tailscaled.exe
PID=35324 Name=House.ChatDesktop.exe Start=12/20/2026 06:57:23

Release Host.dll LastWrite=12/20/2026 06:56:43 Size=765440 FileVersion=1.1.18.0
```

QA did not restart Host, deploy, or purge mail.

## Impact Scope

Presence desk chat, `/health`, `/ws`, and any live lesson or inbox-cleanup turn. Source Protocol.Tests for TASK-240/241/242 still ran without Host.

## Next

TINA assigns OPS-HOME to restore loopback Host. After source QA Pass, OPS still needs a Release rebuild/restart before Presence uses the lesson/purge fixes. QA did not restart Host.

## Close (2026-12-20)

QA-246 confirmed loopback Host restored: health 200, PID 48676, ChatDesktop 35324 Established. ISSUE-003 is closed. Live lesson look remains ISSUE-002 / TASK-246 Fail because KsDevice was powered off.
