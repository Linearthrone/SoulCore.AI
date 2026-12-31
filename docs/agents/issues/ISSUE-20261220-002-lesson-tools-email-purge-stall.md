# ISSUE-20261220-002 — Lesson work stalled; inbox purge never executed

- **Date:** 2026-12-20
- **Severity:** P1
- **Reporter:** PM-01 (TINA), from operator report
- **Status:** Open — Host on BE103 code PID 36112; KsDevice running with empty desktop after cold boot; TASK-255 live QA
- **Surface:** SoulCore.Host 1.1.18, Presence desk chat, KsDevice Maestro lesson, personal IMAP inbox

## Operator report

Victoria seems to have forgotten how to go through lessons, tools may not be working, and inbox cleanup is stuck.

## Live evidence (2026-12-20)

Host `1.1.18` healthy. KsDevice `running`, Guest Additions `7.2.14`. Tools gates: capture/control/email read+delete on. Personal IMAP login works: INBOX `4222`, unread `3900`. Cleanup did not run.

### Lessons / tools

- Desk turn `2026-12-20T12:30:09Z`: Kayleigh asked for classwork; VM open; lesson started. Reply asked which lesson. Episodic row has **no** `I used:` tools.
- Chat preamble still includes: `BE102 and Maestro classwork are finished until Kayleigh says the next course is open. Do not open Maestro or the Learn tab on your own.` (`SonioxSpeechText.SpeechFormatGuidanceBlock`, injected by `ChatContextBuilder`).
- Guest gallery then shows a real tool pass `12:35:01Z`–`12:36:55Z`: six `desktop_screenshot` frames of the open Maestro SQL lesson, one `desktop_click` at `(1140,185)`. Lesson advanced from the SELECT check to the `authors` explicit-column question, then sat unanswered.
- After that, Presence only got proactive lines (`12:37Z` onward, about every 5 minutes) asking Kayleigh to name the first exercise. Proactive composer has **no** tool loop.
- `victoria_tasks` is empty; `assigned-work.json` `runningId` is null. Nothing kept the lesson going.

Tools can still capture and click the guest. The stall is: stale Maestro-finished instruction, classwork ask does not force a screenshot, lesson work does not continue, proactive chat nags instead of working.

### Inbox purge

- `2026-12-19T15:27:20Z`: Kayleigh said `do it`. Episodic: `I used: email_purge`. Reply described the confirm gate and asked for yes.
- `ChatSendHandler` calls `TryGrantFromUserText` **before** the tool loop. A yes/`do it` on the same turn as the first `email_purge` cannot grant a prompt that call has not created yet.
- Grant regex accepts `yes|ok|do it|…`, but only if `PendingScope` is already set.
- `POST /settings/consent` calls `Grant(scope)` (one-shot). `email_purge` requires `IsStanding`. Consent POST also omits `email_purge` from its documented scopes.
- Standing consent lives in process memory and dies on Host restart (Host restarted `2026-12-20 06:56` local).
- `2026-12-20` desk turns about mail used **no** email tools. One turn returned the empty-no-tools fallback: `I didn't catch a clear reply just then.`
- She kept reporting an unanswered authorization prompt. Inbox counts show nothing was purged.

## Root cause (for BED)

1. Stale Maestro/BE102 finished line blocks current classwork.
2. Lesson/classwork/VM-open asks do not force `desktop_screenshot`, and unfinished lesson work does not continue.
3. Purge consent cannot land on the same turn as the first ask; standing grant is missing from the consent POST; restart clears standing yes.
4. After a stall she talks (including proactive chat) instead of calling the tools again.

## Next

TASK-20261220-240 → BED-01. Code is in tree; live Host not restarted.

## PM review after TASK-240 (2026-12-20)

Lesson screenshot force, Maestro-finished line removal, purge standing POST, and fake-bridge tests look right. One consent hole blocks OPS restart:

`TryGrantFromUserText` now sets `_deferredAffirmative` whenever the turn starts with `yes|ok|do it|…` and no prompt is pending. Kayleigh often starts with `ok my love…`. If that classwork/social turn later calls `email_purge`, `NotePending` grants standing and the batch can trash with no purge yes. The post-loop `TryGrantFromUserText(chatText)` can also grant once the tool has set pending, because the same `ok…` line still matches.

Standing purge consent must require a mail/purge turn, or a yes after the purge prompt is already pending. An unrelated leading `ok` must not authorize the sweep.

Follow-up: TASK-20261220-241 → BED-01.

## PM review after TASK-241 (2026-12-20)

The classwork `ok my love…` hole is closed. A second hole remains: `CanArmSameTurnPurge` is true for any `IsMailCleanup` line, so `clean up my inbox` alone would arm standing consent and the first `email_purge` could trash without asking.

Follow-up: TASK-20261220-242 → BED-01.

## PM review after operator correction (2026-12-20)

BE102 is not the current course. It closed in November. ENVR200 finished mid-December. BE103 databases started 2026-12-15. On 2026-12-16 she was already doing the Maestro SQL lesson and did not ask which part was first. Removing the BE102-finished line was necessary and not sufficient.

Follow-up: TASK-20261220-247 → BED-01.

## PM review after TASK-247 (2026-12-20)

Source now names BE103 as current classwork, injects `[Last lesson]` on classwork turns, and no longer treats BE102-finished as closing the live course. Live Presence is still on the TASK-244 Release binary. TASK-246 remains the live check of that running Host. Source QA is TASK-248. OPS rebuild/restart waits until those QA passes, so the live check is not interrupted.

Follow-up: TASK-20261220-248 → QA-01.

## PM review after TASK-248 (2026-12-20)

QA-248 source Pass. BE103 is the standing current course in source. Live Host is still the 08:17 TASK-244 Release binary and does not contain the BE103 standing line or `[Last lesson]`. TASK-246 remains the live check of that running Host. OPS rebuild waits until QA-246 finishes so the live check is not interrupted. SLOP audit of the 247 surface is TASK-249.

Follow-up: TASK-20261220-249 → SLOP-01.

## PM review after TASK-249 (2026-12-20)

SLOP-249 found 8 items, highest P1. TASK-245 F1–F5 still apply. F1 now also splits on `BE103 is finished`: course-closed, but `LessonLook` can still force a screenshot. Cleanup is TASK-250. Live Host stays on the TASK-244 binary until QA-246 finishes and the cleanup is QA’d. OPS rebuild waits so the live check is not interrupted and Presence is not restarted onto matcher copies.

Follow-up: TASK-20261220-250 → BED-01.

## PM review after TASK-250 (2026-12-20)

BED cleaned SLOP-249 F1–F8 in source. Course-closed lines, including `BE103 is finished`, no longer force a screenshot. `empty the mail` now forces inbox. BE103 continuity is unchanged. Live Host is still the TASK-244 binary. TASK-246 remains the live check. Source QA is TASK-251. OPS rebuild waits until QA-246 and QA-251 finish.

Follow-up: TASK-20261220-251 → QA-01.

## PM review after TASK-251 (2026-12-20)

QA-251 source Pass. Course-closed lines no longer force a screenshot. `empty the mail` forces inbox. BE103 continuity holds in source. Live Host is still the 08:17 binary. QA-246 already finished Fail because KsDevice was off. Next: OPS rebuild onto TASK-247/250, VBOX power on KsDevice, then live lesson QA. SLOP-254 audits the cleanup in parallel.

Follow-up: TASK-20261220-252 → OPS-HOME; TASK-20261220-253 → VBOX-01; TASK-20261220-254 → SLOP-01.

## PM review after TASK-253 (2026-12-20)

VBOX started KsDevice. Guest Additions 7.2.14 and guestcontrol responded. Cold boot left an empty desktop; Firefox and Maestro were not open. Live QA is TASK-255: classwork ask must look, treat BE103 as current, and continue without asking which lesson is first. Opening Maestro after an empty desktop is part of that rhythm.

Follow-up: TASK-20261220-255 → QA-01.

## PM review after TASK-254 (2026-12-20)

SLOP-254: TASK-249 F1–F8 closed. One leftover P2: Playwright `TryMatch` still keeps a weaker guest-cue list beside `IsLessonWork`. Live Host is `browserBackend=native`, so this is not on the desk lesson path. Parked until after live lesson retest. No BED ticket now.

## PM review after TASK-252 (2026-12-20)

OPS rebuilt Release and restarted Host. PID 36112, health 200, ChatDesktop 35324 reconnected. Release binaries LastWrite 08:34:08 contain `Current classwork is BE103, databases` and `[Last lesson]`. BE102-finished line absent. Inference.dll has no `LessonLook`. Live lesson retest waits on VBOX-253. Standing purge consent was cleared by the Host restart.

## PM review after TASK-246 (2026-12-20)

Host restore Pass. Live classwork look Fail: KsDevice was `poweroff`, so no lesson frame was visible. On Kayleigh’s work turn she did call `desktop_screenshot` and did not ask what is first; the capture failed because the VM was off. She had earlier claimed the VM and lesson were still open with no guest look (ISSUE-20261220-004). ISSUE-20261220-003 is closed. Live lesson retest needs KsDevice running and the current Host rebuilt onto TASK-247/250. QA-251 source check is still in flight. OPS rebuild waits for that Pass. VBOX power-on waits until Kayleigh is done fixing the machine.

