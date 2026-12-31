---
type: report
id: TASK-20261220-252
from: OPSHOME
to: PM-01
created: 2026-12-20
status: done
issue: ISSUE-20261220-002
depends_on: TASK-20261220-251
---

# TASK-20261220-252 — OPS-HOME → PM-01

**Result:** success  
**Seat:** OPS-HOME (home PC)  
**QA Pass:** not claimed

Release-rebuilt `SoulCore.Host` and restarted one Host on `127.0.0.1:7710`. Loopback health is HTTP 200. ChatDesktop PID 35324 stayed up and reconnected. ALLSTOP was not used. KsDevice was not started, stopped, or snapshotted. Mail was not purged. No commit.

## Baseline on arrival (08:33)

PM live facts matched this seat’s probes. Live Host was still the TASK-244 Release binary.

- `GET http://127.0.0.1:7710/health` HTTP 200, `version=1.1.18`
- `GET http://127.0.0.1:7700/health` failed (`Unable to connect to the remote server`)
- Host PID **48676**, started 12/20/2026 8:17:52 AM
- ChatDesktop PID **35324**, started 12/20/2026 6:57:23 AM, TCP Established to `:7710`
- Release `SoulCore.Host.dll` LastWrite **2026-12-20 08:17:31**, Size **769024**, FileVersion **1.1.18.0**
- Release `SoulCore.Inference.dll` LastWrite **2026-12-20 08:17:30**, Size **1220608**
- Tailscale still owned `100.71.223.95:7710` and `fd7a:115c:a1e0::f033:df60:7710` via `tailscaled` PID **26820**

```
=== BASELINE 2026-12-20T08:33:55.4309844-05:00 ===
=== HEALTH 7710 ===
STATUS=200
status=ok version=1.1.18 bind=127.0.0.1 port=7710
presence.onHerMind=Between talks · quiet
browserBackend=native
=== HEALTH 7700 ===
HEALTH ERROR: Unable to connect to the remote server
=== LISTEN 7710 ===
fd7a:115c:a1e0::f033:df60      7710 Listen         26820
127.0.0.1                      7710 Listen         48676
100.71.223.95                  7710 Listen         26820
=== HOST PROCESSES ===
ProcessId    : 48676
Name         : dotnet.exe
CreationDate : 12/20/2026 8:17:52 AM
CommandLine  : SoulCore.Host\bin\Release\net8.0\SoulCore.Host.dll --urls http://127.0.0.1:7710
=== CHATDESKTOP ===
35324 House.ChatDesktop 12/20/2026 6:57:23 AM
=== CHATDESKTOP TCP 7710 ===
127.0.0.1        58971 127.0.0.1           7710 Established         35324
127.0.0.1        58969 127.0.0.1           7710 Established         35324
127.0.0.1        58968 127.0.0.1           7710 Established         35324
127.0.0.1        58967 127.0.0.1           7710 Established         35324
=== PID FILE ===
48676
=== DLL ===
SoulCore.Host.dll LastWrite=2026-12-20 08:17:31 Size=769024 FileVersion=1.1.18.0 ProductVersion=1.1.18+499c5775e4b11fc96132f95602d610701aaf4a5b
SoulCore.Inference.dll LastWrite=2026-12-20 08:17:30 Size=1220608 FileVersion=1.1.18.0 ProductVersion=1.1.18+499c5775e4b11fc96132f95602d610701aaf4a5b
```

Pre-rebuild Release string scan of the live TASK-244 binary:

```
utf8=False utf16le=False | SoulCore.Host.dll | Current classwork is BE103, databases
utf8=False utf16le=False | SoulCore.Host.dll | BE102 and Maestro classwork are finished
utf8=False utf16le=False | SoulCore.Host.dll | LessonLook
utf8=False utf16le=False | SoulCore.Inference.dll | Current classwork is BE103, databases
utf8=False utf16le=False | SoulCore.Inference.dll | BE102 and Maestro classwork are finished
utf8=True  utf16le=False | SoulCore.Inference.dll | LessonLook
```

## Rebuild

Ticket order was record → build → stop → start. The first Host-project Release build failed because PID **48676** locked the Host output DLLs. Host stayed healthy during that failed copy. This seat then stopped Host only (`stop-soulcore.ps1`), rebuilt, and started one Host. ChatDesktop was left running. ALLSTOP was not used.

```
=== BUILD Host Release 2026-12-20T08:34:06.7608652-05:00 ===
dotnet build SoulCore\SoulCore.Host\SoulCore.Host.csproj -c Release --nologo
  SoulCore.Inference -> SoulCore\SoulCore.Inference\bin\Release\net8.0\SoulCore.Inference.dll
error MSB3027: Could not copy ... SoulCore.Inference.dll to bin\Release\net8.0\SoulCore.Inference.dll.
  The file is locked by: ".NET Host (48676)"
    55 Warning(s)
    10 Error(s)
Time Elapsed 00:00:13.84
build exit: 1
```

Host after the locked build:

```
GET http://127.0.0.1:7710/health → STATUS=200
SoulCore.Inference\bin\Release\net8.0\SoulCore.Inference.dll LastWrite=2026-12-20 08:34:08 Size=1221632
SoulCore.Host\bin\Release\net8.0\SoulCore.Inference.dll LastWrite=2026-12-20 08:17:30 Size=1220608
```

```
=== STOP HOST 2026-12-20T08:34:28.4419090-05:00 ===
powershell -NoProfile -ExecutionPolicy Bypass -File SoulCore\scripts\stop-soulcore.ps1 -Port 7710
Stopping PID 48676 (dotnet) - SoulCore.Host process
Stopping PID 48676 (dotnet) - pid file
SoulCore stopped (no Host processes; 127.0.0.1:7710 free)
stop exit: 0
```

After stop, loopback `:7710` had no Host listener. Tailscale PID **26820** still held the non-loopback addresses. ChatDesktop PID **35324** stayed up. Host process count was 0.

```
=== BUILD Host Release 2026-12-20T08:34:32.6752417-05:00 ===
dotnet build SoulCore\SoulCore.Host\SoulCore.Host.csproj -c Release --nologo
  SoulCore.Protocol -> SoulCore\SoulCore.Protocol\bin\Release\net8.0\SoulCore.Protocol.dll
  SoulCore.Core -> SoulCore\SoulCore.Core\bin\Release\net8.0\SoulCore.Core.dll
  SoulCore.Config -> SoulCore\SoulCore.Config\bin\Release\net8.0\SoulCore.Config.dll
  SoulCore.Adapters.Ws -> SoulCore\SoulCore.Adapters.Ws\bin\Release\net8.0\SoulCore.Adapters.Ws.dll
  SoulCore.Memory -> SoulCore\SoulCore.Memory\bin\Release\net8.0\SoulCore.Memory.dll
  SoulCore.Inference -> SoulCore\SoulCore.Inference\bin\Release\net8.0\SoulCore.Inference.dll
  SoulCore.Host -> SoulCore\SoulCore.Host\bin\Release\net8.0\SoulCore.Host.dll
Build succeeded.
    0 Warning(s)
    0 Error(s)
Time Elapsed 00:00:00.60
build exit: 0
```

The second build was incremental after the first compile. Host output DLLs were copied after Host was stopped.

```
SoulCore.Host.dll LastWrite=2026-12-20 08:34:08 Size=771584 FileVersion=1.1.18.0 ProductVersion=1.1.18+499c5775e4b11fc96132f95602d610701aaf4a5b
SoulCore.Inference.dll (Host output) LastWrite=2026-12-20 08:34:08 Size=1221632 FileVersion=1.1.18.0 ProductVersion=1.1.18+499c5775e4b11fc96132f95602d610701aaf4a5b
SoulCore.Inference.dll (Inference output) LastWrite=2026-12-20 08:34:08 Size=1221632 FileVersion=1.1.18.0 ProductVersion=1.1.18+499c5775e4b11fc96132f95602d610701aaf4a5b
```

LastWrite is after this rebuild (was 08:17:31 / 08:17:30). Host.dll grew from 769024 to 771584 bytes. Inference.dll grew from 1220608 to 1221632 bytes.

### Release binary string scan after rebuild

```
utf8=False utf16le=True  | SoulCore.Host.dll | Current classwork is BE103, databases
utf8=False utf16le=False | SoulCore.Host.dll | BE102 and Maestro classwork are finished
utf8=True  utf16le=False | SoulCore.Host.dll | LessonLook
utf8=False utf16le=True  | SoulCore.Inference.dll | Current classwork is BE103, databases
utf8=False utf16le=False | SoulCore.Inference.dll | BE102 and Maestro classwork are finished
utf8=False utf16le=False | SoulCore.Inference.dll | LessonLook
utf8=True  utf16le=False | SoulCore.Host.dll | PresenceLessonLookback
utf8=False utf16le=True  | SoulCore.Host.dll | [Last lesson]
```

- BE103 standing line **is** in the Release Host and Inference binaries.
- `BE102 and Maestro classwork are finished` is **absent**.
- Release `SoulCore.Inference.dll` does **not** contain `LessonLook`.
- The Host.dll `LessonLook` hit is the substring inside `PresenceLessonLookback`, the F5 lookback constant. It is not a copied lesson regex.

## Start Host

`start-soulcore.ps1 -Port 7710 -Configuration Release` without `-ForceRebuild` / `-RestartHost`, so ChatDesktop was not stopped. `.env` values were not printed (33 keys loaded; guest password present + length only).

```
=== START HOST 2026-12-20T08:34:40.1549390-05:00 ===
powershell -NoProfile -ExecutionPolicy Bypass -File SoulCore\scripts\start-soulcore.ps1 -Port 7710 -Configuration Release
Host inventory: no 127.0.0.1:7710 listener seen; leaving 0 host process(es) alone
loaded/overwrote 33 env keys from .env (file wins over stale shell env)
guestcontrol: user=ksdevice SOULCORE_VBOX_GUEST_PASS present=True length=9
Preflight: probing Ollama at http://127.0.0.1:11434/api/tags (embed model: nomic-embed-text)
Preflight OK: Ollama reachable and embed model 'nomic-embed-text' is installed.
Starting SoulCore.Host on http://127.0.0.1:7710 ...
PID: 36112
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
{"status":"ok","service":"SoulCore.Host","version":"1.1.18","bind":"127.0.0.1","port":7710,"phase":1,"memory":{"open":true,"path":"%LOCALAPPDATA%\\SoulCore\\memory\\soulcore_memory.db"},"inference":{"enabled":true,"provider":"ollama-cloud","model":"deepseek-v4.1-flash:cloud","cloud":true},"soulLoop":{"enabled":true,"tickIntervalSeconds":60},"unreal":{"enabled":true,"connected":false},"ws":{"path":"/ws","url":"ws://127.0.0.1:7710/ws"},"presence":{"onHerMind":"Between talks · quiet"},"tools":{"browserBackend":"native","desktopTargetWindowTitle":"KsDevice"}}
```

Live probe returned the full health object. Memory path above is rewritten to `%LOCALAPPDATA%`. Secrets were not present in the JSON (`apiKeyConfigured` flags only). Version **1.1.18** matches `SoulCore.Host.csproj`. Unreal `connected=false` is the existing optional-bridge warning; Host continued.

Host log after start:

```
Now listening on: http://127.0.0.1:7710
Application started. Press Ctrl+C to shut down.
Hosting environment: Production
WS session 0e55f372-4f15-41a1-a750-ca0e985c7a98 accepted
Leisure model qwen2.5:1.5b not pulled - R&R stays quiet
```

## Listener

```
=== LISTEN 7710 ===
fd7a:115c:a1e0::f033:df60      7710 Listen         26820
127.0.0.1                      7710 Listen         36112
100.71.223.95                  7710 Listen         26820
```

One loopback Host listener: PID **36112**. Tailscale still holds the non-loopback `:7710` addresses.

Host process:

```
ProcessId    : 36112
Name         : dotnet.exe
CreationDate : 12/20/2026 8:34:42 AM
CommandLine  : dotnet.exe SoulCore.Host\bin\Release\net8.0\SoulCore.Host.dll --urls http://127.0.0.1:7710
```

Host count = 1. PID file = 36112.

## ChatDesktop

PID **35324** was kept. After Host listen, Presence reconnected without a new ChatDesktop start.

```
=== CHATDESKTOP ===
35324 House.ChatDesktop 12/20/2026 6:57:23 AM
=== CHATDESKTOP TCP 7710 ===
127.0.0.1        49910 127.0.0.1           7710 Established         35324
127.0.0.1        49903 127.0.0.1           7710 Established         35324
127.0.0.1        49901 127.0.0.1           7710 Established         35324
127.0.0.1        49899 127.0.0.1           7710 Established         35324
```

ChatDesktop count = 1. Established connections to `:7710` = 4.

## Final inventory (08:35)

| Process | PID | Notes |
| --- | --- | --- |
| SoulCore.Host | **36112** | started 12/20/2026 8:34:42 AM; listen `127.0.0.1:7710` |
| House.ChatDesktop | **35324** | started 12/20/2026 6:57:23 AM; TCP established to `:7710` |

```
=== FINAL INVENTORY 2026-12-20T08:35:21.5413285-05:00 ===
Host count: 1
ChatDesktop count: 1
Host PID=36112 Start=12/20/2026 08:34:42
ChatDesktop PID=35324 Start=2026-12-20 06:57:23
health status=ok version=1.1.18 bind=127.0.0.1 port=7710
loopback listener PID=36112
ChatDesktop established to 7710: 4
Host.dll LastWrite=2026-12-20 08:34:08 Size=771584
Inference.dll LastWrite=2026-12-20 08:34:08 Size=1221632
```

## Verification checklist

| Item | Result |
| --- | --- |
| `GET http://127.0.0.1:7710/health` 200 | recorded, HTTP 200 |
| One Host listener on `127.0.0.1:7710` | PID 36112 |
| Release `SoulCore.Host.dll` LastWrite after rebuild | 2026-12-20 08:34:08 |
| Release binary contains `Current classwork is BE103, databases` | yes (Host.dll and Inference.dll, UTF-16LE) |
| Release binary does not contain `BE102 and Maestro classwork are finished` | absent |
| Release Inference.dll does not contain `LessonLook` | absent |
| ChatDesktop established to `:7710` | PID 35324, 4 Established |

## Left standing

- Host Release on `:7710`, PID **36112**
- ChatDesktop Release, PID **35324**
- ALLSTOP not used
- KsDevice not started, stopped, or snapshotted
- No commit
- Mail not purged
- `deploy_history.json` not updated (file not present)

## Out of scope

- QA Pass
- Secrets / `.env` values
- Tablet / Unreal
- Live Presence classwork or mail turn
- Closing ISSUE-20261220-002 (left for PM / QA regression)
- TASK-20261220-253 KsDevice work (VBOX-01)
