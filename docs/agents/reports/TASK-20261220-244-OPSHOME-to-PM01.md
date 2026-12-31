---
type: report
id: TASK-20261220-244
from: OPSHOME
to: PM-01
created: 2026-12-20
status: done
issue: ISSUE-20261220-003
---

# TASK-20261220-244 — OPS-HOME → PM-01

**Result:** success  
**Seat:** OPS-HOME (home PC)  
**QA Pass:** not claimed

Release-rebuilt `SoulCore.Host` and started one Host on `127.0.0.1:7710`. Loopback health is HTTP 200. ChatDesktop PID 35324 stayed up and reconnected. ALLSTOP was not used. Mail was not purged. No commit.

## Baseline on arrival (08:16–08:17)

PM live facts matched this seat’s probes:

- `GET http://127.0.0.1:7710/health` failed (`Unable to connect to the remote server`)
- `GET http://127.0.0.1:7700/health` failed the same way
- No `SoulCore.Host` / `dotnet` Host process
- ChatDesktop PID **35324** still running from `12/20/2026 6:57:23 AM`
- ChatDesktop TCP to `:7710` was `SynSent`
- Release `SoulCore.Host.dll` LastWrite **12/20/2026 06:56:43**, Size **765440**, FileVersion **1.1.18.0**
- Tailscale still owned `100.71.223.95:7710` and `fd7a:115c:a1e0::f033:df60:7710` via `tailscaled` PID **26820**
- Loopback `127.0.0.1:7710` had no listener

```
=== HEALTH 7710 ===
HEALTH ERROR: Unable to connect to the remote server
=== HEALTH 7700 ===
HEALTH ERROR: Unable to connect to the remote server
=== LISTEN 7710 ===
fd7a:115c:a1e0::f033:df60      7710 Listen         26820
100.71.223.95                  7710 Listen         26820
=== HOST PROCESSES ===
ProcessId    : 35324
Name         : House.ChatDesktop.exe
CreationDate : 12/20/2026 6:57:23 AM
=== CHATDESKTOP TCP 7710 ===
127.0.0.1        58843 127.0.0.1           7710 SynSent         35324
=== DLL ===
LastWrite=12/20/2026 06:56:43
Size=765440
FileVersion=1.1.18.0
ProductVersion=1.1.18+499c5775e4b11fc96132f95602d610701aaf4a5b
```

### Why Host was down

Cause is **not proven**. Observed clues only:

- Morning Host PID **48684** (started 06:56:51, recorded healthy in TASK-20261220-238) was not running
- Pid file still contained `48684`
- Host log last write **12/20/2026 08:12:02 AM**, size 102897
- Log tail ended in normal SoulLoop / leisure / proactive-chat lines; no shutdown, unhandled-exception, or crash stack
- Application error events in the last 3 hours matching SoulCore/dotnet/Host: none returned

This seat does not invent a kill/crash cause from those facts.

## Rebuild

Host was already down, so the Release DLL was not locked. Host project only. ChatDesktop was left running.

```
=== BUILD Host Release 2026-12-20T08:17:28.7392372-05:00 ===
dotnet build SoulCore\SoulCore.Host\SoulCore.Host.csproj -c Release --nologo
  SoulCore.Inference -> SoulCore\SoulCore.Inference\bin\Release\net8.0\SoulCore.Inference.dll
  SoulCore.Host -> SoulCore\SoulCore.Host\bin\Release\net8.0\SoulCore.Host.dll
Build succeeded.
    6 Warning(s)
    0 Error(s)
Time Elapsed 00:00:02.56
build exit: 0

SoulCore.Host.dll Size=769024 LastWrite=12/20/2026 08:17:31 FileVersion=1.1.18.0 ProductVersion=1.1.18+499c5775e4b11fc96132f95602d610701aaf4a5b
SoulCore.Inference.dll Size=1220608 LastWrite=12/20/2026 08:17:30 FileVersion=1.1.18.0 ProductVersion=1.1.18+499c5775e4b11fc96132f95602d610701aaf4a5b
```

Warnings were the existing CS0162 / CA1416 set. Build succeeded. Host.dll grew from 765440 to 769024 bytes. LastWrite is after this rebuild (was 06:56:43).

### Release binary picked up current classwork / purge source

UTF-16LE byte scan of Release outputs after rebuild:

```
SoulCore.Inference.dll utf16le=True | When Kayleigh says classwork or a lesson is started, the VM is open, or asks you to do the lesson:
SoulCore.Inference.dll utf16le=True | desktop_screenshot first, then attempt the exercise visible on that frame.
SoulCore.Inference.dll utf16le=True | Do not treat an open lesson as empty, and do not ask her to name the first exercise when the screenshot already shows it.
SoulCore.Inference.dll utf16le=False | BE102 and Maestro classwork are finished until Kayleigh says the next course is open
SoulCore.Inference.dll utf16le=False | Do not open Maestro or the Learn tab on your own
SoulCore.Host.dll utf16le=True | If Kayleigh asks for classwork, a lesson, or says the VM is open, do that work.
SoulCore.Host.dll utf16le=True | If a lesson or classwork is still open, reply with exactly SILENT.
```

Source `ComputerUseGuidance.cs` / `ChatSendHandler.cs` had no `BE102 and Maestro classwork are finished` match. Maestro-finished standing line is absent from the rebuilt Release Inference DLL.

## Start Host

`start-soulcore.ps1 -Port 7710 -Configuration Release` without `-ForceRebuild` / `-RestartHost`, so ChatDesktop was not stopped. `.env` values were not printed (33 keys loaded; guest password present + length only).

```
=== START HOST 2026-12-20T08:17:50.3965063-05:00 ===
powershell -NoProfile -ExecutionPolicy Bypass -File SoulCore\scripts\start-soulcore.ps1 -Port 7710 -Configuration Release
Host inventory: no 127.0.0.1:7710 listener seen; leaving 0 host process(es) alone
loaded/overwrote 33 env keys from .env (file wins over stale shell env)
guestcontrol: user=ksdevice SOULCORE_VBOX_GUEST_PASS present=True length=9
Preflight: probing Ollama at http://127.0.0.1:11434/api/tags (embed model: nomic-embed-text)
Preflight OK: Ollama reachable and embed model 'nomic-embed-text' is installed.
Starting SoulCore.Host on http://127.0.0.1:7710 ...
PID: 48676
PID file: SoulCore\scripts\.soulcore-host.pid
Log: SoulCore\scripts\.soulcore-host.log
Health: http://127.0.0.1:7710/health
start exit: 0
```

Bind succeeded. ALLSTOP was not used.

## Health

```
GET http://127.0.0.1:7710/health → HTTP 200
STATUS=200
```

```json
{"status":"ok","service":"SoulCore.Host","version":"1.1.18","bind":"127.0.0.1","port":7710,"phase":1,"memory":{"open":true,"path":"%LOCALAPPDATA%\\SoulCore\\memory\\soulcore_memory.db"},"inference":{"enabled":true,"provider":"ollama-cloud","model":"deepseek-v4.1-flash:cloud","cloud":true},"soulLoop":{"enabled":true,"tickIntervalSeconds":60},"unreal":{"enabled":true,"connected":false},"ws":{"path":"/ws","url":"ws://127.0.0.1:7710/ws"}}
```

Live probe returned the full health object. Memory path above is rewritten to `%LOCALAPPDATA%`. Secrets were not present in the JSON (`apiKeyConfigured` flags only). Version **1.1.18** matches `SoulCore.Host.csproj`. Unreal `connected=false` is the existing optional-bridge warning; Host continued.

Host log after start:

```
SoulCore.Host listening on http://127.0.0.1:7710 (health: /health, ws: /ws)
Now listening on: http://127.0.0.1:7710
Application started.
WS session ffe20d76-14e3-4c37-a4c1-ab5540bb25ef accepted
```

## Listener

```
=== LISTEN 7710 ===
fd7a:115c:a1e0::f033:df60      7710 Listen         26820
127.0.0.1                      7710 Listen         48676
100.71.223.95                  7710 Listen         26820
```

One loopback Host listener: PID **48676**. Tailscale still holds the non-loopback `:7710` addresses.

Host process:

```
ProcessId    : 48676
Name         : dotnet.exe
CreationDate : 12/20/2026 8:17:52 AM
CommandLine  : dotnet.exe SoulCore.Host\bin\Release\net8.0\SoulCore.Host.dll --urls http://127.0.0.1:7710
```

Host count = 1.

## ChatDesktop

PID **35324** was kept. After Host listen, Presence reconnected without a new ChatDesktop start.

```
=== CHATDESKTOP ===
35324 House.ChatDesktop 12/20/2026 6:57:23 AM
=== CHATDESKTOP TCP 7710 ===
127.0.0.1        58971 127.0.0.1           7710 Established         35324
127.0.0.1        58969 127.0.0.1           7710 Established         35324
127.0.0.1        58968 127.0.0.1           7710 Established         35324
127.0.0.1        58967 127.0.0.1           7710 Established         35324
```

ChatDesktop count = 1.

## Final inventory (08:18)

| Process | PID | Notes |
| --- | --- | --- |
| SoulCore.Host | **48676** | started 12/20/2026 8:17:52 AM; listen `127.0.0.1:7710` |
| House.ChatDesktop | **35324** | started 12/20/2026 6:57:23 AM; TCP established to `:7710` |

```
=== FINAL INVENTORY 2026-12-20T08:18:22.0887763-05:00 ===
Host count: 1
ChatDesktop count: 1
Host PID=48676 Start=12/20/2026 08:17:52
ChatDesktop PID=35324 Start=12/20/2026 06:57:23
health status=ok version=1.1.18 bind=127.0.0.1 port=7710
loopback listener PID=48676
```

## Left standing

- Host Release on `:7710`, PID **48676**
- ChatDesktop Release, PID **35324**
- ALLSTOP not used
- No commit
- Mail not purged
- `deploy_history.json` not updated (file not present)

## Out of scope

- QA Pass
- Secrets / `.env` values
- Tablet / Unreal
- Closing ISSUE-20261220-003 (left for PM / QA regression)
