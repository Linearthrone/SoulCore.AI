---
type: config
id: PROP-NUMBERING
updated: 2026-12-27
owner: TINA / TT-01
next_prop_n: 23
next_task_id: 265
highest_prop_n: 22
highest_task_id: 264
---

# Ticket numbering registry (TINA + TT-01)

**This is the only numbering source.** TINA (PM-01) and TT-01 both read this file before minting an ID. Do not take next numbers from `unexecuted_proposals/README.md`, chat memory, or a stale docs-site copy.

Reconciled against disk on **2026-12-19**:

| Counter | Value | Meaning |
| --- | --- | --- |
| Next free PROP `N` | **23** | Use for the next new proposal / intake |
| Highest PROP `N` on disk | **22** | `PROP-22-*` |
| Next free TASK id | **265** | Use for the next non-PROP `TASK-{date}-{ID}` |
| Highest TASK id on disk | **264** | `TASK-20261227-264-…` |
| Active files in `docs/agents/tasks/` | **28** | Dec 27 screenshot chain TASK-256–264 archived after live QA-264 Pass |

## Shared read path (both seats)

Before assigning any PROP or TASK number, read **all** of:

1. `docs/agents/PROP_NUMBERING.md` (this file)
2. `docs/agents/tasks/`
3. `docs/agents/reports/`
4. `docs/archive/tasks/`
5. `docs/archive/reports/`
6. `docs/agents/unexecuted_proposals/` (proposal `prop_id` values)

Then apply:

```text
next_prop_n  = max(this file's next_prop_n,  1 + highest PROP-N found on disk)
next_task_id = max(this file's next_task_id, 1 + highest TASK id found on disk)
```

If disk is ahead of this file, **repair this file in the same turn** before minting.

After minting, update this file in the **same turn**: bump the counter, add/adjust the registry row, refresh open items if the active queue changed.

## Who may mint what

| ID | Who assigns | Who must not |
| --- | --- | --- |
| `PROP-N` / `PROP-N-subject` | **TT-01** on send-to-PM (TINA only if TT omitted it) | Execution seats |
| `PROP-N.M` splits | **TINA** | TT-01 (may only *suggest* splits) |
| `TASK-{date}-{ID}` | **TINA**, and only for work that did **not** come from a proposal | **TT-01 never allocates TASK ids** |

## Format

| Kind | Form | Example |
| --- | --- | --- |
| Proposal (from TT) | `PROP-{N}-{subject}` | `PROP-1-digits-sms-channel` |
| Split work item | `PROP-{N}.{M}` | `PROP-1.1`, `PROP-1.2` |
| Filename (proposal) | slug under `unexecuted_proposals/`; frontmatter **must** set `prop_id` | `victoria-digits-sms-channel.md` |
| Filename (split task) | `PROP-{N}.{M}-PM01-to-{ROLE}.md` | `PROP-1.1-PM01-to-OPS01.md` |
| Filename (TT intake) | `PROP-{N}-TT01-to-PM01.md` | `PROP-22-TT01-to-PM01.md` |
| Legacy chore | `TASK-{YYYYMMDD}-{ID}-PM01-to-{ROLE}.md` | `TASK-20261117-223-PM01-to-SLOP01.md` |

- `{N}` = monotonic integer. Never reuse a used `N`.
- `{M}` = split index starting at **1**. TINA may re-split / merge / reassign roles; keep the same `PROP-N` root.
- Optional `PROP-{N}.0` = TINA accept / routing note (not an execution seat).
- TASK `{ID}` is the integer in `next_task_id`. Date is the filing date. Never reuse a used TASK id.

## Rules

1. **TT never invents `TASK-###`.** New idea intakes use `PROP-N-subject`.
2. **TINA owns division of labor.** Suggested `PROP-N.M` from TT are hints.
3. Legacy `TASK-*` files remain valid. Do not reuse those integers.
4. Reports: `docs/agents/reports/PROP-{N}.{M}-{ROLE}-to-PM01.md` (TASK date filenames only for legacy).
5. Unblock evals of an **existing** `TASK-*` may still return `TASK-*-TT01-to-PM01.md`, but any **new** proposal spawned from that eval gets a fresh `PROP-N` from this registry.
6. One PROP table only. `unexecuted_proposals/README.md` is a folder index, not a counter.
7. Archive lag is not a new ID. Tickets left in `docs/agents/tasks/` after accept still occupy their existing IDs; they do not free the number.

## Known collisions (do not reuse)

| Claimed id | What happened | Canonical owner | Other file |
| --- | --- | --- | --- |
| **PROP-12** | Two subjects used `PROP-12` | `PROP-12-presence-resizable-shell` (intake + 12.1) | `docs/archive/reports/PROP-12-PM01-cua-playwright-decision.md` is a decision note, **not** a second PROP-12 |
| **PROP-14** | A draft reused `PROP-14` | `PROP-14-victoria-browser-live-cursor-pane` (intake + 14.1/14.2) | `docs/archive/proposals/presence-live-browser-observer.md` is an unnumbered draft / related note, **not** PROP-14 |

Do not allocate PROP-12 or PROP-14 again. Next new root is **23**.

## Registry (active)

`Pass` / `Shipped` = accepted. After the 2026-12-19 sweep, those tickets live under `docs/archive/tasks/`.

| prop_id | Subject | Status | Splits / notes |
| --- | --- | --- | --- |
| PROP-1-digits-sms-channel | Tablet SMS/MMS | Archived 2026-12-19 (stale queue) | 1.1–1.6 |
| PROP-2-ue-reliable-embodiment | UE Kayleigh 1P / Victoria walk / one eye | Archived 2026-12-19 (stale queue) | 2.1–2.4 |
| PROP-3-link-messenger-product | Link Messenger-class rewrite | Parked (`parked-pending-digits-pass`); no active ticket | — |
| PROP-4-presence-shell-honest-hud | Presence House drawer + installer | Archived 2026-12-19 (stale queue) | 4.1 FED · 4.2 OPS |
| PROP-5-host-sqlite-concurrency-ownership | Host SQLite concurrency + charter | Pass — tickets archived | 5.1–5.4 |
| PROP-6-desktop-drag-async-delay | Desktop drag async delay | Pass — tickets archived | 6.1 |
| PROP-7-hermes-dead-surface-cleanup | Hermes dead-surface cleanup | Pass — report-only | — |
| PROP-8-chat-orchestration-decomposition | Chat orchestration decomposition | Pass — report-only | — |
| PROP-9-host-di-composition-modules | Host DI composition modules | Pass — report-only | — |
| PROP-10-inference-clients-tools-split | Inference clients vs tools | Pass — report-only | — |
| PROP-11-memory-store-repository-split | Memory store repository split | Pass — report-only | — |
| PROP-12-presence-resizable-shell | Presence resize + adjustable panes | Archived 2026-12-19 (stale queue) | 12.1 |
| PROP-13-playwright-frame-not-leaked-text | Playwright open-and-frame | Archived 2026-12-19 (stale queue) | 13.1–13.3 BED |
| PROP-14-victoria-browser-live-cursor-pane | HWND embed + click cursor | Archived 2026-12-19 (stale queue) | 14.1–14.5 |
| PROP-15-persona-creation-platform | CreatorEdition persona platform | Archived 2026-12-19 (stale queue) | 15.0–15.6 suggested |
| PROP-16-presence-host-update-and-stack-restart | Presence+Host update / stack restart | Archived 2026-12-19 (stale queue) | 16.1 FED · 16.2 OPS |
| PROP-17-victoria-between-talks | Between-talks park / R&R / Presence shell | Archived 2026-12-19 (stale queue) | 17.1–17.6 |
| PROP-18-chronology-and-felt-persistence | Dated memory + felt persistence | Archived 2026-12-19 (stale queue) | 18.1–18.35 |
| PROP-19-her-screen-operator-clicks | Her screen operator clicks | Archived 2026-12-19 (stale queue) | 19.1–19.5 |
| PROP-20-victoria-mind-path | Mind path / journals / SMS tools | Tickets archived under `docs/archive/tasks/` | 20.1–20.44 |
| PROP-21-soniox-voice-call | Soniox STT/TTS + Call overlay | Archived 2026-12-19 (stale queue) | 21.1–21.5 |
| PROP-22-presence-glass-shell | Portrait glass Presence | Archived 2026-12-19 (stale queue) | 22.1–22.11 |

**Report-only splits (PROP-7…11).** No `PROP-7.1`…`PROP-11.1` ticket files exist. Each shipped off its proposal + intake and filed a Pass report. Do not file these as missing paperwork.

Next free `N`: **23**.  
Next free TASK id: **265**.

## Open items still represented in `docs/agents/tasks/`

- `TASK-20261220-228-PM01-to-FED01.md` — Presence slab clip (P1), FED complete.
- `TASK-20261220-229-PM01-to-QA01.md` — QA Pass.
- `TASK-20261220-230-PM01-to-SLOP01.md` — slop findings F1/F2.
- `TASK-20261220-231-PM01-to-FED01.md` — projector clamp cleanup, FED complete.
- `TASK-20261220-232-PM01-to-QA01.md` — QA Pass after TASK-231.
- `TASK-20261220-233-PM01-to-SLOP01.md` — slop audit of clamp cleanup.
- `TASK-20261220-234-PM01-to-BED01.md` — model-authored Presence proactive chat.
- `TASK-20261220-235-PM01-to-FED01.md` — bond light beside the V button.
- `TASK-20261220-236-PM01-to-BED01.md` — count each proactive reach once.
- `TASK-20261220-237-PM01-to-OPSHOME.md` — Host restarted on 1.1.18.
- `TASK-20261220-238-PM01-to-QA01.md` — QA Pass.
- `TASK-20261220-239-PM01-to-SLOP01.md` — slop audit of proactive chat + bond light.

On **2026-12-19** the stale active queue was archived: 113 task files and 190 report files moved to `docs/archive/tasks/` and `docs/archive/reports/`.

PROP-3 remains parked as a proposal only (`docs/archive/proposals/victoria-link-messenger-product.md`). It has no active ticket. On **2026-12-19**, leftover proposals and `assets/` were moved from `docs/agents/unexecuted_proposals/` to `docs/archive/proposals/`. The live folder keeps `victoria-mind-path.md` (PROP-20) and `README.md`.

## Archive lag

A Pass/Shipped PROP can still have files in `docs/agents/tasks/`. That does **not** mean the PROP number is free, and it does **not** change `next_prop_n`. Archive the ticket+report pair when closing the chain. After TASK-224/225/226/227 archive, `docs/agents/tasks/` and `docs/agents/reports/` are empty.
