# VM frozen or down: slow confirm, then stop

**Date:** 2026-12-29  
**Status:** Approved in conversation; awaiting spec review  
**Surface:** SoulCore.Host desk chat continuation and assigned work, KsDevice guest tools

## Goal

When KsDevice is frozen or down, Victoria reports it once, waits long enough for a restart, confirms quietly, then stops. Ordinary lesson retries stay fast, because a missed click, a loading page, or one failed `guest_shell` is often how the work actually finishes.

## Why this shape

Host currently treats a failed guest tool as more conversation. Chat continuation can fire another forced `desktop_screenshot` about every four seconds, up to 16 extra passes. On 2026-12-28 that produced sixteen identical “currently saved” screenshots after she had already said the VM was down. Assigned work then took a seventeenth look. A restart takes a couple of minutes, so five more “please start KsDevice” bubbles can land before the guest is back.

Assigned work already parks after three identical surface failures, but chat continuation does not use that counter. A stale framebuffer can also return `desktop_screenshot` success while the guest is saving, which currently looks like progress.

The stop signal is the tool / hypervisor result. Her prose is not the stop signal.

## Non-goals

- Auto-starting, restoring, or unpausing KsDevice
- Stopping continuation on the first guest-tool failure
- Using her chat wording (“I’m stopping”, “hand-off”) as the Host stop condition
- Changing ordinary lesson pace when the guest is live
- Playwright / Shadow / Unreal surfaces
- Raising or lowering `MaxExtraPasses` for healthy work

## Failure classes

Host classifies each guest work-tool result, plus KsDevice `VMState` when a guest look or input tool runs.

**Surface frozen or down** — retrying the lesson cannot finish until the machine is live again:

- `VMState` is `saved`, `saving`, `restoring`, `paused`, `poweroff`, `aborted`, `gurumeditation`, or otherwise not `running`
- Tool text says the machine is not currently running, currently saved, saving, paused, aborted, or powered off
- `VMState` is `running`, but the guest is not answering: `guestcontrol` session stalled or failed at the hypervisor/agent layer, or the screenshot is the same frame as the previous look and click / type / key do not change that frame
- `desktop_screenshot` returns a leftover picture while `VMState` is not `running`

**Retryable step failure** — the guest is still a live work surface:

- Missed click, type, or key on a changing, answering guest
- Page still loading
- One screenshot timeout while `VMState` is `running` and the guest still answers
- `guest_shell` command error inside a live guest, where guestcontrol itself answered
- `screenshotpng` fails and the guest fallback capture succeeds

A live success on a running, answering guest clears the frozen/down counter.

## Cadence

Healthy work keeps the current continuation pace.

After the first frozen/down result in a desk turn or assigned-work stretch:

1. **First detect.** She tells Kayleigh once that KsDevice is frozen, saved, or not running, and that it needs to be started. Host does not force another immediate screenshot.
2. **Wait 60 seconds.** No new chat bubble. Presence activity can say she is waiting on KsDevice.
3. **Second probe.** One quiet look / VM-state check. If the guest is live, resume normal work. If it is the same frozen/down result, stay quiet.
4. **Wait 90 seconds.**
5. **Third probe.** If the guest is live, resume. If it is the same frozen/down result, she sends one short “still waiting on KsDevice” and Host stops continuation.

That is three identical frozen/down confirms, spanning about two and a half minutes, with speech on the first and third only.

If Kayleigh sends a hands-off line during a wait (`stop`, `wait`, `pause`, `take a break`), the wait cancels immediately.

## Chat continuation

`ChatSendHandler` keeps `WorkContinuation.ShouldKeepGoing` for healthy work.

When the current pass classifies as frozen/down:

- Do not send a continuing bubble for a quiet probe
- Do not apply the “take the next concrete step” nudge until the wait finishes
- Do not keep `forceTool=desktop_screenshot` as a rapid retry; the confirm probe is Host-scheduled
- After the third identical frozen/down confirm, end the turn even if extra-pass budget remains
- Record tool `Success` on the pass trace so classification does not depend on reply prose

The durable transcript stores the spoken first report and, if needed, the final still-waiting line.

## Assigned work

`AssignedWorkRunner` uses the same classifier, waits, and three-confirm stop.

- Frozen/down confirms use the 60s / 90s waits, not the ordinary 4s assigned-work delay
- A stale successful screenshot while the VM is not running does not clear the identical-failure counter
- After the third identical frozen/down confirm, park with the existing VM-surface-down reason and cooldown
- Retryable step failures keep the current identical-failure and streak behavior

Chat and assigned work share one classifier so a desk turn cannot burn sixteen dead screenshots and then hand the same dead surface to the background loop.

## Components

| Unit | Purpose |
|---|---|
| Surface classifier | Map tool result + `VMState` to live, retryable failure, or frozen/down key (`vm:off` / `vm:frozen`) |
| Confirm cycle | Count identical frozen/down keys, schedule 60s then 90s waits, decide speak vs quiet |
| Chat continuation gate | Honor the confirm cycle before `ShouldKeepGoing` sends another pass |
| Assigned-work gate | Honor the same cycle before the next `RunOnePassAsync` |

The classifier does not read assistant prose. The confirm cycle does not start or restore the VM.

## Testing

- Live guest + missed click: continuation stays fast; no 60s wait
- `screenshotpng` fail + guest fallback success: not frozen/down
- First `currently saved` / not running: one spoken report, then 60s wait, no immediate second screenshot
- Second identical confirm: no chat bubble
- Third identical confirm: one still-waiting line, chat continuation ends, assigned work parks
- Stale screenshot success while `VMState=saved`: counts as frozen/down, does not clear the counter
- Guest returns to `running` and answers during a wait: next probe resumes lesson work
- User stop or “take a break” during a wait: wait cancels, no further probe
- Existing `WorkContinuation` handoff / course-closed / user-stop tests still pass

## Out of scope follow-ups

Restarting KsDevice remains an operator action. This change only stops the rapid retry-and-narrate loop while that restart is underway.
