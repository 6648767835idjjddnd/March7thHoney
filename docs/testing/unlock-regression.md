# Mission unlock regression

English | [简体中文](unlock-regression.zh-CN.md)

`scripts/UnlockRegression` is a resource-free regression for `FuncUnlockChecker`. It seeds synthetic unlock entries through the production `GameData` path and checks the observable result of the condition evaluation; no resource cache, network or client is used.

Run it from the repository root:

```sh
dotnet run --project scripts/UnlockRegression/UnlockRegression.csproj -c Release
```

Expect `Unlock regression checks: 3, failures: 0`. The suite is part of `scripts/verify-security.py`, so CI runs it with the other resource-free regressions.

## Covered behaviour

- Conditions with a server-side implementation still gate access.
- Conditions whose consumer tables are not loaded by the server remain permissive.
- Unhandled condition types remain permissive and are reported once in the log.

## Not covered

- Client-side evaluation of unlock conditions and UI gating.
- `GotoConfig`, `FuncEntrance` and event tables, which the server does not load.
- Real resources 4.7/4.8.
