---
type: report
id: TASK-20261220-237
from: OPSHOME
to: PM-01
created: 2026-12-20
status: done
---

# TASK-20261220-237 — OPS-HOME → PM-01

**Result:** success  
**Seat:** OPS-HOME (home PC)  
**QA Pass:** not claimed

Release-rebuilt `SoulCore.Host` and restarted Host on `127.0.0.1:7710`. Proactive Presence path is on the new Release binary. `ProactiveChatEnabled` is `true` in Release `appsettings.json`. Exactly one Host and one ChatDesktop are left running.

## Baseline on arrival (06:55)

Ticket listed Host PID 3960, health `1.1.17`, binary dated 2026-12-16, ChatDesktop PID 48920. Those PIDs were already gone when this seat started.

Observed instead:

- Host PID **12380**, started 12/20/2026 6:55:38 AM, command `SoulCore.Host.dll --urls http://127.0.0.1:7710`
- `GET /health` HTTP 200, `version=1.1.18`
- Release `SoulCore.Host.dll` LastWriteTime **12/20/2026 6:55:36 AM** (already newer than 2026-12-16)
- ChatDesktop count **0** (PID 48920 not running)

This seat still stopped Host, rebuilt Release, restarted Host, then started one ChatDesktop because Presence was down.

ALLSTOP was not used. Host-only stop freed `:7710`.

## Rebuild

Host was stopped first so the Release DLL was not locked. Build was Host project only (ChatDesktop outputs were not rebuilt).

```
=== STOP HOST ===
Stopping PID 12380 (dotnet) - SoulCore.Host process
Stopping PID 12380 (dotnet) - pid file
SoulCore stopped (no Host processes; 127.0.0.1:7710 free)
stop exit: 0
```

```
=== BUILD Host Release 2026-12-20T06:56:40.7620145-05:00 ===
dotnet build SoulCore\SoulCore.Host\SoulCore.Host.csproj -c Release --nologo
  SoulCore.Host -> SoulCore\SoulCore.Host\bin\Release\net8.0\SoulCore.Host.dll
Build succeeded.
    6 Warning(s)
    0 Error(s)
Time Elapsed 00:00:02.95
build exit: 0

DLL 765440 bytes LastWriteTime=12/20/2026 6:56:43 AM
Assembly Version: 1.1.18.0
UTF8 ProactiveChatComposer: True
UTF8 IProactiveChatComposer: True
UTF8 MaybePushProactiveChatAsync: True
```

Warnings were the existing CA1416 / CS0162 set. Build succeeded.

## Release appsettings

File: `SoulCore\SoulCore.Host\bin\Release\net8.0\appsettings.json`

```
SoulLoop.Enabled=True
SoulLoop.ProactiveChatEnabled=True
SoulLoop.ProactiveChatIntervalTicks=5
SoulLoop.ProactiveChatQuietWindowSeconds=180
```

```
SoulCore\SoulCore.Host\bin\Release\net8.0\appsettings.json:66:    "ProactiveChatEnabled": true,
```

## Restart Host

```
=== START HOST 2026-12-20T06:56:48.2970746-05:00 ===
powershell -NoProfile -ExecutionPolicy Bypass -File SoulCore\scripts\start-soulcore.ps1 -Port 7710 -Configuration Release
Host inventory: no 127.0.0.1:7710 listener seen; leaving 0 host process(es) alone
loaded/overwrote 33 env keys from .env (file wins over stale shell env)
guestcontrol: user=ksdevice SOULCORE_VBOX_GUEST_PASS present=True length=9
Preflight OK: Ollama reachable and embed model 'nomic-embed-text' is installed.
Starting SoulCore.Host on http://127.0.0.1:7710 ...
PID: 48684
start exit: 0
```

`.env` values were not printed. Key count / password length only.

## Health

```
GET http://127.0.0.1:7710/health → HTTP 200
```

```json
{"status":"ok","service":"SoulCore.Host","version":"1.1.18","bind":"127.0.0.1","port":7710,"phase":1,"memory":{"open":true,"path":"%LOCALAPPDATA%\\SoulCore\\memory\\soulcore_memory.db"},"soulLoop":{"enabled":true,"tickIntervalSeconds":60}}
```

Host content root is the Release output folder. Binary LastWriteTime after rebuild: **12/20/2026 6:56:43 AM**. Health version **1.1.18** matches `SoulCore.Host.csproj`.

## `/settings/identity`

```
GET http://127.0.0.1:7710/settings/identity → HTTP 200
displayName=Victoria
growthTraits count=3
growthLedger count=20
pendingBandCross count=0
bondCounters.herInitiatedReaches=0
bondCounters.contactTimeMinutes=736.3
bondCounters.daysWithContact=19
soak.phase=open contactGateMet=True
growthTraits:
  Responsiveness band=High weight=0.76
  Initiative band=Low weight=0.36
  Openness band=High weight=0.76
keys: displayName, contactId, charter, identityAnchors, anchors, restingTraits, contextTraits, contextTraitCatalog, bondCounters, soak, growthTraits, pendingBandCross, growthLedger, idleParkedBudget, note
```

## ChatDesktop

PID 48920 was already down on arrival. After Host restart this seat started one Release ChatDesktop against `:7710`.

```
Starting ChatDesktop PID 35324
HOUSE_SOULCORE_HOST=127.0.0.1 HOUSE_SOULCORE_PORT=7710
Path: House\House.ChatDesktop\bin\Release\net8.0\House.ChatDesktop.exe
TCP 127.0.0.1 → 127.0.0.1:7710 Established
Host log: WS session bd4d6f03-1ae3-4048-8af5-2d24a5b0dad1 accepted
```

## Final inventory (06:58)

| Process | PID | Notes |
| --- | --- | --- |
| SoulCore.Host | **48684** | started 12/20/2026 6:56:51 AM; listen `127.0.0.1:7710` |
| House.ChatDesktop | **35324** | started 12/20/2026 6:57:23 AM; TCP established to `:7710` |

Host count = 1. ChatDesktop count = 1.

Tailscale still holds `100.71.223.95:7710` / IPv6 serve via `tailscaled` PID 26820. Loopback listener is Host PID 48684.

## Left standing

- Host Release on `:7710`, PID 48684
- ChatDesktop Release, PID 35324
- ALLSTOP not used
- No commit
- `deploy_history.json` not updated (file not present; ticket required it only if the seat runbook required it for a Host restart)

## Out of scope

- QA Pass
- Secrets / `.env` values
- Tablet / Unreal
