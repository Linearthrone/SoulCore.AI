---
type: report
id: TASK-20261227-262
from: OPSHOME
to: PM-01
created: 2026-12-27
status: done
issue: ISSUE-20261227-001
depends_on: TASK-20261227-261
priority: P1
---

# TASK-20261227-262 — OPS-HOME → PM-01

**Result:** success  
**Seat:** OPS-HOME (home PC)  
**QA Pass:** not claimed

Release-rebuilt `SoulCore.Host` and restarted one Host on `127.0.0.1:7710`. Loopback health is HTTP 200, version **1.1.19**. Release Host.dll and Inference.dll now contain the TASK-256/259 desk screenshot chat-media markers. ChatDesktop PID **34568** stayed up and reconnected. ALLSTOP was not used. KsDevice was not started, stopped, or snapshotted. No Presence lesson/screenshot desk turn was sent. Mail was not purged. No commit. Operator context: LinearThrone home PC.

## Baseline on arrival (20:50)

PM live facts matched this seat’s probes. Live Host was still the 2026-12-22 Release 1.1.19 binary.

- `GET http://127.0.0.1:7710/health` HTTP 200, `version=1.1.19`
- `GET http://127.0.0.1:7700/health` failed (`Unable to connect to the remote server`)
- Host PID **14796**, started 12/27/2026 1:08:39 PM
- ChatDesktop PID **34568**, started 12/27/2026 1:08:16 PM, TCP Established to `:7710`
- Release `SoulCore.Host.dll` LastWrite **2026-12-22 06:48:43**, Size **771584**, FileVersion **1.1.19.0**
- Release `SoulCore.Inference.dll` LastWrite **2026-12-22 06:48:42**, Size **1221632**
- Tailscale still owned `100.71.223.95:7710` and `fd7a:115c:a1e0::f033:df60:7710` via PID **19736**

```
=== BASELINE 2026-12-27T20:50:04.1788519-05:00 ===
=== HEALTH 7710 ===
STATUS=200
status=ok version=1.1.19 bind=127.0.0.1 port=7710
presence.onHerMind=Between talks · quiet
inference.provider=ollama-cloud model=deepseek-v4.1-flash:cloud visionSidecar=True
browserBackend=native desktopBackend=cua
=== HEALTH 7700 ===
HEALTH ERROR: Unable to connect to the remote server
=== LISTEN 7710 ===
fd7a:115c:a1e0::f033:df60      7710 Listen         19736
127.0.0.1                      7710 Listen         14796
100.71.223.95                  7710 Listen         19736
=== HOST PROCESSES ===
ProcessId    : 14796
Name         : dotnet.exe
CreationDate : 12/27/2026 1:08:39 PM
CommandLine  : SoulCore.Host\bin\Release\net8.0\SoulCore.Host.dll --urls http://127.0.0.1:7710
=== CHATDESKTOP ===
34568 House.ChatDesktop 12/27/2026 1:08:16 PM
=== CHATDESKTOP TCP 7710 ===
127.0.0.1        50284 127.0.0.1           7710 Established         34568
=== PID FILE ===
14796
=== DLL ===
SoulCore.Host.dll LastWrite=2026-12-22 06:48:43 Size=771584 FileVersion=1.1.19.0 ProductVersion=1.1.19+499c5775e4b11fc96132f95602d610701aaf4a5b
SoulCore.Inference.dll LastWrite=2026-12-22 06:48:42 Size=1221632 FileVersion=1.1.19.0 ProductVersion=1.1.19+499c5775e4b11fc96132f95602d610701aaf4a5b
Host count: 1
ChatDesktop count: 1
```

Pre-rebuild Release string scan of the live 2026-12-22 binary (byte scan):

```
utf8=False utf16le=False | SoulCore.Host.dll | StoreDeskTurnScreenshotAsync
utf8=False utf16le=False | SoulCore.Host.dll | IsVisionCaptureTool
utf8=False utf16le=False | SoulCore.Host.dll | MaxInboundImageBytes
utf8=False utf16le=False | SoulCore.Inference.dll | Sidecar returned no description
utf8=False utf16le=False | SoulCore.Inference.dll | IsVisionCaptureTool
utf8=False utf16le=False | SoulCore.Inference.dll | TryReadRawImageBytes
```

Live Release binaries on arrival did **not** contain the TASK-256/259 markers. That matches QA-260.

## Rebuild

Ticket order was record → build → stop → start. The first Host-project Release build failed because PID **14796** locked the Host output DLLs. Host stayed healthy during that failed copy. This seat then stopped Host only (`stop-soulcore.ps1 -Port 7710`), rebuilt, and started one Host. ChatDesktop was left running. ALLSTOP was not used.

```
=== BUILD Host Release 2026-12-27T20:50:16.5144635-05:00 ===
dotnet build SoulCore\SoulCore.Host\SoulCore.Host.csproj -c Release --nologo
  SoulCore.Inference -> SoulCore\SoulCore.Inference\bin\Release\net8.0\SoulCore.Inference.dll
error MSB3027: Could not copy ... SoulCore.Inference.dll to bin\Release\net8.0\SoulCore.Inference.dll.
  The file is locked by: ".NET Host (14796)"
    16 Warning(s)
    2 Error(s)
Time Elapsed 00:00:14.26
build exit: 1
```

Host after the locked build:

```
GET http://127.0.0.1:7710/health → STATUS=200
status=ok version=1.1.19
SoulCore.Inference\bin\Release\net8.0\SoulCore.Inference.dll LastWrite=2026-12-27 20:50:18 Size=1222144
SoulCore.Host\bin\Release\net8.0\SoulCore.Inference.dll LastWrite=2026-12-22 06:48:42 Size=1221632
SoulCore.Host\bin\Release\net8.0\SoulCore.Host.dll LastWrite=2026-12-22 06:48:43 Size=771584
```

```
=== STOP HOST 2026-12-27T20:50:36.1556880-05:00 ===
powershell -NoProfile -ExecutionPolicy Bypass -File SoulCore\scripts\stop-soulcore.ps1 -Port 7710
Stopping PID 14796 (dotnet) - SoulCore.Host process
Stopping PID 14796 (dotnet) - pid file
SoulCore stopped (no Host processes; 127.0.0.1:7710 free)
stop exit: 0
```

After stop, loopback `:7710` had no Host listener. Tailscale PID **19736** still held the non-loopback addresses. ChatDesktop PID **34568** stayed up. Host process count was 0.

```
=== BUILD Host Release 2026-12-27T20:50:43.4581996-05:00 ===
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
Time Elapsed 00:00:00.98
build exit: 0
```

The second build was incremental after the first compile. Host output DLLs were copied after Host was stopped.

```
SoulCore.Host.dll LastWrite=2026-12-27 20:50:19 Size=776192 FileVersion=1.1.19.0 ProductVersion=1.1.19+499c5775e4b11fc96132f95602d610701aaf4a5b
SoulCore.Inference.dll (Host output) LastWrite=2026-12-27 20:50:18 Size=1222144 FileVersion=1.1.19.0 ProductVersion=1.1.19+499c5775e4b11fc96132f95602d610701aaf4a5b
SoulCore.Inference.dll (Inference output) LastWrite=2026-12-27 20:50:18 Size=1222144 FileVersion=1.1.19.0 ProductVersion=1.1.19+499c5775e4b11fc96132f95602d610701aaf4a5b
```

LastWrite is after this rebuild (was 2026-12-22 06:48:43 / 06:48:42). Host.dll grew from 771584 to 776192 bytes. Inference.dll grew from 1221632 to 1222144 bytes. Product version stayed **1.1.19**.

### Release binary string scan after rebuild

Byte scan of the Host-output Release DLLs. UTF-16LE user strings were searched as raw bytes so odd alignment is not missed.

```
utf8=True  utf16le=False | SoulCore.Host.dll | StoreDeskTurnScreenshotAsync
utf8=True  utf16le=False | SoulCore.Host.dll | IsVisionCaptureTool
utf8=True  utf16le=False | SoulCore.Host.dll | MaxInboundImageBytes
utf8=False utf16le=True  | SoulCore.Inference.dll | Sidecar returned no description
utf8=True  utf16le=False | SoulCore.Inference.dll | IsVisionCaptureTool
utf8=False utf16le=False | SoulCore.Inference.dll | TryReadRawImageBytes
```

- Release `SoulCore.Host.dll` **contains** `StoreDeskTurnScreenshotAsync`, `IsVisionCaptureTool`, and `MaxInboundImageBytes`.
- Release `SoulCore.Inference.dll` **contains** `Sidecar returned no description` (UTF-16LE) and `IsVisionCaptureTool`.
- Release `SoulCore.Inference.dll` does **not** contain `TryReadRawImageBytes`.

## Start Host

`start-soulcore.ps1 -Port 7710 -Configuration Release` without `-ForceRebuild` / `-RestartHost`, so ChatDesktop was not stopped. `.env` values were not printed (33 keys loaded; guest password present + length only).

```
=== START HOST 2026-12-27T20:51:03.3733771-05:00 ===
powershell -NoProfile -ExecutionPolicy Bypass -File SoulCore\scripts\start-soulcore.ps1 -Port 7710 -Configuration Release
Host inventory: no 127.0.0.1:7710 listener seen; leaving 0 host process(es) alone
loaded/overwrote 33 env keys from .env (file wins over stale shell env)
guestcontrol: user=ksdevice SOULCORE_VBOX_GUEST_PASS present=True length=9
Preflight: probing Ollama at http://127.0.0.1:11434/api/tags (embed model: nomic-embed-text)
Preflight OK: Ollama reachable and embed model 'nomic-embed-text' is installed.
Starting SoulCore.Host on http://127.0.0.1:7710 ...
PID: 31196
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
{"status":"ok","service":"SoulCore.Host","version":"1.1.19","bind":"127.0.0.1","port":7710,"phase":1,"tasks":{"count":2,"runningId":null},"idleParkedBudget":{"localDay":"2026-12-27","advancesUsed":1,"advancesCap":3,"toolMinutesUsed":49.409,"toolMinutesCap":45,"exhausted":true,"activeTaskId":null,"exhaustReason":"tool_time_cap"},"ws":{"path":"/ws","url":"ws://127.0.0.1:7710/ws"},"memory":{"open":true,"path":"%USERPROFILE%\\AppData\\Local\\SoulCore\\memory\\soulcore_memory.db"},"inference":{"enabled":true,"provider":"ollama-cloud","model":"deepseek-v4.1-flash:cloud","cloud":true,"leisureModel":"qwen2.5:1.5b","baseUrl":"https://ollama.com","embeddingsEnabled":true,"embeddingModel":"nomic-embed-text","embeddingBaseUrl":"loopback","apiKeyConfigured":true,"visionSidecar":true,"visionModel":"syn:large:vision","visionApiKeyConfigured":true},"soulLoop":{"enabled":true,"tickIntervalSeconds":60},"unreal":{"enabled":true,"target":"ws://house-victoria:8888","connected":false},"presence":{"currentActivity":"","activitySource":"life","activityUpdatedAt":null,"onHerMind":"Between talks · quiet"},"tools":{"allowDesktopCapture":true,"allowBrowserCapture":true,"allowComputerControl":true,"softCursorRestore":true,"vmEmbedPane":true,"allowMt4Read":false,"allowMt4Trade":false,"allowEmailRead":true,"allowEmailSend":false,"allowEmailDelete":true,"allowGuestSudo":true,"desktopBackend":"cua","browserBackend":"native","mt4Backend":"llmod","desktopTargetWindowTitle":"KsDevice","cuaDriverAvailable":true,"cuaDriverPath":"%USERPROFILE%\\AppData\\Local\\Programs\\Cua\\cua-driver\\bin\\cua-driver.exe","scope":"session","note":"Session gates until Host restart. Seeded from Tools in appsettings.json. Presence Settings → Tools & Access → Embed VirtualBox in Her screen toggles VmEmbedPane (KsDevice HWND)."},"charter":{"anchors":18,"locked":18,"fullyLocked":true,"mode":"locked"},"safety":{"drift":{"activeDriftCount":0,"sloExceeded":false,"oldestDriftMinutes":0},"spend":{"totalTokensIn":0,"totalTokensOut":0,"estimatedCostUsd":0,"monthlyCapUsd":30,"capExceeded":false}},"sms":{"allowlistConfigured":false,"allowlistCount":0,"victoriaMdnConfigured":true,"victoriaMdnLength":12,"outboundEnabled":true,"autoReplyEnabled":true,"inboundUsesToolLoop":true}}
```

Live probe returned the full health object. Local filesystem paths above are rewritten to `%USERPROFILE%`. Secrets were not present in the JSON (`apiKeyConfigured` flags only). Version **1.1.19** matches `SoulCore.Host.csproj`. Unreal `connected=false` is the existing optional-bridge warning; Host continued.

Host log after start (paths omitted):

```
Now listening on: http://127.0.0.1:7710
Application started. Press Ctrl+C to shut down.
Hosting environment: Production
WS session 408a02f6-8f06-4fd0-a321-97be2938632d accepted
Leisure model qwen2.5:1.5b not pulled - R&R stays quiet
```

## Listener

```
=== LISTEN 7710 ===
fd7a:115c:a1e0::f033:df60      7710 Listen         19736
127.0.0.1                      7710 Listen         31196
100.71.223.95                  7710 Listen         19736
```

One loopback Host listener: PID **31196**. Tailscale still holds the non-loopback `:7710` addresses.

Host process:

```
ProcessId    : 31196
Name         : dotnet.exe
CreationDate : 12/27/2026 8:51:05 PM
CommandLine  : dotnet.exe SoulCore.Host\bin\Release\net8.0\SoulCore.Host.dll --urls http://127.0.0.1:7710
```

Host count = 1. PID file = 31196.

## ChatDesktop

PID **34568** was kept. After Host listen, Presence reconnected without a new ChatDesktop start. ChatDesktop was not rebuilt.

```
=== CHATDESKTOP ===
34568 House.ChatDesktop 12/27/2026 1:08:16 PM
=== CHATDESKTOP TCP 7710 ===
127.0.0.1        64723 127.0.0.1           7710 Established         34568
127.0.0.1        57413 127.0.0.1           7710 Established         34568
127.0.0.1        57412 127.0.0.1           7710 Established         34568
127.0.0.1        57409 127.0.0.1           7710 Established         34568
127.0.0.1        50520 127.0.0.1           7710 Established         34568
127.0.0.1        50518 127.0.0.1           7710 Established         34568
127.0.0.1        50517 127.0.0.1           7710 Established         34568
127.0.0.1        50516 127.0.0.1           7710 Established         34568
```

ChatDesktop count = 1. Established connections to `:7710` = 8.

## Final inventory (20:51)

| Process | PID | Notes |
| --- | --- | --- |
| SoulCore.Host | **31196** | started 12/27/2026 8:51:05 PM; listen `127.0.0.1:7710` |
| House.ChatDesktop | **34568** | started 12/27/2026 1:08:16 PM; TCP established to `:7710` |

```
=== FINAL INVENTORY 2026-12-27T20:51:40.4142671-05:00 ===
Host count: 1
ChatDesktop count: 1
Host PID=31196 Start=12/27/2026 20:51:05
ChatDesktop PID=34568 Start=2026-12-27 13:08:16
health status=ok version=1.1.19 bind=127.0.0.1 port=7710
loopback listener PID=31196
ChatDesktop established to 7710: 8
Host.dll LastWrite=2026-12-27 20:50:19 Size=776192
Inference.dll LastWrite=2026-12-27 20:50:18 Size=1222144
```

## Verification checklist

| Item | Result |
| --- | --- |
| `GET http://127.0.0.1:7710/health` 200 | recorded, HTTP 200, version 1.1.19 |
| One Host listener on `127.0.0.1:7710` | PID 31196 |
| Release `SoulCore.Host.dll` LastWrite after rebuild | 2026-12-27 20:50:19 |
| Release Host.dll contains `StoreDeskTurnScreenshotAsync` | yes (UTF-8) |
| Release Host.dll contains `IsVisionCaptureTool` | yes (UTF-8) |
| Release Host.dll contains `MaxInboundImageBytes` | yes (UTF-8) |
| Release Inference.dll contains `Sidecar returned no description` | yes (UTF-16LE) |
| Release Inference.dll contains `IsVisionCaptureTool` | yes (UTF-8) |
| Release Inference.dll does not contain `TryReadRawImageBytes` | absent |
| ChatDesktop established to `:7710` | PID 34568, 8 Established |

## Left standing

- Host Release on `:7710`, PID **31196**
- ChatDesktop Release, PID **34568**
- ALLSTOP not used
- KsDevice not started, stopped, or snapshotted
- No commit
- Mail not purged
- `deploy_history.json` not updated (file not present)
- `docs/版本变更记录.md` not updated (file not present)

## Out of scope

- QA Pass
- Secrets / `.env` values
- Tablet / Unreal
- Live Presence lesson / screenshot desk turn (QA owns the live check)
- Closing ISSUE-20261227-001 (left for PM / QA live regression)
