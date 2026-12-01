using March7thHoney.Data;
using March7thHoney.Data.Excel;
using March7thHoney.Database;
using March7thHoney.Database.Quests;
using March7thHoney.Enums.Mission;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Server.Packet.Send.Lineup;
using March7thHoney.GameServer.Server.Packet.Send.StoryLine;
using March7thHoney.Kcp;
using March7thHoney.Proto;
using March7thHoney.Util;

namespace March7thHoney.GameServer.Game.Mission;

public class StoryLineManager(PlayerInstance player) : BasePlayerManager(player)
{
    private static readonly Logger Logger = new("StoryLine");

    // Mission completion can nest (FinishSubMission -> FinishMainMission -> AcceptSubMission ->
    // FinishSubMission via a finish type). A bounded convergence loop keeps every nested request
    // from cascading forever while still evaluating state changes made by the nested calls.
    private const int MaxTransitionPasses = 8;

    private bool _evaluating;
    private bool _evaluationPending;

    // While a mission completion or a bulk mission command is in progress, automatic evaluation is
    // held back so the configured finish actions (ChangeStoryLine) run first. The owner of the
    // deferral evaluates once after it ends.
    private int _deferDepth;

    // Set for the duration of a login-time evaluation: state is reconciled, but no packet is sent and
    // no scene is pushed, because the client pulls Story Line, lineup and scene state after login.
    private bool _silent;

    public StoryLineData StoryLineData { get; set; } =
        DatabaseHelper.Instance!.GetInstanceOrCreateNew<StoryLineData>(player.Uid);

    /// <summary>
    ///     Single entry point for automatic Story Line transitions. Every mission state mutation that can
    ///     satisfy a Story Line condition calls this once. Re-entrant calls only request another pass;
    ///     the outermost invocation performs all passes, so no transition is processed twice.
    /// </summary>
    /// <param name="sendPacket">False reconciles the state without notifying the client.</param>
    public async ValueTask EvaluateTransitions(bool sendPacket = true)
    {
        if (_evaluating || _deferDepth > 0)
        {
            _evaluationPending = true;
            return;
        }

        _evaluating = true;
        _silent = !sendPacket;
        try
        {
            for (var pass = 1; pass <= MaxTransitionPasses; pass++)
            {
                _evaluationPending = false;
                await EvaluateEnter();
                await EvaluateFinish();
                // Saved (non-current) lines are outside EvaluateFinish's reach. Reconcile them here so a
                // reaccept or an explicit switch cannot leave a completed line in the client's list.
                await EvaluateResidualLines();
                if (!_evaluationPending) return;
            }

            // The safety bound was reached while transitions were still being requested. Retain the
            // request for the next evaluation and make the condition observable instead of dropping it.
            _evaluationPending = true;
            Logger.Warn(
                $"transition evaluation reached the {MaxTransitionPasses}-pass limit " +
                $"with pending work for uid {Player.Uid}; cur={StoryLineData.CurStoryLineId}, " +
                $"running={StoryLineData.RunningStoryLines.Count}. Pending work is retained for the next evaluation.");
        }
        finally
        {
            _evaluating = false;
            _silent = false;
            // Deliberately do not clear _evaluationPending here: a retained request must survive so a
            // later evaluation can continue it. Normal completion leaves it false on the final pass.
        }
    }

    /// <summary>
    ///     Holds automatic evaluation back until the matching <see cref="EndDeferral" />. Explicit
    ///     transitions (a ChangeStoryLine finish action, a client switch) are not affected. The caller
    ///     runs <see cref="EvaluateTransitions" /> itself after ending the deferral, so a configured
    ///     action always precedes the evaluator and the evaluator only acts when no action did.
    /// </summary>
    public void BeginDeferral() => _deferDepth++;

    public void EndDeferral()
    {
        if (_deferDepth > 0) _deferDepth--;
    }

    /// <summary>Runs a batch of mission mutations and evaluates Story Line transitions once at the end.</summary>
    public async ValueTask RunDeferred(Func<ValueTask> batch)
    {
        BeginDeferral();
        try
        {
            await batch();
        }
        finally
        {
            EndDeferral();
        }

        await EvaluateTransitions();
    }

    private ValueTask Notify(BasePacket packet) => _silent ? ValueTask.CompletedTask : Player.SendPacket(packet);

    /// <summary>
    ///     Entry-only evaluation, kept for callers that deliberately scope the check. Production mission
    ///     flow uses <see cref="EvaluateTransitions" /> so entry and finish stay ordered together.
    /// </summary>
    public async ValueTask CheckIfEnterStoryLine() => await EvaluateEnter();

    private async ValueTask EvaluateEnter()
    {
        if (StoryLineData.CurStoryLineId != 0) return;

        // Deterministic: the config dump order is not stable, so order by the configured ID.
        foreach (var storyLine in GameData.StoryLineData.Values.OrderBy(x => x.StoryLineID))
        {
            // A record means the line was entered and not finished. Automatic evaluation must not
            // re-enter a line the player explicitly left; explicit re-entry goes through
            // EnterStoryLine/InitStoryLine and is intentionally unaffected by this guard.
            if (StoryLineData.RunningStoryLines.ContainsKey(storyLine.StoryLineID)) continue;
            if (StoryLineData.CompletedStoryLineIds.Contains(storyLine.StoryLineID)) continue;
            if (!IsConditionSatisfied(storyLine.BeginCondition)) continue;
            // A line whose end condition is already satisfied has been completed. Do not resurrect it
            // merely because its begin sub-mission is still (or again) in the required phase.
            if (IsConditionSatisfied(storyLine.EndCondition)) continue;
            await InitStoryLine(storyLine.StoryLineID);
            return;
        }
    }

    private async ValueTask EvaluateFinish()
    {
        if (StoryLineData.CurStoryLineId == 0) return;
        if (!GameData.StoryLineData.TryGetValue(StoryLineData.CurStoryLineId, out var storyExcel) ||
            storyExcel == null) return;
        if (!IsConditionSatisfied(storyExcel.EndCondition)) return;
        await FinishStoryLine();
        // Finishing clears CurStoryLineId and may satisfy another line's begin condition without any
        // nested mission call. Request one more pass so that line is evaluated in the same invocation.
        _evaluationPending = true;
    }

    /// <summary>
    ///     Reconciles saved Story Lines that are no longer current. <see cref="EvaluateFinish" /> only
    ///     inspects the active line, so a completed line left behind by an explicit switch or by a
    ///     reaccept would otherwise stay in RunningStoryLines forever. Presence of a record also marks
    ///     a deliberately left line, therefore only a satisfied EndCondition is treated as completion;
    ///     an unfinished record must stay re-enterable until its end condition is met. The current line
    ///     is deliberately excluded: a reaccept that resets its begin sub-missions leaves it active
    ///     while its EndCondition is unsatisfied. Whether it should instead be abandoned is not known,
    ///     so no destructive rule is applied.
    /// </summary>
    private async ValueTask EvaluateResidualLines()
    {
        if (StoryLineData.RunningStoryLines.Count == 0) return;

        var completed = StoryLineData.RunningStoryLines.Keys
            .Where(id => id != StoryLineData.CurStoryLineId && IsStoryLineCompleted(id))
            .ToList();
        if (completed.Count == 0) return;

        foreach (var id in completed) StoryLineData.RunningStoryLines.Remove(id);
        DatabaseHelper.MarkDirty(Player.Uid);
        // The client renders RunningStoryLines as its unfinished list; publish the removal.
        await Notify(new PacketStoryLineInfoScNotify(Player));
    }

    private bool IsStoryLineCompleted(int storyLineId)
    {
        if (!GameData.StoryLineData.TryGetValue(storyLineId, out var storyExcel) || storyExcel == null) return false;
        return IsConditionSatisfied(storyExcel.EndCondition);
    }

    /// <summary>
    ///     Evaluates one configured Story Line condition against the live mission state. Both condition
    ///     types declared by <see cref="StoryLineConditionTypeEnum" /> are supported; unsupported types
    ///     and zero parameters are rejected instead of matching an arbitrary sub-mission.
    /// </summary>
    private bool IsConditionSatisfied(StoryLineCondition? condition)
    {
        if (condition == null || condition.Param <= 0) return false;

        var status = Player.MissionManager!.GetSubMissionStatus(condition.Param);
        return condition.Type switch
        {
            // A sub-mission that was taken and has since finished is still taken. Treating only the
            // running phase as taken would make an end condition of this type unsatisfied again once
            // the sub finishes, and a long-finished line would be entered anew.
            StoryLineConditionTypeEnum.SubMissionTaken =>
                status is MissionPhaseEnum.Accept or MissionPhaseEnum.Finish,
            StoryLineConditionTypeEnum.FinishSubMission => status == MissionPhaseEnum.Finish,
            _ => false
        };
    }

    public async ValueTask InitStoryLine(int storyLineId, int entryId = 0, int anchorGroupId = 0, int anchorId = 0)
    {
        // An explicit ChangeStoryLine finish action and an automatic condition can target the same line
        // during one mission completion. Re-initializing would tear down the line that was just entered.
        if (StoryLineData.CurStoryLineId == storyLineId)
        {
            // A repeated call with no entrance is a duplicate and stays a no-op. A configured action
            // that supplies an entrance is a scene repositioning request: apply only that transition,
            // without re-running initialization, lineup setup, notifications or record creation.
            if (entryId > 0 && GameData.StoryLineData.ContainsKey(storyLineId))
            {
                await Player.EnterSceneByEntranceId(entryId, anchorGroupId, anchorId, !_silent);
                // The reposition is a real scene change for this line. Keep the saved baseline in sync,
                // otherwise switching away and back (or relogging) restores the pre-reposition location.
                if (StoryLineData.RunningStoryLines.TryGetValue(storyLineId, out var current))
                {
                    current.SavedEntryId = Player.Data.EntryId;
                    current.SavedFloorId = Player.Data.FloorId;
                    current.SavedPlaneId = Player.Data.PlaneId;
                    current.SavedPos = Player.Data.Pos!;
                    current.SavedRot = Player.Data.Rot!;
                    DatabaseHelper.MarkDirty(Player.Uid);
                }
            }
            return;
        }

        if (StoryLineData.CurStoryLineId != 0)
            await FinishStoryLine(entryId, anchorGroupId, anchorId, false);

        if (!GameData.StoryLineData.TryGetValue(storyLineId, out var storyExcel) || storyExcel == null) return;
        StoryLineData.RunningStoryLines.TryGetValue(storyLineId, out var lineInfo);

        StoryLineData.OldEntryId = Player.Data.EntryId;
        StoryLineData.OldFloorId = Player.Data.FloorId;
        StoryLineData.OldPlaneId = Player.Data.PlaneId;
        StoryLineData.OldPos = Player.Data.Pos!;
        StoryLineData.OldRot = Player.Data.Rot!;

        var avatarList = Player.LineupManager!.GetCurLineup()!.BaseAvatars!
            .Select(x => x.SpecialAvatarId > 0 ? x.SpecialAvatarId / 10 : x.BaseAvatarId).ToList();

        Player.LineupManager!.SetExtraLineup(ExtraLineupType.LineupHeliobus, avatarList);

        // Publish the running record and current id BEFORE the first await. Scene placement can finish
        // other sub-missions re-entrantly; they must observe a fully registered line, not a half-built one.
        var record = new StoryLineInfo
        {
            Lineup = Player.LineupManager!.GetCurLineup()!.BaseAvatars!,
            SavedEntryId = Player.Data.EntryId,
            SavedFloorId = Player.Data.FloorId,
            SavedPlaneId = Player.Data.PlaneId,
            SavedPos = Player.Data.Pos!,
            SavedRot = Player.Data.Rot!,
            StoryLineId = storyExcel.StoryLineID
        };
        StoryLineData.RunningStoryLines[storyExcel.StoryLineID] = record;
        StoryLineData.CurStoryLineId = storyExcel.StoryLineID;
        DatabaseHelper.MarkDirty(Player.Uid);

        await Notify(new PacketStoryLineInfoScNotify(Player));
        await Notify(new PacketSyncLineupNotify(Player.LineupManager!.GetCurLineup()!));

        if (entryId > 0)
        {
            await Player.EnterSceneByEntranceId(entryId, anchorGroupId, anchorId, !_silent);
        }
        else
        {
            if (lineInfo == null)
                await Player.EnterSceneByEntranceId(storyExcel.InitEntranceID, storyExcel.InitGroupID,
                    storyExcel.InitAnchorID, !_silent);
            else
                await Player.LoadScene(lineInfo.SavedPlaneId, lineInfo.SavedFloorId, lineInfo.SavedEntryId,
                    lineInfo.SavedPos, lineInfo.SavedRot, !_silent);
        }

        await Notify(
            new PacketChangeStoryLineFinishScNotify(storyExcel.StoryLineID, ChangeStoryLineAction.FinishAction));

        // The entrance may have changed the player's position and lineup; persist the restored values.
        record.Lineup = Player.LineupManager!.GetCurLineup()!.BaseAvatars!;
        record.SavedEntryId = Player.Data.EntryId;
        record.SavedFloorId = Player.Data.FloorId;
        record.SavedPlaneId = Player.Data.PlaneId;
        record.SavedPos = Player.Data.Pos!;
        record.SavedRot = Player.Data.Rot!;
        DatabaseHelper.MarkDirty(Player.Uid);
    }

    public async ValueTask EnterStoryLine(int storyLineId, bool tp = true)
    {
        if (StoryLineData.CurStoryLineId == storyLineId) return; // already in this story line

        if (storyLineId == 0) // leave story line
        {
            await LeaveStoryLine(tp);
            return;
        }

        StoryLineData.RunningStoryLines.TryGetValue(storyLineId, out var lineInfo);
        if (lineInfo == null)
        {
            // The id comes straight from the client's EnterSceneCsReq. Without a running record the
            // line may only be entered while its begin condition holds; otherwise any configured line
            // could be entered by a player who never reached it. Validate before mutating anything.
            if (!GameData.StoryLineData.TryGetValue(storyLineId, out var storyExcel) || storyExcel == null) return;
            if (!IsConditionSatisfied(storyExcel.BeginCondition)) return;

            // An account can be deep in a mission while CurStoryLineId is still 0 and RunningStoryLines
            // is empty (for example a save from before automatic evaluation existed). An explicit
            // switch must not silently fail for lack of a saved record. Materialize one from the live
            // position and lineup - the same baseline InitStoryLine records when its configured entrance
            // is absent. Unknown line ids are still rejected. Many rows do carry InitEntranceID, but the
            // entry_id == 0 switch path promises the story's saved position, and there is no evidence
            // that a first-entry teleport belongs here. Whether to override the live position with the
            // configured entrance is not known, so no relocation is invented.
            lineInfo = new StoryLineInfo
            {
                StoryLineId = storyExcel.StoryLineID,
                SavedEntryId = Player.Data.EntryId,
                SavedFloorId = Player.Data.FloorId,
                SavedPlaneId = Player.Data.PlaneId,
                SavedPos = Player.Data.Pos!,
                SavedRot = Player.Data.Rot!,
                Lineup = Player.LineupManager!.GetCurLineup()!.BaseAvatars!
            };
            StoryLineData.RunningStoryLines[storyLineId] = lineInfo;
            DatabaseHelper.MarkDirty(Player.Uid);
        }

        // An explicit client switch is a deliberate re-entry: it overrides the completion marker left by
        // a normal finish. Automatic evaluation must not do so, or a forced re-accept would resurrect the
        // line and teleport the player back to its initial entrance.
        StoryLineData.CompletedStoryLineIds.Remove(storyLineId);

        if (StoryLineData.CurStoryLineId == 0) // not in any story line
        {
            StoryLineData.OldEntryId = Player.Data.EntryId;
            StoryLineData.OldFloorId = Player.Data.FloorId;
            StoryLineData.OldPlaneId = Player.Data.PlaneId;
            StoryLineData.OldPos = Player.Data.Pos!;
            StoryLineData.OldRot = Player.Data.Rot!;
        }
        else // in another story line
        {
            await LeaveStoryLine(false);
        }

        Player.LineupManager!.SetExtraLineup(ExtraLineupType.LineupHeliobus,
            lineInfo.Lineup.Select(x => x.SpecialAvatarId > 0 ? x.SpecialAvatarId : x.BaseAvatarId).ToList());

        StoryLineData.CurStoryLineId = lineInfo.StoryLineId;
        DatabaseHelper.MarkDirty(Player.Uid);
        await Player.SendPacket(new PacketStoryLineInfoScNotify(Player));
        await Player.SendPacket(new PacketSyncLineupNotify(Player.LineupManager!.GetCurLineup()!));

        if (tp)
            await Player.LoadScene(lineInfo.SavedPlaneId, lineInfo.SavedFloorId, lineInfo.SavedEntryId,
                lineInfo.SavedPos, lineInfo.SavedRot, true);
        await Player.SendPacket(
            new PacketChangeStoryLineFinishScNotify(StoryLineData.CurStoryLineId, ChangeStoryLineAction.Client));
        DatabaseHelper.MarkDirty(Player.Uid);
    }

    public async ValueTask LeaveStoryLine(bool tp)
    {
        if (StoryLineData.CurStoryLineId == 0) return;

        GameData.StoryLineData.TryGetValue(StoryLineData.CurStoryLineId, out var storyExcel);
        if (storyExcel == null) return;

        var record = new StoryLineInfo
        {
            Lineup = Player.LineupManager!.GetCurLineup()!.BaseAvatars!,
            SavedEntryId = Player.Data.EntryId,
            SavedFloorId = Player.Data.FloorId,
            SavedPlaneId = Player.Data.PlaneId,
            SavedPos = Player.Data.Pos!,
            SavedRot = Player.Data.Rot!,
            StoryLineId = storyExcel.StoryLineID
        };

        // reset
        Player.LineupManager!.SetExtraLineup(ExtraLineupType.LineupNone, []);

        // save
        StoryLineData.RunningStoryLines[storyExcel.StoryLineID] = record;
        StoryLineData.CurStoryLineId = 0;
        DatabaseHelper.MarkDirty(Player.Uid);

        await Player.SendPacket(new PacketStoryLineInfoScNotify(Player));
        await Player.SendPacket(new PacketSyncLineupNotify(Player.LineupManager!.GetCurLineup()!));

        if (tp)
        {
            await Player.LoadScene(StoryLineData.OldPlaneId, StoryLineData.OldFloorId, StoryLineData.OldEntryId,
                StoryLineData.OldPos, StoryLineData.OldRot, true);

            StoryLineData.OldPlaneId = 0;
            StoryLineData.OldEntryId = 0;
            StoryLineData.OldFloorId = 0;
            StoryLineData.OldPos = new Position();
            StoryLineData.OldRot = new Position();
        }

        await Player.SendPacket(new PacketChangeStoryLineFinishScNotify(0, ChangeStoryLineAction.None));
        DatabaseHelper.MarkDirty(Player.Uid);
    }

    public async ValueTask CheckIfFinishStoryLine()
    {
        if (StoryLineData.CurStoryLineId == 0) return;
        GameData.StoryLineData.TryGetValue(StoryLineData.CurStoryLineId, out var storyExcel);
        if (storyExcel == null) return;

        if (IsConditionSatisfied(storyExcel.EndCondition))
            await FinishStoryLine();
    }

    public async ValueTask FinishStoryLine(int entryId = 0, int anchorGroupId = 0, int anchorId = 0, bool tp = true)
    {
        if (StoryLineData.CurStoryLineId == 0) return;

        GameData.StoryLineData.TryGetValue(StoryLineData.CurStoryLineId, out var storyExcel);
        if (storyExcel == null) return;
        Player.LineupManager!.SetExtraLineup(ExtraLineupType.LineupNone, []);
        var oldPlaneId = StoryLineData.OldPlaneId;
        var oldFloorId = StoryLineData.OldFloorId;
        var oldEntryId = StoryLineData.OldEntryId;
        var oldPos = StoryLineData.OldPos;
        var oldRot = StoryLineData.OldRot;

        // delete old & reset
        if (IsConditionSatisfied(storyExcel.EndCondition))
        {
            StoryLineData.CompletedStoryLineIds.Add(StoryLineData.CurStoryLineId);
            StoryLineData.RunningStoryLines.Remove(StoryLineData.CurStoryLineId);
        }
        else
            StoryLineData.RunningStoryLines[StoryLineData.CurStoryLineId] = new StoryLineInfo
            {
                Lineup = Player.LineupManager!.GetCurLineup()!.BaseAvatars!,
                SavedEntryId = Player.Data.EntryId,
                SavedFloorId = Player.Data.FloorId,
                SavedPlaneId = Player.Data.PlaneId,
                SavedPos = Player.Data.Pos!,
                SavedRot = Player.Data.Rot!,
                StoryLineId = StoryLineData.CurStoryLineId
            };
        StoryLineData.CurStoryLineId = 0;

        StoryLineData.OldPlaneId = 0;
        StoryLineData.OldEntryId = 0;
        StoryLineData.OldFloorId = 0;
        StoryLineData.OldPos = new Position();
        StoryLineData.OldRot = new Position();
        DatabaseHelper.MarkDirty(Player.Uid);

        await Notify(new PacketSyncLineupNotify(Player.LineupManager!.GetCurLineup()!));
        await Notify(new PacketStoryLineInfoScNotify(Player));
        await Notify(new PacketChangeStoryLineFinishScNotify(0, ChangeStoryLineAction.None));

        if (tp)
        {
            if (entryId > 0)
                await Player.EnterSceneByEntranceId(entryId, anchorGroupId, anchorId, !_silent);
            else
                await Player.LoadScene(oldPlaneId, oldFloorId, oldEntryId, oldPos, oldRot, !_silent);
        }
        DatabaseHelper.MarkDirty(Player.Uid);
    }

    public async ValueTask OnLogin()
    {
        // Re-evaluate on every login: a save can be written between a mission mutation and its
        // transition, and the guards make this a no-op when no condition changed. This runs before the
        // login response and before the saved scene is loaded, so it only reconciles state; the client
        // pulls the result afterwards. A resurrected challenge or a saved raid owns the extra lineup and
        // the saved location, so no transition is applied over one; the next mission change evaluates.
        var runActive = Player.ChallengeManager?.ChallengeInstance != null ||
                        Player.ChallengeTierceManager?.CurrentInstance != null ||
                        Player.RaidManager?.Data.CurRaidId is > 0;
        if (!runActive) await EvaluateTransitions(sendPacket: false);
        await Player.SendPacket(new PacketStoryLineInfoScNotify(Player));
    }
}
