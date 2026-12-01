# 剧情线回归

[English](story-line-regression.md) | 简体中文

`StoryLineLifecycleRegression` 检查服务器侧剧情线生命周期：自动进入与结束、已保存剧情线的清理、显式切换与重新接取、状态持久化以及登录时的重新判定。`TrialAvatarRegression` 检查剧情线信息响应与通知是否共用同一试玩角色列表，以及试玩角色加入/离开时是否发布剧情线试玩角色变更通知。修改 `StoryLineManager`、任务到剧情线的钩子、剧情线封包或 `LineupManager` 中的试玩角色发送点时运行。

项目：[`scripts/StoryLineLifecycleRegression/`](../../scripts/StoryLineLifecycleRegression/) 与 [`scripts/TrialAvatarRegression/`](../../scripts/TrialAvatarRegression/)

## 运行方式

在仓库根目录执行：

```powershell
dotnet run --project scripts/StoryLineLifecycleRegression/StoryLineLifecycleRegression.csproj -c Release
dotnet run --project scripts/TrialAvatarRegression/TrialAvatarRegression.csproj -c Release
```

预期输出分别为 `Story Line lifecycle checks: 78, failures: 0` 与 `Trial avatar regression checks: 26, failures: 0`。两组测试均已加入 `scripts/verify-security.py`，因此 CI 会与其他无需资源的回归测试一并执行。

## 前置条件

- 不需要游戏资源：任务图、剧情线配置和试玩角色配置直接写入 `GameData`。
- 使用临时 SQLite 数据库与隔离配置，不启动网络服务。`TrialAvatarRegression` 通过内存中的 KCP 传输捕获出站封包。

## 覆盖范围

- `SubMissionTaken` 与 `FinishSubMission` 条件的自动进入、按剧情线 ID 的确定性选择、玩家已离开的剧情线不会自动重进、已结束的剧情线不会复活。
- 通过 `EvaluateTransitions` 结束，包含同一次判定中进入下一条符合条件的剧情线、嵌套任务完成、直接调用 `FinishMainMission`、有界重入判定以及 `OnLogin` 重新判定。
- 清理已完成但非当前的记录，同时保留未完成记录以便重新进入；重新接取时结束条件未满足的当前剧情线保持激活。
- 无存档记录时的显式切换、同 ID 显式指定入口，以及两者都不搬动玩家位置的保守规则。
- 每次剧情线状态变更都会调用 `DatabaseHelper.MarkDirty`，并在场景放置的 await 之前发布记录。
- 信息响应与通知使用同一份配置的试玩角色列表，包括缺行与空列表的情况；变更通知使用当前操作码且只包含已声明的协议字段；试玩角色加入/离开各发送一次通知，重复操作与 `sendPacket: false` 不发送。

## 未覆盖

客户端行为：`trial_avatar_id_list` 的消费、变更通知的视觉效果、场景切换与动画都需要真实客户端验证。通知中混淆字段到已加入/已移除/已加入标志的映射，是依据虚拟队伍通知中的相同字段推断的，并未通过剧情线通知本身的抓包确认。
