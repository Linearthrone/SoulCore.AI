# Shadow Unreal Editor drive — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [x]`) syntax for tracking.

**Goal:** Victoria can screenshot, focus, click, type, and launch the Unreal Editor on the Shadow PC through a small agent she calls with `shadow_*` tools.

**Architecture:** `shadow-desk.exe` on `house-victoria:8091` captures the primary monitor and sends real foreground input only into `UnrealEditor.exe`. SoulCore on this PC calls it over Tailscale with a bearer token. Existing `desktop_*` tools stay on the Ubuntu guest.

**Tech Stack:** .NET 8, Win32 (`System.Windows.Forms` + `SendInput`), ASP.NET Core minimal host on Shadow, `ITool` + `HttpClient` in SoulCore.Inference.

## Global Constraints

- Agent listens on `http://0.0.0.0:8091`. `GET /health` is unauthenticated. Every `POST /v1/*` requires `Authorization: Bearer`.
- `SHADOW_DESK_TOKEN` shorter than 32 characters: the agent exits. Host token env is `SOULCORE_SHADOW_DESK_TOKEN`. No token in `appsettings.json`.
- Default project file `C:\Users\Shadow\housevictoria\MyProject.uproject`. Default editor `C:\Program Files\Epic Games\UE_5.8\Engine\Binaries\Win64\UnrealEditor.exe`.
- JPEG quality 70, long edge at most 1920. Pointer coordinates are image pixels. `screenX = round(x * screenWidth / width)`.
- Click, drag, scroll, type, and key refuse unless the foreground process is `UnrealEditor.exe`.
- `shadow_focus_window` and `shadow_open_editor` never target another process. `shadow_open_editor` takes no path.
- Every `shadow_*` tool requires `AllowComputerControl`. `shadow_screenshot` also requires `AllowDesktopCapture`.
- Exact refusals: `DesktopToolGate.ControlRequiresAuthorization`, `DesktopToolGate.CaptureDisabled`, `shadow desk token is not configured — set SOULCORE_SHADOW_DESK_TOKEN`, `shadow desk agent unavailable — start shadow-desk on the Shadow desktop`, `shadow desk agent rejected the token — check SOULCORE_SHADOW_DESK_TOKEN`.
- `desktop_*` and `ws://house-victoria:8888` stay unchanged.
- Timeouts: screenshot 30s, other calls 15s.

---

### Task 1: Pure coord map and editor-process gate

**Files:**
- Create: `SoulCore/SoulCore.Inference/Tools/Desktop/ShadowDeskCoordMap.cs`
- Create: `SoulCore/SoulCore.Inference/Tools/Desktop/UnrealEditorProcess.cs`
- Test: `SoulCore/SoulCore.Protocol.Tests/ShadowDeskTests.cs`

**Interfaces:**
- Produces: `ShadowDeskCoordMap.Fit(int screenWidth, int screenHeight) -> (int width, int height)`
- Produces: `ShadowDeskCoordMap.ToScreen(int x, int y, int imageWidth, int imageHeight, int screenWidth, int screenHeight) -> (int screenX, int screenY)`
- Produces: `ShadowDeskCoordMap.Inside(int x, int y, int imageWidth, int imageHeight) -> bool`
- Produces: `UnrealEditorProcess.IsEditor(string? processName) -> bool`
- Produces: `UnrealEditorProcess.WrongForeground(string? title, string? process) -> string`

- [x] Write tests: 3840×2160 fits to 1920×1080; image point (100,100) maps to screen (200,200); `UnrealEditor.exe` passes; `UnrealEditor-Cmd.exe`, `CrashReportClientEditor.exe`, and `chrome.exe` fail.
- [x] Implement the two types with no Win32 dependency so the agent can compile the same files.
- [x] Run `dotnet test SoulCore/SoulCore.Protocol.Tests/SoulCore.Protocol.Tests.csproj --filter ShadowDeskTests`

### Task 2: Host HTTP client and nine tools

**Files:**
- Create: `SoulCore/SoulCore.Config/ShadowDeskOptions.cs`
- Create: `SoulCore/SoulCore.Inference/Tools/Desktop/ShadowDeskMessages.cs`
- Create: `SoulCore/SoulCore.Inference/Tools/Desktop/IShadowDeskClient.cs`
- Create: `SoulCore/SoulCore.Inference/Tools/Desktop/ShadowDeskHttpClient.cs`
- Create: `SoulCore/SoulCore.Inference/Tools/Desktop/ShadowDeskTools.cs`
- Modify: `SoulCore/SoulCore.Host/Hosting/ServiceCollectionExtensions/ToolsServiceCollectionExtensions.cs`
- Modify: `SoulCore/SoulCore.Host/Program.cs`
- Modify: `SoulCore/SoulCore.Host/appsettings.json`
- Modify: `SoulCore/SoulCore.Host/appsettings.Example.json`
- Modify: `SoulCore/.env.example`
- Modify: `SoulCore/SoulCore.Config/SecretNames.cs`
- Test: `SoulCore/SoulCore.Protocol.Tests/ShadowDeskTests.cs`

**Interfaces:**
- Consumes: Task 1 types are not required on the host path (the agent maps pixels).
- Produces: `IShadowDeskClient` with `ScreenshotAsync`, `WindowsAsync`, `FocusAsync`, `OpenEditorAsync`, `ClickAsync`, `DragAsync`, `ScrollAsync`, `TypeAsync`, `KeyAsync`.
- Produces: tools `shadow_screenshot`, `shadow_list_windows`, `shadow_focus_window`, `shadow_open_editor`, `shadow_click`, `shadow_drag`, `shadow_scroll`, `shadow_type`, `shadow_key`.

- [x] Stub-handler tests: Bearer header, 401 sentence, transport sentence, click JSON keeps image pixels, screenshot bytes land on `IDesktopViewHub`, missing token does not call HTTP, `shadow_open_editor` body has no project path.
- [x] Tool tests: control gate closed refuses every shadow tool; capture gate closed refuses screenshot only.
- [x] Register `ShadowDesk:BaseUrl` default `http://house-victoria:8091` and read `SOULCORE_SHADOW_DESK_TOKEN` in `PostConfigure`.

### Task 3: Guidance

**Files:**
- Modify: `SoulCore/SoulCore.Inference/Tools/Desktop/ComputerUseGuidance.cs`
- Test: `SoulCore/SoulCore.Protocol.Tests/ShadowDeskTests.cs`

- [x] Append `[ShadowDesk]` from `AppendToPreamble` even when `[Computer]` is already present. A second append does not duplicate it.
- [x] Block tells her to use `shadow_*` for the editor, keep `desktop_*` on the guest, and report agent failures instead of claiming a click.

### Task 4: shadow-desk agent

**Files:**
- Create: `SoulCore/ShadowDesk/ShadowDesk.csproj`
- Create: `SoulCore/ShadowDesk/Program.cs`
- Create: `SoulCore/ShadowDesk/ShadowDeskWin32.cs`
- Create: `SoulCore/ShadowDesk/publish-shadow-desk.ps1`
- Modify: `SoulCore/SoulCore.sln`

- [x] Kestrel on `http://0.0.0.0:8091`. Exit when the token is missing or shorter than 32 characters. Print `http://house-victoria:8091` on startup.
- [x] Compile the Task 1 files into the agent. JPEG capture, window list, focus, launch, and `SendInput` live here.
- [x] `dotnet build` the agent and `dotnet test` the ShadowDesk filter.

### Task 5: Spec status

- [x] Mark `docs/superpowers/specs/2026-11-28-shadow-unreal-editor-drive-design.md` approved.
