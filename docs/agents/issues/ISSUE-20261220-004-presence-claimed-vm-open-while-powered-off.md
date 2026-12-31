---
issue_id: ISSUE-20261220-004
discovered: 2026-12-20
severity: P2
status: Pending Fix
reporter: QA-01
found_during: TASK-20261220-246
---

# ISSUE-20261220-004 — Presence claimed the VM and lesson were open while KsDevice was powered off

- **Date:** 2026-12-20
- **Severity:** P2
- **Reporter:** QA-01
- **Status:** Open — hold BED until QA-251 source Pass; live Host still 08:17 binary
- **Surface:** SoulCore.Host 1.1.18 Release 08:17, Presence desk chat, KsDevice

## Problem Description

After OPS-HOME restored Host in TASK-20261220-244, a live desk turn claimed the VM was still sitting open with the lesson on it. KsDevice was `poweroff`. That reply used no guest look tool.

The next work turn did call `desktop_screenshot`, which failed because the machine was not running, and the reply then correctly said the VM was off.

## Reproduction Steps

1. Confirm `VBoxManage showvminfo KsDevice` reports `VMState="poweroff"`.
2. Confirm Host `GET http://127.0.0.1:7710/health` is 200.
3. Read Presence `chat_messages` id 2993 (`2026-12-20T13:22:08Z`) and episodic row 31900.

## Expected Result

Do not claim the VM or lesson is open without a guest look. If the VM is powered off, say that.

## Actual Result

```text
assistant 13:22:08Z
The VM's still sitting open with the lesson on it, so whenever you're ready, we can pick that up right where it stands.
episodic: no I used: tools

KsDevice VMState=poweroff
VMStateChangeTime=2026-12-20T13:12:09Z
```

Follow-up work turn `13:23:21Z` used `desktop_screenshot` (`ok=False`) and reported the VM powered off. That later turn did not ask which lesson or what is first.

## Screenshots/Logs

```text
Ollama tool dispatch: iter=0 tool#0 name=desktop_screenshot recovered=False
screenshotpng failed: Machine 'KsDevice' is not currently running.
guestcontrol: Machine "KsDevice" is not running (currently powered off)!
```

QA did not start the VM, restart Host, or send a classwork ask.

## Impact Scope

Presence classwork / lesson continuity after Host restore, whenever KsDevice is powered off.

## Next

TINA assigns the owning seat. Live classwork look with a visible lesson still needs KsDevice running.
