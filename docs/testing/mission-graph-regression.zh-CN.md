# 任务图谱回归测试

[English](mission-graph-regression.md) | 简体中文

`scripts/MissionGraphRegression` 是无需游戏资源的服务端关卡图谱任务回归测试。它直接构造合成的图谱对象、场景和机关，因此不需要 `Config/Resource.bin`、网络服务或客户端。

在仓库根目录运行：

```sh
dotnet run --project scripts/MissionGraphRegression/MissionGraphRegression.csproj -c Release
```

预期输出为 `Mission graph regression checks: 2, failures: 0`。该测试已加入 `scripts/verify-security.py`，因此 CI 会与其他无需资源的回归测试一并执行。

## 覆盖范围

- `PropStateExecute` 会等待目标求值器，并把指定状态应用到解析出的机关上。
- 目标求值器未解析到机关时，状态保持不变。

## 未覆盖

- 客户端对机关状态变化的显示。
- 其余关卡图谱任务与目标求值器。
- 真实任务图谱；这些需要资源缓存，不在本无资源测试范围内。
