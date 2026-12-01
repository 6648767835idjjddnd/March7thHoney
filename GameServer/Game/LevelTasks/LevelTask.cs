using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using March7thHoney.Data.Config;
using March7thHoney.Data.Config.Scene;
using March7thHoney.Data.Config.Task;
using March7thHoney.Data.Excel;
using March7thHoney.Enums.Avatar;
using March7thHoney.Enums.Mission;
using March7thHoney.Enums.Scene;
using March7thHoney.Enums.Task;
using March7thHoney.GameServer.Game.Avatar;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Game.Player.Components;
using March7thHoney.GameServer.Game.Scene;
using March7thHoney.GameServer.Game.Scene.Entity;
using March7thHoney.Proto;

namespace March7thHoney.GameServer.Game.LevelTasks;

[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)]
public class LevelTask(PlayerInstance player)
{
    public PlayerInstance Player { get; } = player;

    #region Prop Target

    public async ValueTask<object?> TargetFetchAdvPropEx(TargetEvaluator act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        await ValueTask.CompletedTask;

        if (act is TargetFetchAdvPropEx fetch)
        {
            if (fetch.FetchType != TargetFetchAdvPropFetchTypeEnum.SinglePropByPropID) return null;
            foreach (var entity in Player.SceneInstance?.Entities.Values.ToList() ?? [])
                if (entity is EntityProp prop && prop.GroupId == fetch.SinglePropID.GroupID.GetValue() &&
                    prop.InstId == fetch.SinglePropID.ID.GetValue())
                    return prop;
        }

        return null;
    }

    #endregion

    #region Manage

    public void TriggerInitAct(LevelInitSequeceConfigInfo act, SubMissionData subMission, GroupInfo? group = null)
    {
        foreach (var task in act.TaskList) TriggerTask(task, subMission, group);
    }

    public void TriggerStartAct(LevelStartSequeceConfigInfo act, SubMissionData subMission, GroupInfo? group = null)
    {
        foreach (var task in act.TaskList) TriggerTask(task, subMission, group);
    }

    private void TriggerTask(TaskConfigInfo act, SubMissionData subMission, GroupInfo? group = null)
    {
        try
        {
            var methodName = act.Type.Replace("RPG.GameCore.", "");

            var method = GetOrCreateExecuteTask(methodName);
            if (method != null) _ = method(act, subMission, group);
        }
        catch
        {
        }
    }

    private ExecuteTask? GetOrCreateExecuteTask(string methodName)
    {
        // try to get from cache
        if (_cachedTasks.TryGetValue(methodName, out var method)) return method;
        var methodProp = GetType().GetMethod(methodName);
        if (methodProp == null) return null;

        method = (ExecuteTask)Delegate.CreateDelegate(typeof(ExecuteTask), this, methodProp);
        _cachedTasks[methodName] = method; // cached

        return method;
    }

    private delegate ValueTask<object?> ExecuteTask(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null);

    private readonly ConcurrentDictionary<string, ExecuteTask> _cachedTasks = [];

    // Set while tasks the client fires itself are dispatched: PropSetupUITrigger button callbacks (a real
    // press) and performance acts (the client plays them and only then fires their strings). The server runs
    // them early, at accept, so a custom string reached through them must not complete other subs. An
    // AsyncLocal, because TriggerTask does not await the tasks it starts.
    private static readonly AsyncLocal<bool> ClientArmedDispatch = new();

    private static void RunClientArmed(Action dispatch) => RunDispatch(dispatch, true);

    /// <summary>
    ///     Runs an accepted sub's own graph as a mission graph, also when the accept happened inside a
    ///     client-armed dispatch (a prop closed by an act string finishing a PropState sub).
    /// </summary>
    public static void RunMissionGraph(Action dispatch) => RunDispatch(dispatch, false);

    private static void RunDispatch(Action dispatch, bool clientArmed)
    {
        var outer = ClientArmedDispatch.Value;
        ClientArmedDispatch.Value = clientArmed;
        try
        {
            dispatch();
        }
        finally
        {
            ClientArmedDispatch.Value = outer;
        }
    }

    #endregion

    #region Task

    public async ValueTask<object?> PlayMessage(TaskConfigInfo act, SubMissionData subMission, GroupInfo? group = null)
    {
        if (act is PlayMessage message) await Player.MessageManager!.AddMessageSection(message.MessageSectionID);

        return null;
    }

    /// <summary>
    ///     Arms a story raid (RaidID, IsSkipUI). The client enters the raid itself later, with StartRaidCsReq at the
    ///     act's screen transfer, so nothing is entered here: entering now would move the player off the floor before
    ///     the dialogue. What the server owes at this point is the message section the sub's act opens - the chat the
    ///     client shows before the transfer (sub 102030121: Dan Heng, section 1200000).
    /// </summary>
    public async ValueTask<object?> OpenRaid(TaskConfigInfo act, SubMissionData subMission, GroupInfo? group = null)
    {
        await Player.MissionManager!.StartActMessageSections(subMission.MissionId, true);

        return null;
    }

    public async ValueTask<object?> DestroyProp(TaskConfigInfo act, SubMissionData subMission, GroupInfo? group = null)
    {
        if (act is DestroyProp destroyProp)
            foreach (var entity in Player.SceneInstance!.Entities.Values)
                if (entity is EntityProp prop && prop.GroupId == destroyProp.GroupID.GetValue() &&
                    prop.InstId == destroyProp.ID.GetValue())
                    await Player.SceneInstance.RemoveEntity(entity);

        return null;
    }

    public async ValueTask<object?> TriggerCustomString(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        if (act is TriggerCustomString triggerCustomString)
        {
            // Only a mission graph's own strings complete waiting subs; group graphs pass a group and a sub
            // without SubMissionInfo. This runs first so a finished ladder step accepts its successor before
            // the first packet send can yield, ahead of the next string in the same task list.
            if (group == null && subMission.SubMissionInfo is { } firing && !ClientArmedDispatch.Value)
                await Player.MissionManager!.FinishCustomStringWaiters(triggerCustomString.CustomString.Value,
                    firing.ID);

            foreach (var groupInfo in Player.SceneInstance?.FloorInfo?.Groups ?? [])
                if (groupInfo.Value.PropTriggerCustomString.TryGetValue(triggerCustomString.CustomString.Value,
                        out var list))
                    foreach (var id in list)
                    foreach (var entity in Player.SceneInstance?.Entities.Values.ToList() ?? [])
                        if (entity is EntityProp prop && prop.GroupId == groupInfo.Key && prop.InstId == id)
                            await prop.SetState(PropStateEnum.Closed);

            await Player.MissionManager!.HandleFinishType(MissionFinishTypeEnum.PropState);
        }

        return null;
    }

    public async ValueTask<object?> EnterMap(TaskConfigInfo act, SubMissionData subMission, GroupInfo? group = null)
    {
        if (act is EnterMap enterMap)
            await Player.EnterSceneByEntranceId(enterMap.EntranceID, enterMap.GroupID, enterMap.AnchorID, true);

        return null;
    }

    public async ValueTask<object?> EnterMapByCondition(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        if (act is EnterMapByCondition enterMapByCondition)
            await Player.EnterSceneByEntranceId(enterMapByCondition.EntranceID.GetValue(), 0, 0, true);

        return null;
    }

    public async ValueTask<object?> RaidSceneTransfer(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        var info = subMission.SubMissionInfo;
        if (info is not { FinishType: MissionFinishTypeEnum.EnterFloor, ParamInt2: > 0 }) return null;
        // The transfer moves between floors of the raid the player is in. Outside a raid the sub-mission can
        // still be running (a saved leave keeps it), and loading a raid floor then falls back to the default spawn.
        if (Player.RaidManager is not { Data.CurRaidId: not 0 }) return null;

        var entrance = Mission.MissionManager.FindEntranceForFloor(info.ParamInt2);
        if (entrance == null || Player.Data.FloorId == entrance.FloorID) return null;

        await Player.EnterSceneByEntranceId(entrance.ID, 0, 0, true);
        return null;
    }

    public async ValueTask<object?> TriggerPerformance(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        // An act ends with the client's own strings ("404021501_Finish" after a choice talk); resolving them here
        // finished the running choice talk at accept, before the player made the choice.
        if (act is TriggerPerformance triggerPerformance)
            RunClientArmed(() =>
            {
                if (triggerPerformance.PerformanceType == ELevelPerformanceTypeEnum.E)
                    Player.TaskManager?.PerformanceTrigger.TriggerPerformanceE(triggerPerformance.PerformanceID,
                        subMission);
                else if (triggerPerformance.PerformanceType == ELevelPerformanceTypeEnum.D)
                    Player.TaskManager?.PerformanceTrigger.TriggerPerformanceD(triggerPerformance.PerformanceID,
                        subMission);
            });

        await ValueTask.CompletedTask;

        return null;
    }

    /// <summary>
    ///     Records the authoritative session state for a FakePlayer control handover. The visual handover and the
    ///     client-side position/movement hints stay with the client's own level graph: this server has neither a
    ///     FakePlayer entity nor a remote-control packet, so no state is created or sent beyond the component.
    /// </summary>
    public async ValueTask<object?> PlayerRemoteControlOtherEntity(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        await ValueTask.CompletedTask;

        if (act is not PlayerRemoteControlOtherEntity remote || remote.SpecialNPCID <= 0) return null;
        var state = Player.GetComponentOrDefault<RemoteControlComponent>();
        if (state == null) return null; // level tasks cannot run before the player's components are wired

        state.RemoteControlledNpcId = remote.SpecialNPCID;
        state.RemoteControlSubMissionId = subMission?.SubMissionInfo?.ID ?? 0;
        // Scene/group graphs pass a zero sub-mission; their main id is also zero and they are released by
        // scene teardown rather than by mission completion.
        state.RemoteControlMainMissionId = subMission?.MainMissionId ?? 0;
        return null;
    }

    public async ValueTask<object?> PredicateTaskList(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        if (act is PredicateTaskList predicateTaskList)
        {
            // handle predicateCondition
            var methodName = predicateTaskList.Predicate.Type.Replace("RPG.GameCore.", "");

            var method = GetOrCreateExecuteTask(methodName);
            if (method == null) return null;

            // A cache written before a predicate got its typed model keeps the entry as the unknown
            // fallback with the original Type string. Its handler cannot read the fields it needs, so the
            // entry is treated like a predicate without a handler: neither branch runs.
            if (predicateTaskList.Predicate is UnknownPredicateConfigInfo) return null;

            var resp = await method(predicateTaskList.Predicate, subMission, group);
            // AbilityLevelTask applies Inverse at the same dispatch point. Mission graphs that declare it
            // (10 handled predicates in the 4.7 resource dump) must select the same branch as ability graphs.
            var matches = resp is true && !predicateTaskList.Predicate.Inverse ||
                          resp is false && predicateTaskList.Predicate.Inverse;
            if (matches)
                foreach (var task in predicateTaskList.SuccessTaskList)
                    TriggerTask(task, subMission, group);
            else
                foreach (var task in predicateTaskList.FailedTaskList)
                    TriggerTask(task, subMission, group);
        }

        return null;
    }

    public async ValueTask<object?> ChangePropState(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        await ApplyMissionPropState(subMission);
        return null;
    }

    /// <summary>
    ///     The body of the ChangePropState level task, callable without a TaskConfigInfo so the scene
    ///     reconcile pass (MissionManager.ApplyRunningMissionPropStates) can re-run it on a scene build.
    /// </summary>
    public async ValueTask ApplyMissionPropState(SubMissionData subMission)
    {
        if (Player.SceneInstance == null) return;
        if (subMission.SubMissionInfo?.ID == SceneCompatRules.RogueGalleryUnlockSubMission)
        {
            await Player.MissionManager!.RefreshRogueGalleryProps();
            return;
        }

        var (groupId, instId) = ResolveMissionPropTarget(subMission);
        if (groupId == 0 || instId == 0) return;

        var info = subMission.SubMissionInfo;
        PropStateEnum? awaited = info is { FinishType: MissionFinishTypeEnum.PropState, ParamInt3: not 0 }
            ? (PropStateEnum)info.ParamInt3
            : null;

        var serverOnlyTarget = false;
        foreach (var entity in Player.SceneInstance.Entities.Values)
            if (entity is EntityProp prop && prop.GroupId == groupId && prop.InstId == instId)
                try
                {
                    // Placed directly and never stepped: once the prop sits on the sub's state, the heuristic
                    // below would answer Closed again and every scene rebuild would undo the sub's own target.
                    if (ServerOnlyPropTarget(subMission.SubMissionInfo, prop, Player.SceneInstance.FloorId) is
                        { } placed)
                    {
                        serverOnlyTarget = true;
                        await prop.SetState(placed);
                        continue;
                    }

                    var (target, viaClosed) = StepToClosedOrNext(prop.Excel.PropStateList, prop.State);
                    if (!viaClosed &&
                        OneShotAdvanceTarget(prop.Excel.PropStateList, prop.PropInfo.State, prop.State, awaited) is
                            { } guarded)
                        target = guarded;
                    if (target == prop.State) continue; // nothing left to advance - keep it idempotent

                    await prop.SetState(target);

                    // Elevator: only the advance-to-next branch unlocks the linked controllers.
                    if (viaClosed) continue;

                    foreach (var id in prop.PropInfo.UnlockControllerID)
                    foreach (var entity2 in Player.SceneInstance!.Entities.Values)
                        if (entity2 is EntityProp prop2 && prop2.GroupId == id.Key &&
                            id.Value.Contains(prop2.InstId))
                            await prop2.SetState(PropStateEnum.Closed);
                }
                catch
                {
                    // ignored
                }

        // Nothing but this placement can satisfy the sub, so its gate runs now (also when a save already holds the
        // state): official 4.5 places the entrance and finishes sub 403000395 in the same burst.
        if (serverOnlyTarget) await Player.MissionManager!.HandleFinishType(MissionFinishTypeEnum.PropState);
    }

    /// <summary>
    ///     The state a PropState sub's target must be placed on by the server because nothing else can move it, or
    ///     null when the ordinary step applies. The shape: the sub expects a state the prop declares, the prop's own
    ///     graph has no PropStateExecute branch (the client has no mover), and <see cref="StepToClosedOrNext" /> is a
    ///     no-op on the prop's authored state, so the ChangePropState task can never reach the expectation.
    /// </summary>
    /// <remarks>
    ///     Measured over the cached 4.8 missions: of the 82 PropState subs that run a ChangePropState task, only
    ///     403000395 ("Simulated Universe (I)") has this shape. Its target is the Simulated Universe entrance in
    ///     Herta's Office (floor 80112001 group 15 inst 300002, MazeProp 1003, authored Closed, expected Open); its
    ///     graph only toasts "complete Long Wait for the Blade's Edge first", so the main mission never advanced.
    ///     The authored state is the key, never the live one: a prop authored Locked does move (Locked to Closed)
    ///     and keeps the step, and the live state is already the expectation after the placement. CheckPoint
    ///     expectations are finished by the PropState handler without a placement.
    /// </remarks>
    private static PropStateEnum? ServerOnlyPropTarget(SubMissionInfo? info, EntityProp prop, int floorId)
    {
        if (info is not { FinishType: MissionFinishTypeEnum.PropState, ParamInt3: > 0 } ||
            prop.GroupId != info.ParamInt1 || prop.InstId != info.ParamInt2 ||
            info.LevelFloorID != 0 && info.LevelFloorID != floorId) return null;

        var want = (PropStateEnum)info.ParamInt3;
        if (want is PropStateEnum.CheckPointDisable or PropStateEnum.CheckPointEnable ||
            !prop.Excel.PropStateList.Contains(want)) return null;

        var graph = prop.PropInfo;
        if (string.IsNullOrEmpty(graph.InitLevelGraph) || graph.GraphHasOpenBranch || graph.GraphHasLockedBranch ||
            graph.GraphHasRealClosedBranch) return null;

        return StepToClosedOrNext(prop.Excel.PropStateList, graph.State).State == graph.State ? want : null;
    }

    /// <summary>
    ///     The prop a sub-mission's ChangePropState task targets. PropState subs carry it in
    ///     ParamInt1 (group) / ParamInt2 (inst); story Talk subs whose graph's ChangePropState unlocks an
    ///     interactive controller leave those empty (the CablePuzzle controller sub 101030104 unlocks 21/300007
    ///     so the player can press it), so the target falls back to the one the graph itself names.
    /// </summary>
    public static (int GroupId, int InstId) ResolveMissionPropTarget(SubMissionData subMission)
    {
        var info = subMission.SubMissionInfo;
        if (info is { FinishType: MissionFinishTypeEnum.PropState, ParamInt1: not 0, ParamInt2: not 0 })
            return (info.ParamInt1, info.ParamInt2);

        return ResolveGraphPropTarget(subMission.SubMissionTaskInfo);
    }

    /// <summary>
    ///     The first SinglePropByPropID target named by a graph's own prop tasks (PropSetupUITrigger /
    ///     PropSetupTrigger / PropStateExecute). The tasks operating on one interactive prop share its
    ///     SinglePropID, so no task-type preference is applied. (0, 0) when the graph names none.
    /// </summary>
    public static (int GroupId, int InstId) ResolveGraphPropTarget(LevelGraphConfigInfo? graph)
    {
        if (graph == null) return (0, 0);

        foreach (var task in graph.OnInitSequece.SelectMany(x => x.TaskList)
                     .Concat(graph.OnStartSequece.SelectMany(x => x.TaskList)))
        {
            var target = task switch
            {
                PropSetupUITrigger t => t.TargetType,
                PropSetupTrigger t => t.TargetType,
                PropStateExecute t => t.TargetType,
                _ => null
            };
            if (target is not TargetFetchAdvPropEx { FetchType: TargetFetchAdvPropFetchTypeEnum.SinglePropByPropID }
                fetch) continue;

            var groupId = fetch.SinglePropID.GroupID.GetValue();
            var instId = fetch.SinglePropID.ID.GetValue();
            if (groupId != 0 && instId != 0) return (groupId, instId);
        }

        return (0, 0);
    }

    /// <summary>
    ///     Where a mission's ChangePropState task should move a prop: straight to Closed when the prop
    ///     declares that state (a console going from Locked to interactable), otherwise one step forward
    ///     along its declared state list.
    /// </summary>
    /// <remarks>
    ///     Returns <paramref name="current" /> unchanged when there is nothing to do - the prop is already
    ///     at the end of its list, or its current state is not in the list at all because something opened
    ///     it ahead of the mission. The old code indexed <c>PropStateList[IndexOf(state) + 1]</c>, which
    ///     threw on the last entry and was swallowed, so a prop that had already been advanced silently
    ///     stopped responding to its mission. Being a no-op instead also makes the task safe to re-run,
    ///     which is what lets the scene reconcile itself on every (re)build.
    /// </remarks>
    public static (PropStateEnum State, bool ViaClosed) StepToClosedOrNext(List<PropStateEnum> stateList,
        PropStateEnum current)
    {
        if (stateList.Contains(PropStateEnum.Closed)) return (PropStateEnum.Closed, true);

        var index = stateList.IndexOf(current);
        if (index >= 0 && index + 1 < stateList.Count) return (stateList[index + 1], false);

        return (current, false);
    }

    /// <summary>
    ///     One-shot guard for the advance-to-next branch, which the scene-build reconcile re-runs on every build.
    ///     The step belongs to the prop's authored state only: stepping a saved state walked a lift
    ///     [Locked, Elevator1, Elevator2, Elevator3] one position further per rebuild until Elevator3, a state the
    ///     lift graph has no branch for, so every press was swallowed without a packet (floor 20123001 g8/300001,
    ///     sub 101090222; official 4.5 steps the authored Locked to Elevator1 exactly once).
    /// </summary>
    /// <returns>
    ///     Null when the guard does not apply (the authored state is outside the list, the prop still sits on it,
    ///     or stepping it changes nothing). Otherwise the state to land on: the current one when the prop is already
    ///     on the accepted state or on the state its sub waits for, else the accepted state, which heals a save the
    ///     old double step left on a foreign state.
    /// </returns>
    public static PropStateEnum? OneShotAdvanceTarget(List<PropStateEnum> stateList, PropStateEnum authored,
        PropStateEnum current, PropStateEnum? awaited)
    {
        if (!stateList.Contains(authored) || current == authored) return null;

        var (accepted, _) = StepToClosedOrNext(stateList, authored);
        if (accepted == authored) return null;

        return current == accepted || current == awaited ? current : accepted;
    }

    public async ValueTask<object?> CreateTrialPlayer(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        // ParamInt1 is only an avatar id for these finish types. A bare CreateTrialPlayer
        // beat (StageWin 20133003 on the Cocolia chain) must not grant that number as a trial.
        if (subMission.SubMissionInfo?.FinishType == MissionFinishTypeEnum.GetTrialAvatar)
        {
            await Player.LineupManager!.AddAvatarToCurTeam(subMission.SubMissionInfo.ParamInt1);
            return null;
        }

        if (subMission.SubMissionInfo?.FinishType == MissionFinishTypeEnum.GetTrialAvatarList)
        {
            foreach (var x in subMission.SubMissionInfo.ParamIntList ?? [])
                await Player.LineupManager!.AddAvatarToCurTeam(x);
            return null;
        }

        await Player.LineupManager!.GrantBareStoryTrial(subMission);
        return null;
    }

    public async ValueTask<object?> ReplaceTrialPlayer(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        if (subMission.SubMissionInfo?.FinishType == MissionFinishTypeEnum.GetTrialAvatar)
        {
            var ids = Player.LineupManager!.GetCurLineup()?.BaseAvatars?.ToList() ?? [];
            foreach (var x in ids)
                await Player.LineupManager!.RemoveAvatarFromCurTeam(x.BaseAvatarId, false);
            await Player.LineupManager!.AddAvatarToCurTeam(subMission.SubMissionInfo.ParamInt1);
        }

        if (subMission.SubMissionInfo?.FinishType == MissionFinishTypeEnum.GetTrialAvatarList)
        {
            var ids = Player.LineupManager!.GetCurLineup()?.BaseAvatars?.ToList() ?? [];
            foreach (var x in ids)
                await Player.LineupManager!.RemoveAvatarFromCurTeam(x.BaseAvatarId, false);
            foreach (var x in subMission.SubMissionInfo.ParamIntList ?? [])
                await Player.LineupManager!.AddAvatarToCurTeam(x);
        }

        return null;
    }

    public async ValueTask<object?> StoryLineReplaceTrialPlayer(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        if (subMission.SubMissionInfo?.FinishType == MissionFinishTypeEnum.StoryLineAddTrialAvatar)
        {
            var ids = Player.LineupManager!.GetCurLineup()?.BaseAvatars?.ToList() ?? [];
            foreach (var x in ids)
                await Player.LineupManager!.RemoveAvatarFromCurTeam(x.BaseAvatarId, false);
            await Player.LineupManager!.AddAvatarToCurTeam(subMission.SubMissionInfo.ParamInt1);
        }

        return null;
    }

    public async ValueTask<object?> ReplaceVirtualTeam(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        if (Player.LineupManager!.GetCurLineup()?.IsExtraLineup() != true) return null;

        if (subMission.SubMissionInfo?.FinishType == MissionFinishTypeEnum.GetTrialAvatar)
        {
            var ids = Player.LineupManager!.GetCurLineup()?.BaseAvatars?.ToList() ?? [];
            foreach (var x in ids)
                await Player.LineupManager!.RemoveAvatarFromCurTeam(x.BaseAvatarId, false);
            await Player.LineupManager!.AddAvatarToCurTeam(subMission.SubMissionInfo.ParamInt1);
        }

        if (subMission.SubMissionInfo?.FinishType == MissionFinishTypeEnum.GetTrialAvatarList)
        {
            var ids = Player.LineupManager!.GetCurLineup()?.BaseAvatars?.ToList() ?? [];
            foreach (var x in ids)
                await Player.LineupManager!.RemoveAvatarFromCurTeam(x.BaseAvatarId, false);
            foreach (var x in subMission.SubMissionInfo.ParamIntList ?? [])
                await Player.LineupManager!.AddAvatarToCurTeam(x);
        }

        return null;
    }

    public async ValueTask<object?> CreateHeroTrialPlayer(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        if (subMission.SubMissionInfo?.FinishType == MissionFinishTypeEnum.GetTrialAvatar)
            await Player.LineupManager!.AddAvatarToCurTeam(subMission.SubMissionInfo.ParamInt1);

        if (subMission.SubMissionInfo?.FinishType == MissionFinishTypeEnum.GetTrialAvatarList)
        {
            var list = TrailblazerAvatar.ExcludeOppositeGenderTrials(subMission.SubMissionInfo.ParamIntList ?? [],
                Player.Data.CurrentGender, TrailblazerAvatar.AvatarIdFromTrialDigits);

            foreach (var x in list)
                await Player.LineupManager!.AddAvatarToCurTeam(x);
        }

        return null;
    }

    public async ValueTask<object?> DestroyTrialPlayer(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        if (subMission.SubMissionInfo?.FinishType == MissionFinishTypeEnum.DelTrialAvatar)
            await Player.LineupManager!.RemoveAvatarFromCurTeam(subMission.SubMissionInfo.ParamInt1);

        return null;
    }

    public async ValueTask<object?> ChangeGroupState(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        if (group != null)
            foreach (var entity in Player.SceneInstance?.Entities.Values.ToList() ?? [])
                if (entity is EntityProp prop && prop.GroupId == group.Id)
                    if (prop.Excel.PropStateList.Contains(PropStateEnum.Open))
                        await prop.SetState(PropStateEnum.Open);

        return null;
    }

    public async ValueTask<object?> TriggerEntityServerEvent(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        if (group != null)
            foreach (var entity in Player.SceneInstance?.Entities.Values.ToList() ?? [])
                if (entity is EntityProp prop && prop.GroupId == group.Id)
                    if (prop.Excel.PropStateList.Contains(PropStateEnum.Open) &&
                        (prop.State == PropStateEnum.Closed || prop.State == PropStateEnum.Locked))
                        await prop.SetState(PropStateEnum.Open);

        return null;
    }

    public async ValueTask<object?> TriggerEntityEvent(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        if (act is TriggerEntityEvent triggerEntityEvent)
            if (group != null)
                foreach (var entity in Player.SceneInstance?.Entities.Values.ToList() ?? [])
                    if (entity is EntityProp prop && prop.GroupId == group.Id &&
                        prop.InstId == triggerEntityEvent.InstanceID.GetValue())
                        if (prop.Excel.PropStateList.Contains(PropStateEnum.Closed))
                            await prop.SetState(PropStateEnum.Closed);

        return null;
    }

    public async ValueTask<object?> PropSetupUITrigger(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        if (act is PropSetupUITrigger propSetupUiTrigger)
            RunClientArmed(() =>
            {
                foreach (var task in propSetupUiTrigger.ButtonCallback)
                    TriggerTask(task, subMission, group);
            });

        await ValueTask.CompletedTask;

        return null;
    }

    public async ValueTask<object?> PropStateExecute(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        // Inside a button callback this is the result of the player's press. The callback is dispatched
        // early, at accept, so applying the state here would open and persist the prop before any
        // interaction: a PropState finish check could then complete the sub without the press, and the
        // real press would no longer find the prop in its source state.
        if (ClientArmedDispatch.Value) return null;

        if (act is PropStateExecute propStateExecute)
        {
            // handle targetType
            var methodName = propStateExecute.TargetType.Type.Replace("RPG.GameCore.", "");

            var method = GetType().GetMethod(methodName);
            if (method != null)
            {
                // Target evaluators return ValueTask<object?> and are invoked through reflection, so Invoke
                // returns a boxed ValueTask rather than the resolved entity. Await it before matching the
                // result, otherwise SetState never runs for any PropStateExecute graph.
                var invoked = method.Invoke(this, [propStateExecute.TargetType, subMission, group]);
                var resolved = invoked switch
                {
                    ValueTask<object?> valueTask => await valueTask,
                    Task<object?> task => await task,
                    _ => invoked
                };
                if (resolved is EntityProp result) await result.SetState(propStateExecute.State);
            }
        }

        return null;
    }

    #endregion

    #region Task Condition

    /// <summary>Evaluates the graph's ByHeroGender predicate against the player's Trailblazer gender.</summary>
    public async ValueTask<object?> ByHeroGender(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        await ValueTask.CompletedTask;

        if (act is not ByHeroGender byGender) return false;
        var current = Player.Data.CurrentGender == Gender.Man
            ? GenderTypeEnum.GENDER_MAN
            : GenderTypeEnum.GENDER_WOMAN;
        // PredicateTaskList applies Inverse; applying it here as well would cancel it out.
        return byGender.Gender == current;
    }

    public async ValueTask<object?> ByCompareSubMissionState(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        await ValueTask.CompletedTask;

        if (act is ByCompareSubMissionState compare)
        {
            var mission = Player.MissionManager!.GetSubMissionStatus(compare.SubMissionID);
            return mission.ToStateEnum() == compare.SubMissionState;
        }

        return false;
    }

    public async ValueTask<object?> ByCompareFloorSavedValue(TaskConfigInfo act, SubMissionData subMission,
        GroupInfo? group = null)
    {
        await ValueTask.CompletedTask;

        if (act is ByCompareFloorSavedValue compare)
        {
            var value = Player.SceneData!.FloorSavedData.GetValueOrDefault(Player.Data.FloorId, []);
            return compare.CompareType switch
            {
                CompareTypeEnum.Equal => value.GetValueOrDefault(compare.Name, 0) == compare.CompareValue,
                CompareTypeEnum.Greater => value.GetValueOrDefault(compare.Name, 0) > compare.CompareValue,
                CompareTypeEnum.Less => value.GetValueOrDefault(compare.Name, 0) < compare.CompareValue,
                CompareTypeEnum.GreaterEqual => value.GetValueOrDefault(compare.Name, 0) >= compare.CompareValue,
                CompareTypeEnum.LessEqual => value.GetValueOrDefault(compare.Name, 0) <= compare.CompareValue,
                CompareTypeEnum.NotEqual => value.GetValueOrDefault(compare.Name, 0) != compare.CompareValue,
                _ => false
            };
        }

        return false;
    }

    #endregion
}
