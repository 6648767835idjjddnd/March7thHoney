# Mission predicate regression

English | [简体中文](predicate-regression.zh-CN.md)

`scripts/PredicateRegression` is a resource-free regression for mission predicate graph loading. It parses synthetic configuration objects through the production `PredicateConfigInfo.LoadFromJsonObject` path; no resource cache, network or client is used.

Run it from the repository root:

```sh
dotnet run --project scripts/PredicateRegression/PredicateRegression.csproj -c Release
```

Expect `Predicate regression checks: 6, failures: 0`. The suite is part of `scripts/verify-security.py`, so CI runs it with the other resource-free regressions.

## Covered behaviour

- `ByAnd` and `ByIsContainAdventureModifier` preserve the declared `Inverse` flag.
- `AdvByContainBehaviorFlag` continues to preserve it.
- An absent `Inverse` remains `false`.\n- `LevelTask.PredicateTaskList` honours `Inverse` when selecting between success and failed branches, matching `AbilityLevelTask`.

## Not covered

- Predicate evaluation against live player state.
- Fail-open policy for unknown predicate types.
- Client rendering of predicate branches.
