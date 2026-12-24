# OK-Manager fork

This repository is the active automation line for the `vb2250158/ok-manager` fork of
[`ok-oldking/ok-manager`](https://github.com/ok-oldking/ok-manager).

For game automation work, read `.codex/skills/ok-manager-automation/SKILL.md` first. It is the
canonical distilled replacement for the old YeYuGamer prompt.

When the user says `完成今天工作` or `完成今天任务` in this workspace, treat it as the standing workflow trigger.
Run the skill from the current state, in priority order, and report only verified outcomes, missing
evidence, risks, and recovery points. Do not ask the user to paste the long prompt again.

## Working rules

- Keep the fork on its existing `main` line and inspect `git status --short` before editing.
- Preserve unrelated user changes. Do not create a second worktree or a duplicate project record.
- Use the official game launcher for every game start and update. Never bypass account login.
- Treat each game and account as an independent run. A failure isolates that run and does not block
  the rest of the queue.
- Keep `runCount` separate from verified completion. A run may be retried unless the caller explicitly
  asks to skip a completed run.
- A daily completion is accepted only with program verification, a post-claim screenshot, and a
  replayable evidence artifact from the same attempt.
- Write conclusions, evidence paths, and recovery points. Do not append operation timelines or
 流水账.

## Validation

Build and test the changed project before claiming completion. When the required SDK is unavailable,
report that exact limitation and do not call a downgraded compatibility build a release validation.
For evidence changes, verify `report.html`, `replay.html`, `evidence.json`, and the referenced files.

The old YeYuGamer workspace is historical only. Its migration note is in
`docs/migration-from-yeyugamer.md`.
