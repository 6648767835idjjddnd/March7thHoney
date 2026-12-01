using March7thHoney.Data;
using March7thHoney.Data.Config;
using March7thHoney.Data.Config.Scene;
using March7thHoney.Data.Excel;
using March7thHoney.Database;
using March7thHoney.Database.Inventory;
using MissionCustomValueRecord = March7thHoney.Database.Quests.MissionCustomValueRecord;
using March7thHoney.Enums.Item;
using March7thHoney.Enums.Mission;
using March7thHoney.Enums.Scene;
using March7thHoney.GameServer.Game.Battle;
using March7thHoney.GameServer.Game.DailyActive;
using March7thHoney.GameServer.Game.Mission.FinishAction;
using March7thHoney.GameServer.Game.Mission.FinishType;
using March7thHoney.GameServer.Game.Mission.FinishType.Handler;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Game.Player.Components;
using March7thHoney.GameServer.Game.Scene;
using March7thHoney.GameServer.Game.Scene.Entity;
using March7thHoney.GameServer.Game.LevelTasks;
using March7thHoney.GameServer.Server.Packet.Send.HeartDial;
using March7thHoney.GameServer.Server.Packet.Send.Mission;
using March7thHoney.GameServer.Server.Packet.Send.PlayerSync;
using March7thHoney.GameServer.Server.Packet.Send.Scene;
using March7thHoney.Kcp;
using March7thHoney.Proto;
using March7thHoney.Util;
using MissionData = March7thHoney.Database.Quests.MissionData;

namespace March7thHoney.GameServer.Game.Mission;

public partial class MissionManager(PlayerInstance player) : BasePlayerManager<MissionData>(player)
{
    #region Initializer & Properties

    private static readonly Logger Logger = new("Mission");

    public static readonly Dictionary<FinishActionTypeEnum, MissionFinishActionHandler> ActionHandlers = [];
    public static readonly Dictionary<MissionFinishTypeEnum, MissionFinishTypeHandler> FinishTypeHandlers = [];

    public readonly List<int> SkipSubMissionList = []; // bug

    /// <summary>
    ///     Whether the mission system runs for THIS player. Normally the server config, but /mission start
    ///     flips it on per player so the story is playable on a server that ships with missions off.
    /// </summary>
    public bool Enabled => Data.MissionEnabled;

    #endregion

    #region Mission Actions

    public List<int> GetAllFinishedMissionIds()
    {
        return Data.FinishedSubMissionIds
            .Concat(Data.FinishedMainMissionIds)
            .Concat(Player.B51RacingManager?.CompletedMissionIDs ?? [])
            .Where(x => x > 0)
            .Distinct()
            .OrderBy(x => x)
            .ToList();
    }

    public async ValueTask<List<MissionSync?>> AcceptMainMission(int missionId, bool sendPacket = true)
    {
        if (Player.B51RacingManager?.IsCompletedMainMission(missionId) == true) return [];
        if (!Enabled) return [];
        // A Prepared main is a real accept for a direct caller (GM, or the promotion pass).
        if (Data.GetMainMissionStatus(missionId) == MissionPhaseEnum.Prepared)
            Data.SetMainMissionStatus(missionId, MissionPhaseEnum.None);
        if (Data.GetMainMissionStatus(missionId) != MissionPhaseEnum.None) return []; // already accepted
        // Get entry sub mission
        GameData.MainMissionData.TryGetValue(missionId, out var mission);
        if (mission == null) return [];

        Data.SetMainMissionStatus(missionId, MissionPhaseEnum.Accept);

        // Unwired Gap rows have no start subs or finish gate (e.g. 1054400/1054402/1054403 and 1054407/1054408/1054409).
        // Finish on accept so MultiSequence successors can advance in the same pass, as on the official server.
        // Never skip Main rows: missing MissionInfo can mean an incomplete resource dump.
        if (mission.IsDisplayOnlyGap)
        {
            await FinishMainMission(missionId);
            return [];
        }

        var list = new List<MissionSync?>();
        foreach (var i in mission.MissionInfo?.StartSubMissionList ?? [])
            list.Add(await AcceptSubMission(i, sendPacket));
        if (missionId == 1000400)
        {
            await Player.AvatarManager!.AddAvatar(1003);
            await Player.LineupManager!.AddAvatarToCurTeam(1003);
        }

        // message
        foreach (var sectionConfigExcel in GameData.MessageSectionConfigData.Values.Where(x =>
                     x.MainMissionLink == missionId))
            await Player.MessageManager!.AddMessageSection(sectionConfigExcel.ID);

        foreach (var info in mission.MissionInfo!.SubMissionList.Where(x =>
                     x.FinishType is MissionFinishTypeEnum.MessagePerformSectionFinish
                         or MissionFinishTypeEnum.MessageSectionFinish))
            await Player.MessageManager!.AddMessageSection(info.ParamInt1);

        foreach (var sync in list)
            if (sync != null) RefreshSubMissionSync(sync);
        return list;
    }

    public async ValueTask<MissionSync> AcceptMainMissionByCondition(bool sendPacket = true)
    {
        var sync = new MissionSync();
        if (!Enabled) return sync;

        foreach (var mainId in Data.PreparedMainMissionIds?.ToList() ?? [])
        {
            if (!GameData.MainMissionData.TryGetValue(mainId, out var prepared))
            {
                Data.SetMainMissionStatus(mainId, MissionPhaseEnum.None);
                continue;
            }

            var scheduled = IsMainMissionScheduled(mainId);
            if (scheduled && prepared.IsEqual(Data) && prepared.IsBeginSatisfied(Data))
            {
                foreach (var accepted in await AcceptMainMission(mainId, sendPacket))
                    MissionSyncBuilder.Merge(sync, accepted);
                continue;
            }

            if (!scheduled || !IsPreparedEligible(prepared))
                Data.SetMainMissionStatus(mainId, MissionPhaseEnum.None);
        }

        foreach (var nextMission in GameData.MainMissionData.Values)
        {
            if (Data.GetMainMissionStatus(nextMission.MainMissionID) != MissionPhaseEnum.None)
                continue;
            if (!IsMainMissionScheduled(nextMission.MainMissionID)) continue;

            var take = nextMission.IsEqual(Data);
            var begin = nextMission.IsBeginSatisfied(Data);
            if (take && begin)
            {
                foreach (var accepted in await AcceptMainMission(nextMission.MainMissionID, sendPacket))
                    MissionSyncBuilder.Merge(sync, accepted);
                continue;
            }

            if (IsPreparedEligible(nextMission))
                AcceptPrepared(nextMission, sync);
        }

        RefreshSubMissionSync(sync);
        if (sendPacket && sync.MissionList.Any(mission => mission.Status == MissionStatus.MissionPrepared))
        {
            var preparedSync = new MissionSync();
            foreach (var mission in sync.MissionList)
                if (mission.Status == MissionStatus.MissionPrepared)
                    preparedSync.MissionList.Add(mission);
            await Player.SendPacket(new PacketPlayerSyncScNotify(preparedSync));
        }

        return sync;
    }

    public async ValueTask<List<MissionSync?>> ReAcceptMainMission(int missionId, bool sendPacket = true)
    {
        if (Player.B51RacingManager?.IsCompletedMainMission(missionId) == true) return [];
        if (!Enabled) return [];

        GameData.MainMissionData.TryGetValue(missionId, out var mission);
        if (mission == null) return [];
        // Re-accepting abandons this mission's current run, so its handover must not survive the reset.
        Player.GetComponentOrDefault<RemoteControlComponent>()?.ClearRemoteControl(missionId);
        MissionSync sync = new();

        foreach (var subMission in mission.SubMissionIds.Where(id => !IsCompletedActivitySubMission(id)))
            if (Data.GetSubMissionStatus(subMission) == MissionPhaseEnum.Finish ||
                Data.GetSubMissionStatus(subMission) == MissionPhaseEnum.Accept)
                sync.MissionList.Add(new Proto.Mission
                {
                    Id = (uint)subMission,
                    Status = MissionStatus.MissionNone
                });

        foreach (var subMission in
                 mission.SubMissionIds.Where(id => !IsCompletedActivitySubMission(id)))
        {
            Data.SetSubMissionStatus(subMission, MissionPhaseEnum.None); // reset
            // Re-accept restarts this run. RemoveMainMission and the Rogue tutorial replay both clear the
            // counter as well; leaving it here would report an already-complete objective on the next sync.
            Data.SubMissionProgressDict.TryRemove(subMission, out _);
        }

        Data.SetMainMissionStatus(missionId, MissionPhaseEnum.None); // reset
        // The custom values belong to the run that just ended. Keeping them would make an AddCustomValue
        // finish action of the new run count on top of the old total.
        if (Data.MainMissionCustomValues.TryRemove(missionId, out _)) MarkDirty();
        MissionSyncBuilder.NoteRemovedMain(sync, missionId);
        MissionSyncBuilder.Finalize(sync);
        await Player.SendPacket(new PacketPlayerSyncScNotify(sync));

        var accepted = await AcceptMainMission(missionId, sendPacket);
        // A forced re-accept is a server-authoritative change of the tracked objective. Use the same
        // response a client track request receives, otherwise the navigator keeps the previous mission
        // until the client happens to re-pull mission data.
        await SetTrackingMainMissionId(missionId, sendPacket);
        return accepted;
    }

    /// <summary>
    ///     Re-derives the running sub-missions of every accepted main mission, so a save written while the
    ///     mission graph was incomplete becomes playable again instead of staying frozen forever.
    /// </summary>
    /// <remarks>
    ///     A main mission with no running sub is a dead end: the client renders an empty objective list,
    ///     no finish gate can ever close, and every successor gated on it stays out of the mission log.
    ///     Saves made before the 4.5.0 resource rebuild are full of them - the truncated MissionInfo
    ///     registered no sub-missions at all, so AcceptMainMission flipped the main to Accept and then
    ///     accepted nothing. The data is fixed now, but the stored state is not, and nothing in the normal
    ///     login path ever revisits an already-accepted main.
    ///     For each stalled main this replays the steps the live flow would have taken: auto-close a
    ///     display-only Gap row, close a main whose finish gate is already fully satisfied, and otherwise
    ///     re-arm the front line - first the successors of the subs the player did finish, so a half-played
    ///     chapter resumes where it stopped rather than replaying from the top, then the entry subs, which
    ///     is a no-op unless the mission never actually started.
    ///     A main that is still empty afterwards is a real data gap: it is reported, never force-skipped,
    ///     because skipping a playable Main-type row silently eats content.
    /// </remarks>
    public async ValueTask<MissionRepairReport> RepairStalledMainMissions(bool sendPacket = true)
    {
        var report = new MissionRepairReport();
        if (!Enabled) return report;

        await NormalizeFinishedMainSubs(sendPacket);
        await CleanupUnavailableScheduledMissions(sendPacket);
        RepairMissingFloorSavedValues();

        // Closing one main accepts its successors, and a successor can itself land stalled, so keep
        // sweeping. `handled` makes every main a one-shot, which is what bounds the loop.
        var handled = new HashSet<int>();
        while (true)
        {
            var pending = Data.RunningMainMissionIds
                .Where(x => x > 0 && !handled.Contains(x))
                .OrderBy(x => x)
                .ToList();
            if (pending.Count == 0) break;

            var changed = false;
            foreach (var mainId in pending)
            {
                handled.Add(mainId);
                if (!GameData.MainMissionData.TryGetValue(mainId, out var main)) continue;
                // Closing an earlier main can cascade through this one, so re-check the snapshot entry.
                if (Data.GetMainMissionStatus(mainId) != MissionPhaseEnum.Accept) continue;
                if (HasRunningSubMission(main)) continue; // healthy: the player has something to do

                if (await CloseSatisfiedMainMission(mainId, main))
                {
                    report.Closed.Add(mainId);
                    changed = true;
                    continue;
                }

                var sync = new MissionSync();
                await TriggerNextSubMissions(main, sync, true);
                if (sendPacket && sync.MissionList.Count > 0)
                    await Player.SendPacket(new PacketPlayerSyncScNotify(sync));

                // Only when the continuation found nothing: an entry sub is None either because the
                // mission never started, or because it is genuinely still ahead of the player.
                if (!HasRunningSubMission(main))
                    foreach (var subId in main.MissionInfo.StartSubMissionList)
                        await AcceptSubMission(subId, sendPacket);

                if (HasRunningSubMission(main))
                {
                    report.Resumed.Add(mainId);
                    changed = true;
                }
                else
                {
                    report.Stalled.Add(mainId);
                }
            }

            if (!changed) break;
        }

        // A track pointing at a main with nothing running is the "lost objective list" symptom, so
        // re-resolve it whenever the repair left the tracked mission without a front line.
        var tracked = Data.TrackingMainMissionId;
        if (tracked <= 0 || Data.GetMainMissionStatus(tracked) != MissionPhaseEnum.Accept ||
            !HasRunningSubMission(tracked))
        {
            var resolved = ResolveTrackingMainMissionId(0);
            if (resolved != tracked)
            {
                // Writing a zero is also a change. Without marking it, the cleared tracker would never
                // reach the database when no other manager dirties the uid in this repair cycle.
                Data.TrackingMainMissionId = resolved;
                if (resolved > 0) report.RetrackedTo = resolved;
                else report.TrackingCleared = true;
            }
        }

        if (report.Changed) MarkDirty();

        if (report.Resumed.Count > 0 || report.Closed.Count > 0)
            Logger.Debug($"Repaired stalled mission state for uid {Player.Uid}: " +
                        $"resumed [{string.Join(", ", report.Resumed)}], closed [{string.Join(", ", report.Closed)}]" +
                        (report.RetrackedTo > 0 ? $", tracking -> {report.RetrackedTo}" : ""));

        if (report.Stalled.Count > 0)
            Logger.Debug($"uid {Player.Uid} has {report.Stalled.Count} accepted main mission(s) with no " +
                        $"runnable sub-mission left: [{string.Join(", ", report.Stalled)}]. Their sub-mission " +
                        "graph is missing or their gate is unreachable, so they block every successor - " +
                        "restore the graph (Config/Custom/MissionInfoOverride.json or a resource rebuild), " +
                        "or close them by hand with /mission finishmain <id>.");

        return report;
    }

    /// <summary>
    ///     Closes a stalled main that has nothing left to run: a row that ships no gameplay at all, or one
    ///     whose finish gate is already fully satisfied and that FinishSubMission simply never got to close.
    /// </summary>
    private async ValueTask<bool> CloseSatisfiedMainMission(int mainId, MainMissionExcel main)
    {
        var gate = main.MissionInfo.FinishSubMissionList;

        // Only empty Branch/Gap rows have nothing to run (4.5.0 examples: 4010146, 4010241–4010246, 4011800).
        // For Main or Unknown (including caches predating Type), an empty graph can mean an incomplete dump.
        var empty = main.MissionInfo.SubMissionList.Count == 0 && gate.Count == 0 &&
                    main.Type is MainMissionTypeEnum.Branch or MainMissionTypeEnum.Gap;

        var satisfied = main.IsDisplayOnlyGap || empty ||
                        (gate.Count > 0 && gate.All(IsSubMissionSettled));
        if (!satisfied) return false;

        await FinishMainMission(mainId);
        return Data.GetMainMissionStatus(mainId) == MissionPhaseEnum.Finish;
    }

    /// <summary>
    ///     Whether a sub-mission no longer holds its main mission open. Cancel is terminal (a deleted sub can
    ///     be neither accepted nor finished again), so a finish gate that lists one would never be met if only
    ///     Finish counted. SubMissionFinishCnt counts Cancel the same way.
    /// </summary>
    private bool IsSubMissionSettled(int subMissionId)
    {
        return GetSubMissionStatus(subMissionId) is MissionPhaseEnum.Finish or MissionPhaseEnum.Cancel;
    }

    private bool HasRunningSubMission(int mainMissionId)
    {
        return GameData.MainMissionData.TryGetValue(mainMissionId, out var main) && HasRunningSubMission(main);
    }

    private bool HasRunningSubMission(MainMissionExcel main)
    {
        foreach (var sub in main.MissionInfo.SubMissionList)
            if (Data.GetSubMissionStatus(sub.ID) == MissionPhaseEnum.Accept)
                return true;

        return false;
    }

    public async ValueTask RemoveMainMission(int missionId, bool sendPacket = true)
    {
        if (Player.B51RacingManager?.IsCompletedMainMission(missionId) == true) return;
        if (!Enabled) return;
        Data.SetMainMissionStatus(missionId, MissionPhaseEnum.None);

        GameData.MainMissionData.TryGetValue(missionId, out var mission);
        if (mission == null) return;

        MissionSync sync = new();

        foreach (var subMission in mission.SubMissionIds.Where(id => !IsCompletedActivitySubMission(id)))
        {
            Data.SetSubMissionStatus(subMission, MissionPhaseEnum.None);
            await SetMissionProgress(subMission, 0, false);
            sync.MissionList.Add(new Proto.Mission
            {
                Id = (uint)subMission,
                Status = MissionStatus.MissionNone
            });
        }

        MissionSyncBuilder.NoteRemovedMain(sync, missionId);
        MissionSyncBuilder.Finalize(sync);
        if (sendPacket) await Player.SendPacket(new PacketPlayerSyncScNotify(sync));
    }

    public async ValueTask AcceptSubMission(int missionId)
    {
        if (!Enabled) return;
        await AcceptSubMission(missionId, true);
    }

    public async ValueTask<MissionSync?> AcceptSubMission(int missionId, bool sendPacket,
        bool doFinishTypeAction = true)
    {
        if (!Enabled || IsCompletedActivitySubMission(missionId)) return null;
        GameData.SubMissionInfoData.TryGetValue(missionId, out var mission);
        if (mission == null) return null;
        if (Data.GetSubMissionStatus(missionId) != MissionPhaseEnum.None) return null; // already accepted

        Data.SetSubMissionStatus(missionId, MissionPhaseEnum.Accept);
        if (missionId == SceneCompatRules.RogueGalleryUnlockSubMission) await RefreshRogueGalleryProps();

        var sync = new MissionSync();
        MissionSyncBuilder.NoteAcceptedSub(sync, missionId);

        if (sendPacket)
        {
            await Player.SendPacket(new PacketPlayerSyncScNotify(sync));
            if (Player.SceneInstance != null)
            {
                await Player.SceneInstance.SyncGroupInfo();
                await EnsureRunningKillMonsterTargetsVisible();
                await EnsureRunningFiveDimEntryPropsOpen();
                await SyncStartedKillMonsterSceneSnapshot(sync);
            }
        }

        if (mission.SubMissionInfo != null)
            try
            {
                FinishTypeHandlers.TryGetValue(mission.SubMissionInfo.FinishType, out var handler);
                if (doFinishTypeAction)
                    if (handler != null)
                        await handler.HandleMissionFinishType(Player, mission.SubMissionInfo, null);
            }
            catch
            {
            }

        if (SkipSubMissionList.Contains(missionId)) await FinishSubMission(missionId);

        if (sendPacket && mission.SubMissionInfo?.LevelFloorID == Player.SceneInstance?.FloorId)
            if (mission.SubMissionInfo?.GroupIDList != null)
                foreach (var group in mission.SubMissionInfo.GroupIDList)
                    await Player.SceneInstance!.EntityLoader!.LoadGroup(group);

        // TODO: Mission Task
        Player.TaskManager?.MissionTaskTrigger.TriggerMissionTask(missionId);

        RefreshSubMissionSync(sync);
        // SubMissionTaken conditions become satisfied on acceptance. A silent acceptance must not push
        // scene or lineup packets through the evaluator; the caller that publishes the merged sync
        // evaluates instead. During a mission completion the Story Line manager defers this call until
        // the finish actions have run.
        if (sendPacket && Player.StoryLineManager != null) await Player.StoryLineManager.EvaluateTransitions();
        return sync;
    }

    public async ValueTask FinishMainMission(int missionId)
    {
        if (Player.B51RacingManager?.IsCompletedMainMission(missionId) == true) return;
        if (!Enabled) return;
        if (!GameData.MainMissionData.TryGetValue(missionId, out var mainMission)) return;
        if (Data.GetMainMissionStatus(missionId) != MissionPhaseEnum.Accept) return;
        Data.SetMainMissionStatus(missionId, MissionPhaseEnum.Finish);
        var sync = new MissionSync();
        sync.FinishedMainMissionIdList.Add((uint)missionId);
        // get next main mission
        foreach (var mission in mainMission.SubMissionIds)
            if (GetSubMissionStatus(mission) != MissionPhaseEnum.Finish)
                if (Data.GetSubMissionStatus(mission) != MissionPhaseEnum.Finish)
                {
                    Data.SetSubMissionStatus(mission, MissionPhaseEnum.Finish);
                    sync.MissionList.Add(new Proto.Mission
                    {
                        Id = (uint)mission,
                        Status = MissionStatus.MissionFinish
                    });
                }

        // Release this mission's handover before accepting successors: an accepted successor can start a new
        // handover in the same completion pass, and a later unscoped clear would erase it.
        Player.GetComponentOrDefault<RemoteControlComponent>()?.ClearRemoteControl(missionId);
        var mainSync = await AcceptMainMissionByCondition(false);
        MissionSyncBuilder.Merge(sync, mainSync);

        RefreshSubMissionSync(sync);
        await Player.SendPacket(new PacketPlayerSyncScNotify(sync));
        if (Player.SceneInstance != null)
        {
            await Player.SceneInstance.SyncGroupInfo();
            await LoadRunningMissionGroupsForCurrentFloor();
            await EnsureRunningKillMonsterTargetsVisible();
            await EnsureRunningFiveDimEntryPropsOpen();
            await SyncStartedKillMonsterSceneSnapshot(sync);
        }

        await Player.SendPacket(new PacketStartFinishMainMissionScNotify(missionId));
        await Player.SendPacket(new PacketFinishedMissionScNotify(missionId));
        await HandleMissionReward(missionId);
        await HandleFinishType(MissionFinishTypeEnum.FinishMission);

        // A finished daily main mission feeds the daily training counters (quest 2100003 "Complete 1 Daily
        // Mission" is FinishTodayDailyMissionCnt; cycle quests 1001802/1001925 are FinishDailyMissionCnt).
        if (mainMission.Type == MainMissionTypeEnum.Daily &&
            Player.GetComponentOrDefault<DailyActiveManager>()?.RecordDailyMission(missionId) == true)
        {
            await HandleFinishType(MissionFinishTypeEnum.FinishTodayDailyMissionCnt);
            await HandleFinishType(MissionFinishTypeEnum.FinishDailyMissionCnt);
        }

        // Inside a mission completion this is deferred to the outermost FinishSubMission, which performs
        // a single evaluation for the whole chain; direct callers evaluate force-finished subs here.
        if (Player.StoryLineManager != null) await Player.StoryLineManager.EvaluateTransitions();
        await Player.RaidManager!.CheckIfLeaveRaid();
    }

    public async ValueTask DeleteSubMission(int missionId)
    {
        if (!Enabled || missionId <= 0) return;
        // Only a running sub (or one deleted before) is cancelled. A finished sub keeps its Finish state:
        // moving it to Cancel would drop it from FinishedSubMissionIds and flip every check that relies on it.
        var status = Data.GetSubMissionStatus(missionId);
        if (status is MissionPhaseEnum.None or MissionPhaseEnum.Finish) return;

        Data.SetSubMissionStatus(missionId, MissionPhaseEnum.Cancel);
        Data.SubMissionProgressDict.Remove(missionId, out _);
        DatabaseHelper.MarkDirty(Player.Uid);

        var sync = new MissionSync();
        sync.MissionList.Add(new Proto.Mission
        {
            Id = (uint)missionId,
            Status = MissionStatus.MissionNone
        });
        await Player.SendPacket(new PacketPlayerSyncScNotify(sync));
        if (Player.SceneInstance != null)
            await Player.SceneInstance.SyncGroupInfo();
    }

    public async ValueTask FinishSubMission(int missionId)
    {
        // Successors accepted by this completion would otherwise evaluate Story Line transitions
        // before the finish actions run, and an automatic finish would pre-empt a configured
        // ChangeStoryLine exit. Hold the evaluator back and run it once after the whole completion.
        var storyLine = Player.StoryLineManager;
        bool finished;
        storyLine?.BeginDeferral();
        try
        {
            finished = await FinishSubMissionCore(missionId);
        }
        finally
        {
            storyLine?.EndDeferral();
        }

        if (finished && storyLine != null) await storyLine.EvaluateTransitions();
    }

    private async ValueTask<bool> FinishSubMissionCore(int missionId)
    {
        if (!Enabled || IsCompletedActivitySubMission(missionId)) return false;
        GameData.SubMissionInfoData.TryGetValue(missionId, out var subMission);
        if (subMission == null) return false;
        var mainMissionId = subMission.MainMissionId;
        if (Data.GetSubMissionStatus(missionId) != MissionPhaseEnum.Accept) return false; // not accepted
        GameData.MainMissionData.TryGetValue(mainMissionId, out var mainMission); // get main mission
        if (mainMission == null) return false;
        Data.SetSubMissionStatus(missionId, MissionPhaseEnum.Finish); // set finish

        await SetMissionProgress(missionId, subMission.SubMissionInfo?.Progress ?? 1);

        var sync = new MissionSync();
        sync.MissionList.Add(new Proto.Mission
        {
            Id = (uint)missionId,
            Status = MissionStatus.MissionFinish,
            Progress = (uint)(subMission.SubMissionInfo?.Progress ?? 1)
        });

        await TriggerNextSubMissions(mainMission, sync);

        // Raid domain portals: a kill opens them before the sync, any other clearing sub right after the
        // finish notify (official order).
        var killSub = subMission.SubMissionInfo?.FinishType == MissionFinishTypeEnum.KillMonster;
        if (killSub && Player.SceneInstance != null)
            await Player.SceneInstance.OpenRaidDomainPortals(missionId, true);

        await Player.SendPacket(new PacketPlayerSyncScNotify(sync));
        if (Player.SceneInstance != null)
        {
            await Player.SceneInstance.SyncGroupInfo();
            await LoadRunningMissionGroupsForCurrentFloor();
            await EnsureRunningKillMonsterTargetsVisible();
            await EnsureRunningFiveDimEntryPropsOpen();
            await SyncStartedKillMonsterSceneSnapshot(sync);
        }

        await Player.SendPacket(new PacketStartFinishSubMissionScNotify(missionId));
        if (!killSub && Player.SceneInstance != null)
            await Player.SceneInstance.OpenRaidDomainPortals(missionId, true);
        await ApplyPropStateFinishEffect(subMission.SubMissionInfo);
        if (Player.SceneInstance != null)
            await Player.SceneInstance.ApplyStoryLiftUnlock(missionId, subMission.SubMissionInfo?.LevelFloorID ?? 0,
                true);

        if (mainMission.MissionInfo != null)
            await HandleFinishAction(mainMission.MissionInfo, missionId, mainMissionId);

        // Get if it should finish main mission
        // get current main mission
        var shouldFinish = true;
        mainMission.MissionInfo?.FinishSubMissionList.ForEach(id =>
        {
            if (!IsSubMissionSettled(id)) shouldFinish = false;
        });

        foreach (var nextMission in GetRunningSubMissionList())
        {
            var finishType = FinishTypeHandlers.ContainsKey(nextMission.FinishType)
                ? nextMission.FinishType
                : MissionHandlerGroupPropertyValue.MatchesMission(nextMission)
                    ? MissionFinishTypeEnum.GroupPropertyValue
                    : nextMission.FinishType;
            FinishTypeHandlers.TryGetValue(finishType, out var handler);
            if (handler != null) await handler.HandleMissionFinishType(Player, nextMission, null);
        }

        if (shouldFinish) await FinishMainMission(mainMissionId);

        await HandleSubMissionNarrativeHooks(missionId);

        // handle reward
        await HandleSubMissionReward(missionId);
        return true;
    }

    // Accept the sub-missions unlocked by finishing one, honoring AnySequence (OR) / MultiSequence (AND) gates.
    private async ValueTask TriggerNextSubMissions(MainMissionExcel mainMission, MissionSync sync,
        bool doFinishTypeAction = false)
    {
        foreach (var nextMission in mainMission.MissionInfo?.SubMissionList ?? [])
        {
            if (nextMission.TakeType != SubMissionTakeTypeEnum.AnySequence &&
                nextMission.TakeType != SubMissionTakeTypeEnum.MultiSequence) continue;
            var canAccept = nextMission.TakeType == SubMissionTakeTypeEnum.MultiSequence; // mean and operation
            foreach (var id in nextMission.TakeParamIntList ?? [])
                if (GetSubMissionStatus(id) != MissionPhaseEnum.Finish &&
                    nextMission.TakeType == SubMissionTakeTypeEnum.MultiSequence)
                {
                    canAccept = false;
                    break;
                }
                else if (GetSubMissionStatus(id) == MissionPhaseEnum.Finish &&
                         nextMission.TakeType == SubMissionTakeTypeEnum.AnySequence) // or operation
                {
                    canAccept = true;
                    break;
                }

            if (canAccept)
            {
                var s = await AcceptSubMission(nextMission.ID, false, doFinishTypeAction);
                MissionSyncBuilder.Merge(sync, s);
            }
        }

        RefreshSubMissionSync(sync);
    }

    private void RefreshSubMissionSync(MissionSync sync)
    {
        // Accepting a successor can enter a scene and finish it (or an earlier successor)
        // recursively. Publish the current state, not the Doing snapshot created before that work.
        // Prepared openers are not stored as running subs; refreshing them would publish MissionNone.
        foreach (var mission in sync.MissionList)
        {
            if (mission.Status == MissionStatus.MissionPrepared) continue;
            mission.Status = GetSubMissionStatus((int)mission.Id).ToProto();
            mission.Progress = (uint)GetMissionProgress((int)mission.Id);
        }

        MissionSyncBuilder.Finalize(sync);
    }

    // Hardcoded story-mission side effects (Heliobus lineup swap / HeartDial script unlocks).
    private async ValueTask HandleSubMissionNarrativeHooks(int missionId)
    {
        if (missionId == 101140201)
        {
            var list = Player.LineupManager!.GetCurLineup()!.BaseAvatars!
                .Select(x => x.SpecialAvatarId > 0 ? x.SpecialAvatarId : x.BaseAvatarId).ToList();
            list[list.IndexOf(8001)] = Player.Data.CurrentGender == Gender.Man ? 1008003 : 1008004;
            Player.LineupManager!.SetExtraLineup(ExtraLineupType.LineupHeliobus, list);
        }

        if (missionId == 103040103)
            await Player.SendPacket(new PacketHeartDialScriptChangeScNotify(HeartDialUnlockStatus.UnlockSingle));

        if (missionId == 103040104)
            await Player.SendPacket(new PacketHeartDialScriptChangeScNotify(HeartDialUnlockStatus.UnlockAll));
    }

    public async ValueTask HandleFinishAction(MissionInfo info, int subMissionId, int mainMissionId = 0)
    {
        var subMission = info.SubMissionList.Find(x => x.ID == subMissionId);
        if (subMission == null) return;

        // FinishSubMission already resolved the authoritative parent id from GameData. Fall back to the
        // same source for any caller that has not supplied it; MissionInfo.MainMissionID is only set by
        // the optional override loader and is zero for normally loaded mission graphs.
        if (mainMissionId <= 0 && GameData.SubMissionInfoData.TryGetValue(subMissionId, out var subData))
            mainMissionId = subData.MainMissionId;
        if (mainMissionId <= 0) mainMissionId = info.MainMissionID;

        // SetFloorSavedValue actions run before the other finish actions, so a teleport in the same list
        // enters a floor whose saved values are already in place.
        var actions = subMission.FinishActionList ?? [];
        foreach (var action in actions)
            if (action.FinishActionType == FinishActionTypeEnum.SetFloorSavedValue)
                await HandleFinishAction(action, mainMissionId);
        foreach (var action in actions)
            if (action.FinishActionType != FinishActionTypeEnum.SetFloorSavedValue)
                await HandleFinishAction(action, mainMissionId);
    }

    public async ValueTask HandleFinishAction(FinishActionInfo actionInfo, int mainMissionId = 0)
    {
        ActionHandlers.TryGetValue(actionInfo.FinishActionType, out var handler);
        if (handler != null)
            await handler.OnHandle(actionInfo.FinishActionPara, actionInfo.FinishActionParaString, Player,
                mainMissionId);
    }

    public async ValueTask HandleMissionReward(int mainMissionId)
    {
        if (Data.ReplayedRogueTutorialRewardIds.Contains(mainMissionId)) return;
        GameData.MainMissionData.TryGetValue(mainMissionId, out var mainMission);
        if (mainMission == null) return;
        GameData.RewardDataData.TryGetValue(mainMission.RewardID, out var reward);
        var itemList = new List<ItemData>();

        foreach (var item in reward?.GetItems() ?? [])
        {
            GameData.ItemConfigData.TryGetValue(item.Item1, out var itemExcel);
            var res = await Player.InventoryManager!.AddItem(item.Item1, item.Item2,
                itemExcel?.ItemMainType == ItemMainTypeEnum.AvatarCard); // notify if avatar card
            if (res != null) itemList.Add(res);
        }

        var hCoin = await Player.InventoryManager!.AddItem((int)VirtualItemEnum.Hcoin, reward?.Hcoin ?? 0, false);
        if (hCoin != null) itemList.Add(hCoin);

        foreach (var i in mainMission.SubRewardList)
        {
            GameData.RewardDataData.TryGetValue(i, out var rewardDataExcel);
            var hCoin2 = await Player.InventoryManager!.AddItem((int)VirtualItemEnum.Hcoin, rewardDataExcel?.Hcoin ?? 0, false); // hcoin
            if (hCoin2 != null) itemList.Add(hCoin2);
            foreach (var item in rewardDataExcel?.GetItems() ?? []) // items
            {
                GameData.ItemConfigData.TryGetValue(item.Item1, out var itemExcel);
                var res = await Player.InventoryManager!.AddItem(item.Item1, item.Item2,
                    itemExcel?.ItemMainType == ItemMainTypeEnum.AvatarCard); // notify if avatar card
                if (res != null) itemList.Add(res);
            }
        }


        if (itemList.Count > 0)
            await Player.SendPacket(new PacketMissionRewardScNotify(mainMissionId, 0, itemList));
    }

    public async ValueTask HandleSubMissionReward(int subMissionId)
    {
        GameData.SubMissionInfoData.TryGetValue(subMissionId, out var subMission);
        if (subMission == null) return;
        var itemList = new List<ItemData>();

        if (!Data.ReplayedRogueTutorialRewardIds.Contains(subMission.MainMissionId))
        {
            GameData.RewardDataData.TryGetValue(subMission.SubMissionInfo?.SubRewardID ?? 0, out var reward);
            foreach (var item in reward?.GetItems() ?? [])
            {
                GameData.ItemConfigData.TryGetValue(item.Item1, out var itemExcel);
                var res = await Player.InventoryManager!.AddItem(item.Item1, item.Item2,
                    itemExcel?.ItemMainType == ItemMainTypeEnum.AvatarCard); // notify if avatar card
                if (res != null) itemList.Add(res);
            }
        }

        // The notify is what draws the "Items Obtained" band, and it also lists the items the sub's
        // addMissionItem actions handed over (already granted by HandleFinishAction). Official 4.7: finishing
        // 102110125 sends StartFinishSubMissionScNotify -> PlayerSyncScNotify{140124 x1} ->
        // SubMissionRewardScNotify{140124 x1}, and a sub that grants nothing gets no notify at all.
        itemList.AddRange(MissionItemGrants(subMission.SubMissionInfo));
        if (itemList.Count == 0) return;

        await Player.SendPacket(new PacketSubMissionRewardScNotify(subMissionId, itemList));
    }

    /// <summary>
    ///     The (item, count) pairs a sub's addMissionItem / addRecoverMissionItem finish actions grant, for display
    ///     only. Zero and unpaired entries are skipped.
    /// </summary>
    private static List<ItemData> MissionItemGrants(SubMissionInfo? info)
    {
        var items = new List<ItemData>();
        foreach (var action in info?.FinishActionList ?? [])
        {
            if (action.FinishActionType is not (FinishActionTypeEnum.addMissionItem
                or FinishActionTypeEnum.addRecoverMissionItem)) continue;
            var para = action.FinishActionPara;
            for (var i = 0; i + 1 < para.Count; i += 2)
                if (para[i] > 0 && para[i + 1] > 0)
                    items.Add(new ItemData { ItemId = para[i], Count = para[i + 1] });
        }

        return items;
    }

    public async ValueTask HandleFinishType(MissionFinishTypeEnum finishType, object? arg = null, bool pushQuest = true)
    {
        FinishTypeHandlers.TryGetValue(finishType, out var handler);
        foreach (var mission in GetRunningSubMissionList())
            if (mission.FinishType == finishType ||
                (finishType is MissionFinishTypeEnum.GroupPropertyValue or MissionFinishTypeEnum.FiveDimFinish &&
                 MissionHandlerGroupPropertyValue.MatchesMission(mission)))
                if (handler != null)
                    await handler.HandleMissionFinishType(Player, mission, arg);

        foreach (var quest in Player.QuestManager?.GetRunningQuest() ?? [])
        {
            var excel = GameData.QuestDataData.GetValueOrDefault(quest.QuestId);
            if (excel == null) continue;
            var finishWay = GameData.FinishWayData.GetValueOrDefault(excel.FinishWayID);
            if (finishWay == null) continue;
            if (finishWay.FinishType == finishType)
                if (handler != null)
                    await handler.HandleQuestFinishType(Player, excel, finishWay, arg);
        }

        if (pushQuest)
            await Player.QuestManager!.SyncQuest();
    }

    /// <summary>Raises one occurrence of a "+N per event" finish type (see <see cref="MissionCountEvent" />).</summary>
    public ValueTask TriggerCountEvent(MissionFinishTypeEnum finishType, int count = 1, int param = 0)
    {
        return HandleFinishType(finishType, new MissionCountEvent(finishType, count, param));
    }

    public async ValueTask HandleAllFinishType(object? arg = null)
    {
        foreach (var handler in FinishTypeHandlers) await HandleFinishType(handler.Key, arg, false);
        await Player.QuestManager!.SyncQuest();
    }

    /// <summary>Returns whether the talk string closed any mission or quest gate.</summary>
    public async ValueTask<bool> HandleTalkStr(string talkString)
    {
        if (!Enabled) return false;

        // Tutorial level graphs report their intermediate Auto talks from inside the run. They are
        // not entry subs and have no predecessor, so arm only the matching reported talk on its floor.
        if (Player.RogueManager?.RogueInstance is { Status: RogueStatus.Doing } run)
            foreach (var tutorialId in new[] { 4030001, 4030002 })
            {
                if (GetMainMissionStatus(tutorialId) != MissionPhaseEnum.Accept ||
                    run.AreaId != 100 || run.MapId != (tutorialId == 4030001 ? 1 : 2)) continue;
                foreach (var sub in GameData.MainMissionData[tutorialId].MissionInfo.SubMissionList)
                    if (sub.TakeType == SubMissionTakeTypeEnum.Auto && sub.FinishType == MissionFinishTypeEnum.Talk
                        && sub.ParamStr1 == talkString && sub.LevelFloorID == Player.Data.FloorId)
                        await AcceptSubMission(sub.ID, false);
            }

        var handled = false;

        foreach (var mission in GetRunningSubMissionList())
            if (mission.FinishType == MissionFinishTypeEnum.Talk)
                if (mission.ParamStr1 == talkString)
                {
                    await FinishSubMission(mission.ID);
                    handled = true;
                }

        foreach (var quest in Player.QuestManager?.GetRunningQuest() ?? [])
        {
            var excel = GameData.QuestDataData.GetValueOrDefault(quest.QuestId);
            if (excel == null) continue;
            var finishWay = GameData.FinishWayData.GetValueOrDefault(excel.FinishWayID);
            if (finishWay == null) continue;
            if (finishWay.FinishType == MissionFinishTypeEnum.Talk)
                if (finishWay.ParamStr1 == talkString)
                {
                    await Player.QuestManager!.FinishQuest(quest.QuestId);
                    handled = true;
                }
        }

        return handled;
    }

    /// <summary>
    ///     Finishes the running subs whose own graph waits on a custom string that a mission graph just fired
    ///     (a WaitCustomString paired with the sub's FinishPerformanceMission in one task list).
    /// </summary>
    /// <remarks>
    ///     Official 4.7: the whisper beat of main 2020103 fires "202010306_Finish" ... "202010309_Finish" from
    ///     sub 202010360's graph and the server closes the leftover transcribe-ladder sub (202010308, a Talk
    ///     sub) with no client report. Without this the ladder sub stayed Doing forever and kept a dead
    ///     "N/500" objective in the tracker. Finishing one step can accept the next one waiting on the same
    ///     string, so the lookup repeats until nothing new matches.
    ///     <paramref name="firingSubMissionId" /> is never resolved: a sub whose graph fires and waits on its
    ///     own string (the Vidyadhara seal position talks 102150104-106) completes on the player's action,
    ///     and resolving it at accept removed the three seal markers from the minimap.
    /// </remarks>
    public async ValueTask FinishCustomStringWaiters(string value, int firingSubMissionId)
    {
        if (!Enabled || value.Length == 0) return;

        var tried = new HashSet<int>();
        while (true)
        {
            var waiters = GetRunningSubMissionIdList()
                .Where(id => id != firingSubMissionId && !tried.Contains(id))
                .Where(id => GameData.SubMissionInfoData.GetValueOrDefault(id)?.SubMissionTaskInfo
                    ?.FinishesOnCustomString(value, $"Mission_{id}") == true)
                .ToList();
            if (waiters.Count == 0) return;

            foreach (var id in waiters)
            {
                tried.Add(id);
                await FinishSubMission(id);
            }
        }
    }

    public async ValueTask HandleCustomValue(List<MissionCustomValue> values, int missionId)
    {
        if (!Enabled) return;

        GameData.SubMissionInfoData.TryGetValue(missionId, out var subMission);
        if (subMission == null) return;
        GameData.MainMissionData.TryGetValue(subMission.MainMissionId, out var mainMission);
        if (mainMission == null) return;

        await ApplyCustomValues(mainMission, values, true);
    }

    /// <summary>
    ///     UpdateMainMissionCustomValueCsReq: the client's act-level SetMissionCustomValue reports a choice
    ///     against the main directly (official 4.4 {main_mission_id, value, BGDFHBAANLB "LoadGroup_1"}). Acts that
    ///     branch on ByCompareMissionCustomValue read the stored value back, so a dropped report leaves the
    ///     next choice talk open with nobody speaking.
    /// </summary>
    public async ValueTask<Retcode> UpdateMainMissionCustomValue(int mainMissionId, uint value, string name)
    {
        if (!Enabled) return Retcode.RetSucc;
        if (!GameData.MainMissionData.TryGetValue(mainMissionId, out var mainMission))
            return Retcode.RetMissionNotExist;
        if (GetMainMissionStatus(mainMissionId) != MissionPhaseEnum.Accept) return Retcode.RetMissionNotDoing;
        if (name.Length == 0) return Retcode.RetMissionCustomValueNotValid;

        // The request carries no slot index. Resolve it from the main's declared values when the cache knows
        // their names; otherwise the record is name-keyed only and the index-addressed gates are skipped.
        var slot = mainMission.MissionInfo?.MissionCustomValueList.Find(x => x.Name == name);

        // The name is client input and not every reported name is declared, so bound the distinct records
        // one main can collect instead of rejecting undeclared names.
        var stored = Data.MainMissionCustomValues.GetValueOrDefault(mainMissionId) ?? [];
        if (stored.All(x => x.Key != name) && stored.Count >= MaxCustomValuesPerMain)
            return Retcode.RetMissionCustomValueNotValid;

        var record = new MissionCustomValue { CustomValue = value, BGDFHBAANLB = name };
        if (slot != null) record.Index = (uint)slot.Index;
        await ApplyCustomValues(mainMission, [record], slot != null);
        MarkDirty();
        return Retcode.RetSucc;
    }

    private const int MaxCustomValuesPerMain = 16;

    /// <summary>The main's stored custom values, as GetMainMissionCustomValueScRsp and the update reply carry them.</summary>
    public IReadOnlyList<MissionCustomValueRecord> GetMainMissionCustomValues(int mainMissionId)
    {
        return Data.MainMissionCustomValues.GetValueOrDefault(mainMissionId) ?? [];
    }

    /// <summary>
    ///     Stores reported custom values and accepts the main's CustomValue-gated subs they satisfy.
    ///     <paramref name="indexed" /> is false when the values carry no trustworthy slot index, so only the
    ///     name-addressed TakeParamStrList gates may accept.
    /// </summary>
    private async ValueTask ApplyCustomValues(MainMissionExcel mainMission, List<MissionCustomValue> values,
        bool indexed)
    {
        var mainMissionId = mainMission.MainMissionID;
        var sync = new MissionSync();
        await AcceptCustomValueGatedSubs(mainMission, values, indexed, sync);

        if (values.Count > 0)
        {
            UpsertCustomValues(mainMissionId, values);
            MissionSyncBuilder.AttachCustomValues(sync, mainMissionId, Data.MainMissionCustomValues[mainMissionId]);
        }

        RefreshSubMissionSync(sync);
        if (sync.MissionList.Count > 0 || sync.NLPKLNDCMOC.Count > 0)
            await Player.SendPacket(new PacketPlayerSyncScNotify(sync));
        // The subs above were accepted silently; evaluate Story Line transitions now that they are published.
        if (sync.MissionList.Count > 0 && Player.StoryLineManager != null)
            await Player.StoryLineManager.EvaluateTransitions();
    }

    /// <summary>
    ///     Accepts the main's CustomValue-gated subs that <paramref name="values" /> satisfy and merges
    ///     their accept records into <paramref name="sync" />. Shared by client reports and by the
    ///     SetCustomValue/AddCustomValue finish actions, which open the same gates.
    /// </summary>
    private async ValueTask AcceptCustomValueGatedSubs(MainMissionExcel mainMission,
        List<MissionCustomValue> values, bool indexed, MissionSync sync)
    {
        foreach (var mission in mainMission.MissionInfo?.SubMissionList ?? [])
            if (mission.TakeType == SubMissionTakeTypeEnum.CustomValue &&
                GetSubMissionStatus(mission.ID) == MissionPhaseEnum.None)
            {
                var accept = CustomValueStrGateSatisfied(mission, values);
                if (!accept && indexed)
                {
                    List<List<int>> list = [mission.TakeParamIntList ?? []];
                    if (mission.TakeParamIntList?.Count > 5)
                    {
                        // every 3 as group
                        var group = mission.TakeParamIntList.Count / 3;
                        list = [];
                        for (var i = 0; i < group; i++)
                        {
                            var customValue = mission.TakeParamIntList.GetRange(i * 3, 3);
                            list.Add(customValue);
                        }
                    }

                    foreach (var customValues in list)
                    {
                        var thisAccept = true;
                        var matched = 0;

                        // The groups are alternatives, so each one restarts at request index 0, and the
                        // index advances per config slot — not only on a match. Sharing one cursor across
                        // groups made the second group of a >5-entry list read request indices 3-5.
                        for (var index = 0; index < customValues.Count; index++)
                        {
                            var customValue = customValues[index];
                            if (customValue == 0 && index == 0) continue; // skip 0
                            var valueInst = values.Find(x => x.Index == index);
                            if (valueInst == null) continue; // a missing request entry does not fail the group
                            if (valueInst.CustomValue != customValue)
                            {
                                thisAccept = false;
                                break;
                            }

                            matched++;
                        }

                        // A group that matched nothing must not accept: `values` is raw client input, so a
                        // request carrying a single unrelated index would otherwise leave thisAccept true
                        // and open every CustomValue-gated sub of the client-chosen main mission.
                        if (thisAccept && matched > 0) accept = true; // accept if any group is satisfied
                    }
                }

                if (!accept) continue;
                MissionSyncBuilder.Merge(sync, await AcceptSubMission(mission.ID, false));
            }
    }

    /// <summary>
    ///     TakeParamStrList triples [name, value, prereqSub] are alternatives. A triple matches when the
    ///     request carries that name at that value and the prerequisite sub is finished.
    /// </summary>
    private bool CustomValueStrGateSatisfied(SubMissionInfo mission, List<MissionCustomValue> values)
    {
        var gates = mission.TakeParamStrList;
        for (var i = 0; i + 2 < gates.Count; i += 3)
        {
            if (!uint.TryParse(gates[i + 1], out var expected)) continue;
            var reported = values.Find(value => value.BGDFHBAANLB == gates[i]);
            if (reported == null || reported.CustomValue != expected) continue;
            if (uint.TryParse(gates[i + 2], out var prerequisite) && prerequisite != 0 &&
                GetSubMissionStatus((int)prerequisite) != MissionPhaseEnum.Finish)
                continue;
            return true;
        }

        return false;
    }

    private void UpsertCustomValues(int mainMissionId, List<MissionCustomValue> values)
    {
        if (!Data.MainMissionCustomValues.TryGetValue(mainMissionId, out var existing))
        {
            existing = [];
            Data.MainMissionCustomValues[mainMissionId] = existing;
        }

        GameData.MainMissionData.TryGetValue(mainMissionId, out var mainExcel);
        var declaredSlots = mainExcel?.MissionInfo?.MissionCustomValueList;

        foreach (var incoming in values)
        {
            var name = incoming.BGDFHBAANLB ?? "";
            // A slot the main declares has both an index and a name, and the client addresses it either
            // way (FinishTalkMission by index, UpdateMainMissionCustomValue by name). An index-only report
            // of a declared slot is stored under the declared name so the slot keeps a single record.
            if (name.Length == 0)
                name = declaredSlots?.Find(x => x.Index == (int)incoming.Index && !string.IsNullOrEmpty(x.Name))
                    ?.Name ?? "";
            // Outside declared slots Key and Index are two disjoint identity namespaces: undeclared named
            // records (including those set by finish actions) all carry Index 0 and must never be matched
            // by an index-only client value with the same Index.
            var index = existing.FindIndex(record =>
                name.Length > 0
                    ? string.Equals(record.Key, name, StringComparison.Ordinal)
                    : string.IsNullOrEmpty(record.Key) && record.Index == incoming.Index);
            var record = new MissionCustomValueRecord
            {
                Index = incoming.Index,
                CustomValue = incoming.CustomValue,
                Key = name
            };
            if (index >= 0) existing[index] = record;
            else existing.Add(record);
        }

        MarkDirty();
    }

    /// <summary>
    ///     Sets or increments a named custom value of the main mission that owns the finishing sub-mission.
    ///     Uses the same per-key upsert and sync path as client-reported custom values, and opens the
    ///     CustomValue-gated subs of a running main the same way a client report of that value does.
    /// </summary>
    public async ValueTask SetMainMissionCustomValue(int mainMissionId, string key, uint value, bool add)
    {
        if (!Enabled || mainMissionId <= 0 || string.IsNullOrEmpty(key)) return;

        // The client update path resolves the slot index from the declared name. Finish actions write the
        // same named records, so use the declared index as well; otherwise an authored value would reach the
        // client with index 0 while the main declares a real slot (for example LoadGroup_1 -> 1).
        GameData.MainMissionData.TryGetValue(mainMissionId, out var mainExcel);
        var declaredSlots = mainExcel?.MissionInfo?.MissionCustomValueList;
        var slot = declaredSlots?.Find(x => x.Name == key);
        var declaredIndex = slot != null && slot.Index >= 0 ? (uint)slot.Index : 0u;

        var records = Data.MainMissionCustomValues.GetOrAdd(mainMissionId, _ => new List<MissionCustomValueRecord>());
        var index = records.FindIndex(record => string.Equals(record.Key, key, StringComparison.Ordinal));
        // MaxCustomValuesPerMain bounds undeclared client input. Authored keys must still fit the slots the
        // main declares: some mains declare more than the generic limit and dropping those writes would
        // silently break their finish actions.
        var limit = Math.Max(MaxCustomValuesPerMain, declaredSlots?.Count ?? 0);
        if (index < 0 && records.Count >= limit) return;

        MissionCustomValueRecord written;
        if (index >= 0)
        {
            var record = records[index];
            // Widen before adding: uint + uint is unchecked and would wrap to 0, which can re-open
            // custom-value gates that test for small values. Saturate instead of wrapping.
            var summed = (ulong)record.CustomValue + value;
            written = new MissionCustomValueRecord
            {
                Index = slot != null ? declaredIndex : record.Index,
                Key = key,
                CustomValue = add ? (summed > uint.MaxValue ? uint.MaxValue : (uint)summed) : value
            };
            records[index] = written;
        }
        else
        {
            written = new MissionCustomValueRecord { Index = declaredIndex, Key = key, CustomValue = value };
            records.Add(written);
        }

        MarkDirty();

        var sync = new MissionSync();
        // A sub whose take condition waits for this value has no other trigger: the client does not report
        // a value the server authored. Gates see the stored result, so an add is tested after the sum. The
        // record is already written above, outside the client-report cap, and only gates are evaluated here.
        if (mainExcel != null && GetMainMissionStatus(mainMissionId) == MissionPhaseEnum.Accept)
        {
            var reported = new MissionCustomValue
            {
                Index = written.Index,
                CustomValue = written.CustomValue,
                BGDFHBAANLB = key
            };
            await AcceptCustomValueGatedSubs(mainExcel, [reported], slot != null, sync);
        }

        MissionSyncBuilder.AttachCustomValues(sync, mainMissionId, records);
        RefreshSubMissionSync(sync);
        await Player.SendPacket(new PacketPlayerSyncScNotify(sync));
        // Gated subs were accepted silently above; see ApplyCustomValues.
        if (sync.MissionList.Count > 0 && Player.StoryLineManager != null)
            await Player.StoryLineManager.EvaluateTransitions();
    }

    public async ValueTask AddMissionProgress(int missionId, int progress)
    {
        if (!Enabled || IsCompletedActivitySubMission(missionId)) return;

        Data.SubMissionProgressDict.TryGetValue(missionId, out var currentProgress);
        Data.SubMissionProgressDict[missionId] = currentProgress + progress;
        GameData.SubMissionInfoData.TryGetValue(missionId, out var subMission);
        if (subMission == null) return;

        if (currentProgress + progress >= (subMission.SubMissionInfo?.Progress ?? 1)) return;

        var sync = new MissionSync();
        sync.MissionList.Add(new Proto.Mission
        {
            Id = (uint)missionId,
            Progress = (uint)(currentProgress + progress)
        });

        await Player.SendPacket(new PacketPlayerSyncScNotify(sync));
    }

    public async ValueTask SetMissionProgress(int missionId, int progress, bool sendPacket = true)
    {
        if (!Enabled || IsCompletedActivitySubMission(missionId)) return;

        Data.SubMissionProgressDict[missionId] = progress;
        GameData.SubMissionInfoData.TryGetValue(missionId, out var subMission);
        if (subMission == null) return;

        if (progress >= (subMission.SubMissionInfo?.Progress ?? 1)) return;

        var sync = new MissionSync();
        sync.MissionList.Add(new Proto.Mission
        {
            Id = (uint)missionId,
            Progress = (uint)progress
        });

        if (sendPacket)
            await Player.SendPacket(new PacketPlayerSyncScNotify(sync));
    }

    #endregion

    #region Mission Status

    private bool IsCompletedActivitySubMission(int missionId) => Player.MechCraftManager?.IsCompletedSubMission(missionId) == true ||
        Player.B51RacingManager?.IsCompletedSubMission(missionId) == true;

    public MissionPhaseEnum GetMainMissionStatus(int missionId)
    {
        if (Player.B51RacingManager?.IsCompletedMainMission(missionId) == true) return MissionPhaseEnum.Finish;
        if (!Enabled) return MissionPhaseEnum.Finish;

        return Data.GetMainMissionStatus(missionId);
    }

    public MissionPhaseEnum GetSubMissionStatus(int missionId)
    {
        if (IsCompletedActivitySubMission(missionId)) return MissionPhaseEnum.Finish;
        if (!Enabled) return MissionPhaseEnum.Finish;

        return Data.GetSubMissionStatus(missionId);
    }

    public SubMissionInfo? GetSubMissionInfo(int missionId)
    {
        GameData.SubMissionInfoData.TryGetValue(missionId, out var subMission);
        if (subMission == null) return null;
        return subMission.SubMissionInfo;
    }

    public List<int> GetRunningSubMissionIdList()
    {
        if (!Enabled) return [];

        var list = new List<int>();
        list.AddRange(Data.RunningSubMissionIds.Where(id => !IsCompletedActivitySubMission(id)));
        return list;
    }

    public List<SubMissionInfo> GetRunningSubMissionList()
    {
        if (!Enabled) return [];

        var list = new List<SubMissionInfo>();
        var ids = new List<int>();
        ids.AddRange(Data.RunningSubMissionIds.Where(id => !IsCompletedActivitySubMission(id)));
        foreach (var id in ids)
        {
            GameData.SubMissionInfoData.TryGetValue(id, out var mission);
            if (mission != null && mission.SubMissionInfo != null) list.Add(mission.SubMissionInfo);
        }

        return list;
    }

    public int GetMissionProgress(int missionId)
    {
        GameData.SubMissionInfoData.TryGetValue(missionId, out var subMission);
        if (IsCompletedActivitySubMission(missionId)) return subMission?.SubMissionInfo?.Progress ?? 1;
        if (!Enabled) return subMission?.SubMissionInfo?.Progress ?? 0;

        Data.SubMissionProgressDict.TryGetValue(missionId, out var progress);
        return progress;
    }

    /// <summary>
    ///     Server-authoritative tracked-mission assignment: persist the new value and answer on the same
    ///     opcode a client track request uses, so a forced start/re-accept does not leave the navigator
    ///     on a stale mission until the client re-pulls mission data.
    /// </summary>
    /// <remarks>
    ///     Pushes even when the stored value already matches: a repeated start must re-assert the tracker
    ///     for a client that never applied an earlier push. Internal repair paths pass sendPacket: false
    ///     so they do not emit an unsolicited response during login.
    /// </remarks>
    public async ValueTask SetTrackingMainMissionId(int missionId, bool sendPacket = true)
    {
        var data = Data;
        var prev = data.TrackingMainMissionId;
        data.TrackingMainMissionId = missionId;
        MarkDirty();
        if (sendPacket)
            await Player.SendPacket(new PacketUpdateTrackMainMissionIdScRsp(prev, missionId));
    }

    /// <summary>
    ///     Resolves which main mission the navigator should track.
    ///     <paramref name="requested" /> is the client's explicit target; anything &lt;= 1 is the
    ///     "unset / auto-select" sentinel the client sends on login and right after a main completes.
    /// </summary>
    /// <remarks>
    ///     Order: explicit request → keep the current track while it is still running → follow the
    ///     just-finished track's NextTrackMainMission → lowest running Main-type mission.
    ///     The last two steps matter after a story beat closes: without them the auto-track lands on
    ///     a hidden Branch/Gap transition (e.g. 1000111, whose only sub has no finishable graph), the
    ///     client renders an empty objective list and the player has nothing to follow.
    ///     The whole order runs twice: once accepting only missions that actually have a running
    ///     sub-mission, then again without that filter. Tracking a running-but-empty main is the other
    ///     way to end up with a blank objective list, and it survives relogs because the stored track is
    ///     kept as long as its mission is merely "accepted".
    /// </remarks>
    public int ResolveTrackingMainMissionId(int requested)
    {
        if (requested > 1 && Player.B51RacingManager?.IsCompletedMainMission(requested) != true) return requested;

        var data = Data;
        var prev = data.TrackingMainMissionId;
        var running = data.RunningMainMissionIds.Where(x => x > 0 && Player.B51RacingManager?.IsCompletedMainMission(x) != true).OrderBy(x => x).ToList();

        for (var pass = 0; pass < 2; pass++)
        {
            var mustHaveWork = pass == 0;

            if (prev > 0 && data.RunningMainMissionIds.Contains(prev) &&
                Player.B51RacingManager?.IsCompletedMainMission(prev) != true &&
                (!mustHaveWork || HasRunningSubMission(prev)))
                return prev;

            if (prev > 0 &&
                GameData.MainMissionData.TryGetValue(prev, out var prevExcel) &&
                prevExcel.NextTrackMainMission > 0 &&
                data.RunningMainMissionIds.Contains(prevExcel.NextTrackMainMission) &&
                Player.B51RacingManager?.IsCompletedMainMission(prevExcel.NextTrackMainMission) != true &&
                (!mustHaveWork || HasRunningSubMission(prevExcel.NextTrackMainMission)))
                return prevExcel.NextTrackMainMission;

            foreach (var id in running)
            {
                // Type is Unknown when the resource cache predates the column — treat that as "no
                // information" and keep the old first-running-mission behaviour instead of skipping.
                if (!GameData.MainMissionData.TryGetValue(id, out var excel)) continue;
                if (excel.Type is not (MainMissionTypeEnum.Unknown or MainMissionTypeEnum.Main)) continue;
                if (mustHaveWork && !HasRunningSubMission(excel)) continue;
                return id;
            }
        }

        return running.FirstOrDefault();
    }

    public int GetTrackMissionAnchorSubMissionId(int mainMissionId)
    {
        if (!GameData.MainMissionData.TryGetValue(mainMissionId, out var mainMission)) return 0;

        var runningSubMissions = GetRunningSubMissionIdList().ToHashSet();
        foreach (var subMission in mainMission.MissionInfo.SubMissionList)
        {
            if (!runningSubMissions.Contains(subMission.ID)) continue;
            for (var i = (subMission.TakeParamIntList?.Count ?? 0) - 1; i >= 0; i--)
            {
                var prerequisite = subMission.TakeParamIntList![i];
                if (GetSubMissionStatus(prerequisite) == MissionPhaseEnum.Finish)
                    return prerequisite;
            }
        }

        var finished = mainMission.MissionInfo.SubMissionList
            .Where(x => GetSubMissionStatus(x.ID) == MissionPhaseEnum.Finish)
            .Select(x => x.ID)
            .LastOrDefault();
        if (finished != 0) return finished;
        if (GetMainMissionStatus(mainMissionId) == MissionPhaseEnum.Prepared)
            return PreparedAnchorSubMissionId(mainMissionId);
        return 0;
    }

    /// <summary>
    ///     Floor a main mission wants the player on: the first running sub that names one, otherwise the
    ///     tracked anchor sub. When the mission's own subs carry no floor (a transition row), the search
    ///     walks back along NextTrackMainMission to the mission that leads into it. 0 = unknown.
    /// </summary>
    public int GetMissionFloorId(int mainMissionId)
    {
        var visited = new HashSet<int>();
        while (mainMissionId > 0 && visited.Add(mainMissionId))
        {
            var floor = GetOwnFloorId(mainMissionId);
            if (floor != 0) return floor;

            mainMissionId = GameData.MainMissionData.Values
                .FirstOrDefault(x => x.NextTrackMainMission == mainMissionId)?.MainMissionID ?? 0;
        }

        return 0;
    }

    private int GetOwnFloorId(int mainMissionId)
    {
        if (!GameData.MainMissionData.TryGetValue(mainMissionId, out var mainMission)) return 0;

        foreach (var subId in GetRunningSubMissionIdList())
        {
            if (!GameData.SubMissionInfoData.TryGetValue(subId, out var sub)) continue;
            if (sub.MainMissionId != mainMissionId) continue;
            if (sub.SubMissionInfo is { LevelFloorID: > 0 } running) return running.LevelFloorID;
        }

        var anchorId = GetTrackMissionAnchorSubMissionId(mainMissionId);
        if (anchorId > 0 && GetSubMissionInfo(anchorId) is { LevelFloorID: > 0 } anchor) return anchor.LevelFloorID;

        // Nothing running yet (the mission was only just accepted): fall back to the first sub that
        // declares a floor at all, so /mission goto still lands somewhere sensible.
        return mainMission.MissionInfo.SubMissionList
            .Select(x => x.LevelFloorID)
            .FirstOrDefault(x => x > 0);
    }

    /// <summary>Map entrance to use when teleporting to a floor, preferring one with a start anchor.</summary>
    public static MapEntranceExcel? FindEntranceForFloor(int floorId)
    {
        if (floorId == 0) return null;

        var candidates = GameData.MapEntranceData.Values
            .Where(x => x.FloorID == floorId)
            .OrderBy(x => x.ID)
            .ToList();

        return candidates.FirstOrDefault(x => x.StartAnchorID > 0) ?? candidates.FirstOrDefault();
    }

    public async ValueTask EnsureRunningKillMonsterTargetsVisible()
    {
        var scene = Player.SceneInstance;
        if (scene?.EntityLoader == null) return;

        foreach (var mission in GetRunningSubMissionList())
        {
            await EnsureKillMonsterTargetVisible(mission, true);
        }
    }

    private async ValueTask SyncStartedKillMonsterSceneSnapshot(MissionSync sync)
    {
        var scene = Player.SceneInstance;
        if (scene?.EntityLoader == null) return;

        var shouldSyncScene = false;
        foreach (var missionSync in sync.MissionList)
        {
            if (missionSync.Status != MissionStatus.MissionDoing) continue;
            if (!GameData.SubMissionInfoData.TryGetValue((int)missionSync.Id, out var subMission)) continue;
            if (subMission.SubMissionInfo is not { } mission) continue;
            if (scene.HasClientSceneSnapshotGroup(mission.ParamInt1)) continue;

            shouldSyncScene = await EnsureKillMonsterTargetVisible(mission, false) || shouldSyncScene;
        }

        if (!shouldSyncScene) return;

        await Player.SendPacket(new PacketEnterSceneByServerScNotify(scene));
    }

    private async ValueTask<bool> EnsureKillMonsterTargetVisible(SubMissionInfo mission, bool sendRefresh)
    {
        var scene = Player.SceneInstance;
        if (scene?.EntityLoader == null) return false;
        if (mission.FinishType != MissionFinishTypeEnum.KillMonster) return false;
        if (mission.LevelFloorID != scene.FloorId) return false;

        var targetGroupId = mission.ParamInt1;
        var targetInstId = mission.ParamInt2;
        if (targetGroupId <= 0 || targetInstId <= 0) return false;

        var groupEntities = scene.Entities.Values
            .Where(x => x.GroupId == targetGroupId)
            .ToList();

        if (groupEntities.Count == 0)
        {
            groupEntities = await scene.EntityLoader.LoadGroup(targetGroupId, false) ?? [];
        }

        if (groupEntities.Count == 0) return false;

        var target = groupEntities
            .OfType<EntityMonster>()
            .FirstOrDefault(x => x.InstId == targetInstId);
        if (target is not { IsAlive: true }) return false;

        if (sendRefresh)
            await Player.SendPacket(scene.HasClientSceneSnapshotGroup(targetGroupId)
                ? new PacketSceneGroupRefreshScNotify(Player, groupEntities)
                : new PacketSceneGroupRefreshScNotify(scene, [targetGroupId]));

        return true;
    }

    private async ValueTask LoadRunningMissionGroupsForCurrentFloor()
    {
        var scene = Player.SceneInstance;
        if (scene?.EntityLoader == null) return;

        foreach (var mission in GetRunningSubMissionList())
        {
            if (mission.LevelFloorID != scene.FloorId) continue;
            foreach (var group in mission.GroupIDList ?? [])
                await scene.EntityLoader.LoadGroup(group);
        }
    }

    #endregion

    #region Handlers

    public async ValueTask OnBattleFinish(BattleInstance instance, PVEBattleResultCsReq req)
    {
        foreach (var mission in GetRunningSubMissionIdList())
        {
            var subMission = GetSubMissionInfo(mission);
            if (subMission != null && subMission.FinishType == MissionFinishTypeEnum.StageWin &&
                req.EndStatus == BattleEndStatus.BattleEndWin) // TODO: Move to handler
                if (req.StageId.ToString().StartsWith(subMission.ParamInt1.ToString()))
                {
                    await FinishSubMission(mission);
                    instance.EventId = 0;
                }
        }

        await HandleAllFinishType(instance);
    }

    public async ValueTask OnPlayerInteractWithProp()
    {
        foreach (var id in GetRunningSubMissionIdList())
            if (GetSubMissionInfo(id)?.FinishType == MissionFinishTypeEnum.PropState)
            {
                FinishTypeHandlers.TryGetValue(MissionFinishTypeEnum.PropState, out var handler);
                if (handler != null) await handler.HandleMissionFinishType(Player, GetSubMissionInfo(id)!, null);
            }
    }

    public async ValueTask OnPlayerChangeScene()
    {
        foreach (var id in GetRunningSubMissionIdList())
        {
            var info = GetSubMissionInfo(id);
            if (info == null) continue;

            if (info.LevelFloorID == Player.SceneInstance?.FloorId)
            {
                if (info.GroupIDList == null) continue;
                foreach (var group in info.GroupIDList)
                    await Player.SceneInstance.EntityLoader!.LoadGroup(group, false);
            }
        }

        await ApplyRunningMissionPropStates();
        await EnsureRunningFiveDimEntryPropsOpen();
    }

    /// <summary>
    ///     Opens the entry pipes of the FiveDim (LittleGame) groups that a running sub-mission of the current floor
    ///     points at. The level graphs that open them are missing from the client export. Observed on a 4.7.0 client
    ///     for 20571001 G134 / G135 (105470106, 105470206) and 20572001 G9 (105470618); only FiveDimFinish
    ///     sub-missions and FloorSavedValue sub-missions backed by an LG_ group property select a group, so an
    ///     ordinary GroupPropertyValue objective does not open props.
    /// </summary>
    public async ValueTask EnsureRunningFiveDimEntryPropsOpen()
    {
        if (!Enabled) return;
        var scene = Player.SceneInstance;
        if (scene == null) return;

        HashSet<int> targetGroupIds = [];
        foreach (var info in GetRunningSubMissionList())
        {
            if (info.LevelFloorID != 0 && info.LevelFloorID != scene.FloorId) continue;

            if (MissionHandlerGroupPropertyValue.IsFiveDimMission(info) && info.ParamInt1 > 0)
            {
                targetGroupIds.Add(info.ParamInt1);
            }
            else if (info.FinishType == MissionFinishTypeEnum.FloorSavedValue &&
                     !string.IsNullOrEmpty(info.ParamStr1) && scene.FloorInfo != null)
            {
                var targetNorm = Scene.SceneInstance.NormalizeFloorSavedValueKey(info.ParamStr1);
                foreach (var group in scene.FloorInfo.Groups.Values)
                {
                    if (group.GroupPropertyMap.Values.Any(p =>
                            Scene.SceneInstance.TryExtractNormalizedLittleGameKey(p.Name) == targetNorm))
                        targetGroupIds.Add(group.Id);
                }
            }
        }

        foreach (var groupId in targetGroupIds)
        {
            foreach (var prop in scene.GetEntitiesInGroup<EntityProp>(groupId))
            {
                var isEntryPipe = prop.PropInfo.PropID is 105005 or 105006 ||
                                  (prop.PropInfo.PropID == 105032 && prop.InstId == 300001 &&
                                   prop.State == PropStateEnum.Locked);
                if (!isEntryPipe) continue;
                if (prop.State is PropStateEnum.Closed or PropStateEnum.Locked)
                    await prop.SetState(PropStateEnum.Open);
            }
        }
    }

    public async ValueTask ApplyRunningRaidSceneTransfers()
    {
        if (!Enabled || Player.TaskManager?.LevelTask == null) return;

        foreach (var id in GetRunningSubMissionIdList())
        {
            if (!GameData.SubMissionInfoData.TryGetValue(id, out var subMission)) continue;
            var info = subMission.SubMissionInfo;
            if (info is not { FinishType: MissionFinishTypeEnum.EnterFloor, ParamInt2: > 0 }) continue;
            if (Player.Data.FloorId == info.ParamInt2) continue;

            var transferTask = subMission.SubMissionTaskInfo?.OnStartSequece
                .SelectMany(x => x.TaskList)
                .FirstOrDefault(x => x.Type == "RPG.GameCore.RaidSceneTransfer");
            if (transferTask == null) continue;

            await Player.TaskManager.LevelTask.RaidSceneTransfer(transferTask, subMission);
            break;
        }
    }

    /// <summary>
    ///     Re-applies the ChangePropState level task of every RUNNING sub on the current floor whose graph
    ///     carries the task - PropState subs (target in ParamInt1/ParamInt2) and story Talk subs whose graph
    ///     names the target itself (LevelTask.ResolveMissionPropTarget).
    /// </summary>
    /// <remarks>
    ///     The task normally runs once, from AcceptSubMission, against whatever scene happened to be
    ///     loaded at that moment. That leaves two ways for a mission to become impossible: the sub was
    ///     accepted while the player stood on another floor, so the loop matched no entity; or the player
    ///     relogged / teleported away and back, and the rebuilt scene restored the prop's configured
    ///     Locked state. Either way the console the objective depends on never becomes interactable, the
    ///     PropState gate never fires, the main mission never finishes, and its successor never enters the
    ///     player's mission list. Reconciling on every scene build closes both, and StepToClosedOrNext
    ///     makes the re-application a no-op once the prop is already where the mission wants it.
    /// </remarks>
    public async ValueTask ApplyRunningMissionPropStates()
    {
        if (!Enabled) return;

        var scene = Player.SceneInstance;
        if (scene == null) return;

        var levelTask = Player.TaskManager?.LevelTask;
        if (levelTask == null) return;

        foreach (var id in GetRunningSubMissionIdList())
        {
            if (!GameData.SubMissionInfoData.TryGetValue(id, out var subMission)) continue;
            var info = subMission.SubMissionInfo;
            if (info == null) continue;
            if (info.LevelFloorID != 0 && info.LevelFloorID != scene.FloorId) continue;
            if (!GraphRunsChangePropState(subMission)) continue;

            await levelTask.ApplyMissionPropState(subMission);
        }
    }

    // Only re-apply for subs whose own level graph actually carries the task, so a PropState sub that
    // never asked for a prop change is left alone.
    private static bool GraphRunsChangePropState(SubMissionData subMission)
    {
        var graph = subMission.SubMissionTaskInfo;
        if (graph == null) return false;

        return graph.OnInitSequece.SelectMany(x => x.TaskList)
            .Concat(graph.OnStartSequece.SelectMany(x => x.TaskList))
            .Any(x => x.Type.EndsWith("ChangePropState", StringComparison.Ordinal));
    }

    public void OnLoadScene(SceneInfo info)
    {
        info.SceneMissionInfo = BuildSceneMissionInfo(Player.SceneInstance?.FloorInfo,
            Player.SceneInstance?.FloorId ?? 0);
    }

    public MissionStatusBySceneInfo BuildSceneMissionInfo(FloorInfo? floorInfo, int floorId)
    {
        var missionInfo = new MissionStatusBySceneInfo();
        HashSet<int> targetSubIds = [];
        HashSet<int> mainIds = [];
        HashSet<int> subIds = [];

        // Client groups have no server entities. Their load/unload conditions are the mission IDs
        // the client needs for spawning and triggering them, even when those missions run on other floors.
        foreach (var group in floorInfo?.Groups.Values.Where(x => x.LoadSide == GroupLoadSideEnum.Client) ?? [])
        {
            targetSubIds.UnionWith(group.RelatedMissionId);
            foreach (var condition in group.LoadCondition.Conditions.Concat(group.UnloadCondition.Conditions)
                         .Concat(group.ForceUnloadCondition.Conditions))
                if (condition.Type == LevelGroupMissionTypeEnum.SubMission)
                    targetSubIds.Add(condition.ID);
                else
                    mainIds.Add(condition.ID);
        }

        void AddSubMissionStatus(SubMissionInfo subMission, int mainMissionId)
        {
            if (!subIds.Add(subMission.ID)) return;

            missionInfo.SubMissionStatusList.Add(new Proto.Mission
            {
                Id = (uint)subMission.ID,
                Status = GetSubMissionStatus(subMission.ID).ToProto(),
                Progress = (uint)GetMissionProgress(subMission.ID)
            });

            mainIds.Add(mainMissionId);
        }

        foreach (var mainMission in GameData.MainMissionData.Values)
        foreach (var subMission in mainMission.MissionInfo.SubMissionList)
            if (targetSubIds.Contains(subMission.ID))
                AddSubMissionStatus(subMission, mainMission.MainMissionID);

        // Official 4.6 floor 10001001 ships exactly this client-group-derived set (32 subs / 50 mains):
        // it does NOT enumerate every mission authored on the floor. The running story talk 100030103 is
        // absent from the entry snapshot and only reaches the client through the mission sync flow.
        foreach (var mainId in mainIds)
            if (GetMainMissionStatus(mainId) == MissionPhaseEnum.Finish)
                missionInfo.FinishedMainMissionIdList.Add((uint)mainId);
            else
                missionInfo.UnfinishedMainMissionIdList.Add((uint)mainId);

        foreach (var mainId in mainIds.Union(Data.RunningMainMissionIds))
            if (Data.MainMissionCustomValues.TryGetValue(mainId, out var records) && records.Count > 0)
                missionInfo.JLMGBADJBKN.Add(new MainMissionCustomValue
                {
                    MainMissionId = (uint)mainId,
                    CustomValueList = MissionSyncBuilder.BuildCustomValueList(records)
                });

        // Report activities on this floor as unfinished so map icons and entrance NPCs stay active.
        // This changes the scene snapshot, not mission state.
        if (floorId != 0)
            foreach (var pkg in GameData.ContentPackageConfigData.Values)
            {
                if (pkg.MainMissionIDList.Count == 0) continue;
                if (!pkg.TouchesFloor(floorId)) continue;

                foreach (var missionId in pkg.MainMissionIDList)
                {
                    var mid = (uint)missionId;
                    if (missionInfo.FinishedMainMissionIdList.Contains(mid)) continue;
                    if (missionInfo.UnfinishedMainMissionIdList.Contains(mid)) continue;

                    // Scene snapshots overwrite MainMissionData.IsFinish. Keep finishes already sent in
                    // GetMissionStatusScRsp so the activity button enters the activity instead of replaying a finished guide.
                    // Hold open only missions the client has not asked about.
                    if (_mainMissionsReportedFinished.Contains(missionId) &&
                        GetMainMissionStatus(missionId) == MissionPhaseEnum.Finish)
                    {
                        missionInfo.FinishedMainMissionIdList.Add(mid);
                        continue;
                    }

                    missionInfo.UnfinishedMainMissionIdList.Add(mid);
                }
            }

        AddStandingEntranceMissions(missionInfo, floorId, subIds);

        return missionInfo;
    }

    // Main missions this session's GetMissionStatusScRsp reported as finished. Not persisted: the client
    // asks again after every login.
    private readonly HashSet<int> _mainMissionsReportedFinished = [];

    public void NoteMainMissionsReportedFinished(IEnumerable<uint> mainMissionIds)
    {
        foreach (var id in mainMissionIds) _mainMissionsReportedFinished.Add((int)id);
    }

    #endregion
}

/// <summary>Outcome of <see cref="MissionManager.RepairStalledMainMissions" />.</summary>
public class MissionRepairReport
{
    /// <summary>Stalled mains that got a runnable sub-mission back.</summary>
    public List<int> Resumed { get; } = [];

    /// <summary>Stalled mains whose finish gate was already satisfied, so they were closed.</summary>
    public List<int> Closed { get; } = [];

    /// <summary>Accepted mains that are still empty: their graph is missing or their gate is unreachable.</summary>
    public List<int> Stalled { get; } = [];

    /// <summary>New tracked main mission, or 0 when tracking was cleared or left alone.</summary>
    public int RetrackedTo { get; set; }

    /// <summary>Set when the tracked id was changed to zero, which also requires persistence.</summary>
    public bool TrackingCleared { get; set; }

    public bool Changed => Resumed.Count > 0 || Closed.Count > 0 || RetrackedTo > 0 || TrackingCleared;
}
