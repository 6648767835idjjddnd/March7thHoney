# Story Line regression

English | [简体中文](story-line-regression.zh-CN.md)

`StoryLineLifecycleRegression` checks the server-side Story Line lifecycle: automatic entry and finish, saved-line reconciliation, explicit switches and reaccepts, transition persistence and re-evaluation on login. `TrialAvatarRegression` checks that the Story Line info response and notify share one trial-avatar list and that trial join/leave publishes the Story Line trial-avatar change notify. Run them after changing `StoryLineManager`, the mission-to-Story-Line hooks, the Story Line packets or the trial-avatar send sites in `LineupManager`.

Projects: [`scripts/StoryLineLifecycleRegression/`](../../scripts/StoryLineLifecycleRegression/) and [`scripts/TrialAvatarRegression/`](../../scripts/TrialAvatarRegression/)

## How to run

From the repository root:

```powershell
dotnet run --project scripts/StoryLineLifecycleRegression/StoryLineLifecycleRegression.csproj -c Release
dotnet run --project scripts/TrialAvatarRegression/TrialAvatarRegression.csproj -c Release
```

Expect `Story Line lifecycle checks: 78, failures: 0` and `Trial avatar regression checks: 26, failures: 0`. Both suites are part of `scripts/verify-security.py`, so CI runs them with the other resource-free regressions.

## Prerequisites

- Need no game resources: mission graphs, Story Line rows and trial-avatar rows are seeded directly into `GameData`.
- Use a temporary SQLite database and isolated configuration, and start no network service. `TrialAvatarRegression` captures outbound packets from an in-memory KCP transport.

## What it covers

- Automatic entry for `SubMissionTaken` and `FinishSubMission` conditions, deterministic selection by Story Line id, no re-entry of a line the player left, and no entry for an already-finished line.
- Completion through `EvaluateTransitions`, including the next eligible line in the same evaluation, nested mission completion, direct `FinishMainMission`, bounded re-entrant evaluation and `OnLogin` re-evaluation.
- Reconciliation of completed non-current records while unfinished records stay re-enterable; an active line with an unsatisfied end condition stays active on reaccept.
- Explicit switches with no saved record, an explicit same-id entrance, and the conservative rule that neither of them relocates the player.
- `DatabaseHelper.MarkDirty` on every Story Line state mutation, and record publication before the scene-placement await.
- The info response and notify use the same configured trial list, including on missing rows and empty lists; the change notify has the current opcode and only its declared proto fields; trial join/leave emits one notify each, with duplicates and `sendPacket: false` emitting none.

## Not covered

Client behaviour: consumption of `trial_avatar_id_list`, the visual effect of the change notify, scene transitions and animation all need a real client. The mapping of the obfuscated notify fields to added/removed/joined is inferred from the same tokens in the virtual-lineup notify; it is not confirmed by a capture of the Story Line notify itself.
