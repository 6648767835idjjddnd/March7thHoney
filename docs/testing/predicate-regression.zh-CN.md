# 任务谓词回归测试

[English](predicate-regression.md) | 简体中文

`scripts/PredicateRegression` 是无需游戏资源的任务谓词图谱加载回归测试。它通过生产路径 `PredicateConfigInfo.LoadFromJsonObject` 解析合成配置对象，不使用资源缓存、网络或客户端。

在仓库根目录运行：

```sh
dotnet run --project scripts/PredicateRegression/PredicateRegression.csproj -c Release
```

预期输出为 `Predicate regression checks: 6, failures: 0`。该测试已加入 `scripts/verify-security.py`，因此 CI 会与其他无需资源的回归测试一并执行。

## 覆盖范围

- `ByAnd` 与 `ByIsContainAdventureModifier` 保留声明的 `Inverse` 标志。
- `AdvByContainBehaviorFlag` 继续保留该标志。
- 缺少 `Inverse` 时保持为 `false`。\n- `LevelTask.PredicateTaskList` 在选择成功/失败分支时遵循 `Inverse`，与 `AbilityLevelTask` 一致。

## 未覆盖

- 针对真实玩家状态的谓词求值。
- 未知谓词类型的 fail-open 策略。
- 客户端对谓词分支的显示。
