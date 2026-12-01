# 任务重接受回归测试

[English](reaccept-regression.md) | 简体中文

`scripts/ReacceptRegression` 是无需游戏资源的 `ReAcceptMainMission` 与 `DeleteSubMission`（`delSubMission` 完成动作）回归测试。它通过生产路径 `GameData` 注入合成任务，验证任务状态与进度；不使用资源缓存、网络或客户端。

在仓库根目录运行：

```sh
dotnet run --project scripts/ReacceptRegression/ReacceptRegression.csproj -c Release
```

预期输出为 `Reaccept regression checks: 7, failures: 0`。该测试已加入 `scripts/verify-security.py`，因此 CI 会与其他无需资源的回归测试一并执行。

## 覆盖范围

- 重接受将主任务和子任务恢复到 `Accept`。
- 重接受清除被重启子任务的进度计数。
- 不属于该任务的进度保持不变。
- 删除已完成的子任务时保持其完成状态，删除进行中的子任务时将其取消，删除从未接受的子任务时不做任何事。
- 完成条件列表中被取消的子任务不会阻止主任务完成。

## 未覆盖

- 客户端对任务重启的显示。
- 真实的 4.7/4.8 任务图谱。
- 同一账号两条连接并发重接受。
