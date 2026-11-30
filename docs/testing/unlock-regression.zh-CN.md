# 任务解锁回归测试

[English](unlock-regression.md) | 简体中文

`scripts/UnlockRegression` 是无需游戏资源的 `FuncUnlockChecker` 回归测试。它通过生产路径 `GameData` 注入合成解锁条目，验证条件求值的可观察结果；不使用资源缓存、网络或客户端。

在仓库根目录运行：

```sh
dotnet run --project scripts/UnlockRegression/UnlockRegression.csproj -c Release
```

预期输出为 `Unlock regression checks: 3, failures: 0`。该测试已加入 `scripts/verify-security.py`，因此 CI 会与其他无需资源的回归测试一并执行。

## 覆盖范围

- 有服务端实现的条件仍然会限制访问。
- 服务端不加载其消费表的条件保持宽松。
- 未处理的条件类型保持宽松，并在日志中报告一次。

## 未覆盖

- 客户端对解锁条件和 UI 门控的求值。
- 服务端不加载的 `GotoConfig`、`FuncEntrance` 和活动表。
- 真实的 4.7/4.8 资源。
