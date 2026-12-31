# ISSUE-20261220-001 — Presence slab paints only the top; composer and bottom chrome missing

- **Date:** 2026-12-20
- **Severity:** P1
- **Reporter:** PM-01 (TINA), from operator report
- **Status:** Verified (QA-01 TASK-20261220-229, 2026-12-20; reconfirmed TASK-20261220-232)
- **Surface:** House.ChatDesktop Presence 1.1.18 (ALLSTART Release)

## QA-01 retest (TASK-20261220-229)

The clip was **not** reproduced on the live ChatDesktop Release window.

- Presence HWND `575×1246 @ (4358,11)`, DPI 120 (`460×996.8` DIP), not `407×882`
- PrintWindow of that HWND shows composer `Message Victoria…` and V / Call / Settings, with rounded bottom corners
- Journal projector `1475×975` (`1180×780` DIP), not `3840` wide
- `%LocalAppData%\HouseVictoria\ui-settings.json`: `layoutVersion 3`, `windowWidth 460`, `windowHeight 996.8`
- Layout tests: Passed 17 / 17

Report: `docs/agents/reports/TASK-20261220-229-QA01-to-PM01.md`

A fullscreen app covered the desktop during the later part of the run. CopyFromScreen of the Presence rect then captured the covering app. QA Pass pixels are PrintWindow of the Presence HWND.

## QA-01 retest (TASK-20261220-232)

After the FED projector-clamp cleanup, the clip was **not** reproduced.

- Presence HWND `575×1246 @ (4358,11)`, DPI 120 (`460×996.8` DIP), not `407×882`
- PrintWindow of that HWND shows composer `Message Victoria…` and V / Call / Settings
- Journal projector `1475×975` (`1180×780` DIP) after an independent close/reopen, not `3840` wide
- `PresenceSlabFitTests`: Passed 10 / 10
- One ChatDesktop process left running against `:7710`

Report: `docs/agents/reports/TASK-20261220-232-QA01-to-PM01.md`

## Symptom

Operator: UI is messed up, showing the top-left portion and the rest cut off.

Live window `House Victoria — Presence 1.1.18` (PID 9944):

- Title bar, While-you-were-gone strip, and transcript are visible.
- Window ends in a hard horizontal cut through a chat bubble.
- Composer (`Message Victoria…`, attach, PTT, send) is not painted.
- Bottom chrome (V / Call / Settings) is not painted.
- Bottom rounded glass corners are missing.

## Evidence

Primary display: 5120×1440 physical, DPI 120 (125%), work area 5120×1380.

Per-monitor-V2 window rect:

- Visible Presence: `407×882 @ (4477,93)`, client `407×882`
- Hidden projector `House Victoria`: `3840×1010 @ (64,64)`
- Hidden `Victoria — Her screen`: `3840×1010 @ (320,320)`

Startup log:

- 2026-12-19: opened `422.4×915.2`
- 2026-12-20 04:30: opened `407×882` at `3332,0`
- Design size is `460×996`. Saved `%LocalAppData%\HouseVictoria\ui-settings.json` now has `windowWidth: 407`, `windowHeight: 882`.

UI Automation on the same HWND (same coordinate space as the window rect):

- Composer Edit at `y=818` (`4584,818,229×38`)
- Attach / PTT / Send at `y=818–822`
- Voice health at `y=863`
- V / Call / Settings at `y=891–917`
- Window bottom is `93+882=975`, so those controls are inside the HWND

Pixel capture of that exact `407×882` rect (`CopyFromScreen`) shows transcript text through the bottom edge. Composer and bottom chrome are absent from the painted pixels.

## Likely cause (for FED to confirm)

Two coupled Presence layout faults:

1. `FitToWorkingArea()` shrinks the slab with `area.Height / DesktopScaling - 16`. On this 125% ultrawide, 996 should fit in the 1380 px work area, but the live size is 882. Saved geometry then keeps the shrunk size. `407/460` and `882/996` are both ~0.885.
2. Layout/UIA places composer and bottom chrome inside the 882-tall HWND, but the painted frame clips through the transcript and never shows those controls. Paint and layout do not match.

Related risk: hidden projector HWND is `3840×1010`, far from the 1180×780 design size. `ContentProjectorWindow.axaml` `Host` is a 1-row grid while projected screens still set `Grid.RowSpan="3"`.

## Repro

1. Start the stack with `ALLSTART.ps1` on the home ultrawide at 125% DPI.
2. Look at Presence on the right of the primary display.
3. Observe title + transcript only; composer and V/Call/Settings are cut off.

## Next

FED fix landed in TASK-20261220-228. QA-01 verified the live window in TASK-20261220-229. Ready for PM-01 close / SLOP-01.
