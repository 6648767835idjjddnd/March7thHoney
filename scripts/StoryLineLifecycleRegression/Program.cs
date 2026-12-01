using System.Reflection;
using March7thHoney.Data;
using March7thHoney.Data.Config;
using March7thHoney.Data.Config.Scene;
using March7thHoney.Data.Excel;
using March7thHoney.Database;
using March7thHoney.Database.Player;
using March7thHoney.Database.Quests;
using March7thHoney.Enums.Mission;
using March7thHoney.GameServer.Game.Mission;
using March7thHoney.GameServer.Game.Mission.FinishType;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Server;
using March7thHoney.Proto;
using March7thHoney.Util;
using MissionInfo = March7thHoney.Data.Config.MissionInfo;

// Isolated Story Line lifecycle regression.
//
// No Resource.bin, no raw game data and no network are used: every mission graph and Story Line row is
// registered directly into GameData, and a temporary SQLite database backs the player instances. This
// exercises the production StoryLineManager / MissionManager code paths rather than reimplementing them.

var repository = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var scratch = Path.Combine(Path.GetTempPath(), "m7h-storyline-regression-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
Environment.CurrentDirectory = scratch;

var config = ConfigManager.Config;
config.Path.ConfigPath = scratch;
config.Path.LanguagePath = Path.Combine(repository, "Config/Languages");
config.Path.ResourcePath = Path.Combine(scratch, "no-raw-resource-json");
config.Path.DatabasePath = scratch;
config.Path.LogPath = Path.Combine(scratch, "Logs");
config.Database.DatabaseType = "sqlite";
config.Database.DatabaseName = "regression.db";
config.HttpServer.UseSSL = false;
config.GameServer.UsePacketEncryption = false;
config.ServerOption.EnableMission = false; // acceptance is driven explicitly by the tests
config.ServerOption.WelcomeMail.Enabled = false;
config.MuipServer.AdminKey = "local-storyline-regression-only";
new DatabaseHelper().Initialize(startSaveThread: false);
ServerUtils.InitializeHandlers();

// PlayerInstance.WireManagers validates a few activity catalogs. Seed the minimum coherent fixture so
// the Story Line managers can be created without the git-ignored Resource.bin; none of this data is
// used by the transitions under test.
static void SeedActivityCatalogs()
{
    var b = GameData.B51RacingData;
    b.Cycles[1] = new B51RacingCycleExcel { ID = 1 };
    b.Cars[1] = new B51RacingCarExcel { ID = 1, Type = "Player", PartIDList = [1, 2, 3] };
    b.ChallengeCars[1] = new B51RacingChallengeCarExcel { ID = 1, PartIDList = [1, 2, 3] };
    b.Parts[1] = new B51RacingPartExcel { ID = 1, Type = B51RacingPartType.Head };
    b.Parts[2] = new B51RacingPartExcel { ID = 2, Type = B51RacingPartType.Engine };
    b.Parts[3] = new B51RacingPartExcel { ID = 3, Type = B51RacingPartType.RearWing };
    b.Drivers[1] = new B51RacingDriverExcel { ID = 1 };
    b.Paints[1] = new B51RacingLiveryExcel { ID = 1 };
    b.Matches[1] = new B51RacingMatchExcel { ID = 1, TrackIDList = [1] };
    b.Tracks[1] = new B51RacingTrackExcel { ID = 1, LittleGameConfig = "{}", TotalLap = 1 };
    b.RaidID = 1;
    b.UnlockSubMissionID = 1;
    b.MaxCarNumber = 1;
    b.ChallengeMatchIDs.Add(1);
    b.ChallengeDriverIDs.Add(1);
}
SeedActivityCatalogs();

var failures = new List<string>();
var checks = 0;
void Check(string name, bool pass)
{
    checks++;
    Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {name}");
    if (!pass) failures.Add(name);
}

// DatabaseHelper keeps the dirty set private; read it so transition persistence can be asserted directly.
bool IsDirty(int uid) => ProbeFinishTypeHandler.WasDirty(uid);

void ClearWorld()
{
    GameData.StoryLineData.Clear();
    GameData.MainMissionData.Clear();
    GameData.SubMissionInfoData.Clear();
}

async Task<PlayerInstance> NewPlayer(int uid)
{
    var player = new PlayerInstance(new PlayerData { Uid = uid, Name = $"SL{uid}" }) { Uid = uid };
    await player.InitializeAsync();
    player.MissionManager!.Data.EnableMissionOverride = true;
    player.StoryLineManager!.StoryLineData.CurStoryLineId = 0;
    player.StoryLineManager.StoryLineData.RunningStoryLines.Clear();
    player.StoryLineManager.StoryLineData.OldPos = new Position();
    player.StoryLineManager.StoryLineData.OldRot = new Position();
    return player;
}

static void SetMissionInfo(MainMissionExcel main, MissionInfo info, int[] subIds)
{
    typeof(MainMissionExcel).GetProperty(nameof(MainMissionExcel.MissionInfo))!.SetValue(main, info);
    main.SubMissionIds = [.. subIds];
}

StoryLineExcel RegisterLine(int lineId, int beginSub, StoryLineConditionTypeEnum beginType,
    int endSub, StoryLineConditionTypeEnum endType)
{
    var line = new StoryLineExcel
    {
        StoryLineID = lineId,
        BeginCondition = new StoryLineCondition { Type = beginType, Param = beginSub },
        EndCondition = new StoryLineCondition { Type = endType, Param = endSub },
        InitEntranceID = 0,
        InitGroupID = 0,
        InitAnchorID = 0
    };
    GameData.StoryLineData[lineId] = line;
    return line;
}

void RegisterMain(int mainId, int[] subIds, bool changeStoryLineOnFirstSub = false, int lineId = 0)
{
    var info = new MissionInfo { MainMissionID = mainId };
    info.StartSubMissionList.AddRange(subIds);
    info.FinishSubMissionList.AddRange(subIds);
    info.SubMissionList.AddRange(subIds.Select(id => new SubMissionInfo
    {
        ID = id,
        MainMissionID = mainId,
        FinishType = MissionFinishTypeEnum.Talk,
        Progress = 1,
        FinishActionList = changeStoryLineOnFirstSub && id == subIds[0]
            ? [new FinishActionInfo
            {
                FinishActionType = FinishActionTypeEnum.ChangeStoryLine,
                FinishActionPara = [lineId, 0, 0, 0]
            }]
            : []
    }));
    foreach (var sub in info.SubMissionList)
        GameData.SubMissionInfoData[sub.ID] = new SubMissionData(sub.ID)
        {
            MainMissionId = mainId,
            SubMissionInfo = sub,
            MainMissionInfo = info
        };
    var main = new MainMissionExcel { MainMissionID = mainId };
    SetMissionInfo(main, info, subIds);
    GameData.MainMissionData[mainId] = main;
}

void RegisterSyntheticEntrance(int entryId, int planeId, int floorId)
{
    GameData.MazePlaneData[planeId] = new MazePlaneExcel { PlaneID = planeId, StartFloorID = floorId };
    GameData.MapEntranceData[entryId] = new MapEntranceExcel
    {
        ID = entryId,
        PlaneID = planeId,
        FloorID = floorId,
        StartGroupID = 1,
        StartAnchorID = 1
    };
    var floor = new FloorInfo
    {
        FloorID = floorId,
        StartGroupID = 1,
        StartAnchorID = 1
    };
    floor.Groups[1] = new GroupInfo { Id = 1, AnchorList = [new AnchorInfo { ID = 1 }] };
    GameData.FloorInfoData[$"P{planeId}_F{floorId}"] = floor;
}

int uidSeed = 900000;
async Task<(PlayerInstance Player, int Line, int Begin, int End)> Fixture(
    StoryLineConditionTypeEnum beginType = StoryLineConditionTypeEnum.SubMissionTaken,
    StoryLineConditionTypeEnum endType = StoryLineConditionTypeEnum.FinishSubMission,
    bool explicitChangeStoryLine = false)
{
    ClearWorld();
    var uid = ++uidSeed;
    var line = 990001 + uid;
    var main = 990101 + uid;
    var begin = 990201 + uid;
    var end = 990301 + uid;
    RegisterLine(line, begin, beginType, end, endType);
    RegisterMain(main, [begin, end], explicitChangeStoryLine, line);
    var player = await NewPlayer(uid);
    player.MissionManager!.Data.SetMainMissionStatus(main, MissionPhaseEnum.Accept);
    return (player, line, begin, end);
}

// 1. BeginCondition unmet -> no entry.
{
    var (p, line, _, _) = await Fixture();
    await p.StoryLineManager!.EvaluateTransitions();
    Check("BeginCondition unmet does not initialize", p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        !p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
}

// 2. SubMissionTaken satisfied on acceptance (the 1043673 case).
{
    var (p, line, begin, _) = await Fixture();
    await p.MissionManager!.AcceptSubMission(begin, sendPacket: true);
    Check("SubMissionTaken satisfied on acceptance",
        p.MissionManager.Data.GetSubMissionStatus(begin) == MissionPhaseEnum.Accept &&
        p.StoryLineManager!.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
}

// 3. FinishSubMission begin condition satisfied on completion.
{
    var (p, line, begin, _) = await Fixture(beginType: StoryLineConditionTypeEnum.FinishSubMission);
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.MissionManager.FinishSubMission(begin);
    Check("FinishSubMission begin condition satisfied on completion",
        p.StoryLineManager!.StoryLineData.CurStoryLineId == line);
}

// 4. Zero begin parameter never initializes an arbitrary line.
{
    var (p, line, _, _) = await Fixture();
    p.StoryLineManager!.StoryLineData.CurStoryLineId = 0;
    GameData.StoryLineData[line].BeginCondition.Param = 0;
    await p.StoryLineManager.EvaluateTransitions();
    Check("zero BeginCondition.Param does not initialize", p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 0);
}

// 5. Explicit ChangeStoryLine finish action initializes the line.
{
    var (p, line, begin, _) = await Fixture(explicitChangeStoryLine: true);
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.MissionManager.FinishSubMission(begin);
    Check("explicit ChangeStoryLine initializes", p.StoryLineManager!.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
}

// 6. Automatic entry followed by explicit ChangeStoryLine must not re-enter.
{
    var (p, line, begin, _) = await Fixture(explicitChangeStoryLine: true);
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    var firstRecord = p.StoryLineManager.StoryLineData.RunningStoryLines[line];
    await p.MissionManager.FinishSubMission(begin);
    Check("automatic entry is not duplicated by explicit ChangeStoryLine",
        p.StoryLineManager.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 1 &&
        ReferenceEquals(firstRecord, p.StoryLineManager.StoryLineData.RunningStoryLines[line]));
}

// 7. Repeated evaluation does not duplicate transitions.
{
    var (p, line, begin, _) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    await p.StoryLineManager.EvaluateTransitions();
    await p.StoryLineManager.EvaluateTransitions();
    Check("repeated evaluation is idempotent", p.StoryLineManager.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 1);
}

// 8. EndCondition satisfied -> completion removes the record.
{
    var (p, line, begin, end) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    p.MissionManager.Data.SetSubMissionStatus(end, MissionPhaseEnum.Finish);
    await p.StoryLineManager.EvaluateTransitions();
    Check("EndCondition satisfied completes the line", p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        !p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
}

// 9. Zero end parameter does not complete an arbitrary line.
{
    var (p, line, begin, _) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    GameData.StoryLineData[line].EndCondition.Param = 0;
    await p.StoryLineManager.EvaluateTransitions();
    Check("zero EndCondition.Param does not complete", p.StoryLineManager.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
}

// 10. Finish side effects happen once and repeated checks are inert.
{
    var (p, line, begin, end) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    p.MissionManager.Data.SetSubMissionStatus(end, MissionPhaseEnum.Finish);
    await p.StoryLineManager.EvaluateTransitions();
    var oldCleared = p.StoryLineManager.StoryLineData.OldEntryId == 0 &&
                     p.StoryLineManager.StoryLineData.OldFloorId == 0 &&
                     p.StoryLineManager.StoryLineData.OldPlaneId == 0;
    await p.StoryLineManager.EvaluateTransitions();
    Check("finish side effects execute once", oldCleared && p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 0);
}

// 11. A previously left line is not re-entered automatically; explicit re-entry still works.
{
    var (p, line, begin, _) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    await p.StoryLineManager!.LeaveStoryLine(false);
    // LeaveStoryLine writes a fresh StoryLineInfo with the current position; capture that saved object.
    var savedRecord = p.StoryLineManager.StoryLineData.RunningStoryLines[line];
    Check("left line keeps a saved record", p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
    await p.StoryLineManager.EvaluateTransitions();
    Check("automatic evaluation does not re-enter a line the client left",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 1 &&
        ReferenceEquals(savedRecord, p.StoryLineManager.StoryLineData.RunningStoryLines[line]));
    await p.StoryLineManager.EnterStoryLine(line, false);
    Check("explicit re-entry restores the saved line",
        p.StoryLineManager.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 1 &&
        ReferenceEquals(savedRecord, p.StoryLineManager.StoryLineData.RunningStoryLines[line]));
    await p.StoryLineManager.EvaluateTransitions();
    Check("explicit re-entry is not duplicated by automatic evaluation",
        p.StoryLineManager.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 1 &&
        ReferenceEquals(savedRecord, p.StoryLineManager.StoryLineData.RunningStoryLines[line]));
}

// 12. Nested FinishSubMission -> FinishMainMission processing evaluates once. The begin condition here
//     is a finished sub, so it becomes satisfied exactly as the main closes inside FinishSubMission.
{
    var (p, line, begin, _) = await Fixture(beginType: StoryLineConditionTypeEnum.FinishSubMission);
    var mainId = GameData.MainMissionData.Keys.Single();
    GameData.MainMissionData[mainId].MissionInfo.FinishSubMissionList.Clear();
    GameData.MainMissionData[mainId].MissionInfo.FinishSubMissionList.Add(begin);
    GameData.MainMissionData[mainId].SubMissionIds = [begin];
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.MissionManager.FinishSubMission(begin);
    Check("nested mission completion does not duplicate entry",
        p.StoryLineManager!.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 1);
}

// 13. Direct FinishMainMission (the /mission finishmain bypass case). Force-finished subs satisfy a
//     FinishSubMission begin condition.
{
    var (p, line, begin, _) = await Fixture(beginType: StoryLineConditionTypeEnum.FinishSubMission);
    var mainId = GameData.MainMissionData.Keys.Single();
    // The real end-condition sub belongs to a different main, so force-completing this main must not
    // satisfy the line's end condition.
    GameData.MainMissionData[mainId].SubMissionIds = [begin];
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.MissionManager.FinishMainMission(mainId);
    Check("direct FinishMainMission evaluates Story Line transitions",
        p.StoryLineManager!.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
}

// 14. Missions with no Story Line configuration are unaffected.
{
    ClearWorld();
    var uid = ++uidSeed;
    var main = 990401 + uid;
    var sub = 990501 + uid;
    RegisterMain(main, [sub]);
    var p = await NewPlayer(uid);
    p.MissionManager!.Data.SetMainMissionStatus(main, MissionPhaseEnum.Accept);
    await p.MissionManager.AcceptSubMission(sub, sendPacket: false);
    await p.MissionManager.FinishSubMission(sub);
    Check("missions without Story Line configuration are unaffected",
        p.StoryLineManager!.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 0 &&
        p.MissionManager.Data.GetSubMissionStatus(sub) == MissionPhaseEnum.Finish);
}

// 15. Multiple matching Story Lines resolve deterministically by ID.
{
    ClearWorld();
    var uid = ++uidSeed;
    var low = 990601;
    var high = 990602;
    var begin = 990701 + uid;
    var endLow = 990801 + uid;
    var endHigh = 990802 + uid;
    var main = 990901 + uid;
    RegisterLine(low, begin, StoryLineConditionTypeEnum.SubMissionTaken, endLow, StoryLineConditionTypeEnum.FinishSubMission);
    RegisterLine(high, begin, StoryLineConditionTypeEnum.SubMissionTaken, endHigh, StoryLineConditionTypeEnum.FinishSubMission);
    RegisterMain(main, [begin, endLow]);
    var p = await NewPlayer(uid);
    p.MissionManager!.Data.SetMainMissionStatus(main, MissionPhaseEnum.Accept);
    p.MissionManager.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    var first = p.StoryLineManager.StoryLineData.CurStoryLineId;
    p.MissionManager.Data.SetSubMissionStatus(endLow, MissionPhaseEnum.Finish);
    await p.StoryLineManager.EvaluateTransitions();
    await p.StoryLineManager.EvaluateTransitions();
    Check("multiple matching lines resolve deterministically",
        first == low && p.StoryLineManager.StoryLineData.CurStoryLineId == high);
}

// 16. A line with no prior record is still eligible for first automatic initialization.
{
    var (p, line, begin, _) = await Fixture();
    Check("never-initialized line has no running record",
        !p.StoryLineManager!.StoryLineData.RunningStoryLines.ContainsKey(line));
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager.EvaluateTransitions();
    Check("never-initialized line enters automatically", p.StoryLineManager.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
}

// 17. Finishing one line makes another eligible within the same evaluation.
{
    ClearWorld();
    var uid = ++uidSeed;
    var low = 990621;
    var high = 990622;
    var beginLow = 990721 + uid;
    var endLow = 990821 + uid;
    var beginHigh = 990722 + uid;
    var endHigh = 990822 + uid;
    RegisterLine(low, beginLow, StoryLineConditionTypeEnum.SubMissionTaken, endLow,
        StoryLineConditionTypeEnum.FinishSubMission);
    RegisterLine(high, beginHigh, StoryLineConditionTypeEnum.SubMissionTaken, endHigh,
        StoryLineConditionTypeEnum.FinishSubMission);
    RegisterMain(990921 + uid, [beginLow, endLow]);
    RegisterMain(990922 + uid, [beginHigh, endHigh]);
    var p = await NewPlayer(uid);
    p.MissionManager!.Data.SetSubMissionStatus(beginLow, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    Check("first line is active before its end condition", p.StoryLineManager.StoryLineData.CurStoryLineId == low);
    p.MissionManager.Data.SetSubMissionStatus(beginHigh, MissionPhaseEnum.Accept);
    p.MissionManager.Data.SetSubMissionStatus(endLow, MissionPhaseEnum.Finish);
    await p.StoryLineManager.EvaluateTransitions();
    Check("finishing a line evaluates the next eligible line in the same call",
        p.StoryLineManager.StoryLineData.CurStoryLineId == high &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(high) &&
        !p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(low));
}

// 18. Re-entrant calls only request another pass and do not mutate state.
{
    var (p, line, begin, _) = await Fixture();
    var manager = p.StoryLineManager!;
    var type = typeof(March7thHoney.GameServer.Game.Mission.StoryLineManager);
    var evaluating = type.GetField("_evaluating", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
    var pending = type.GetField("_evaluationPending", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    evaluating.SetValue(manager, true);
    pending.SetValue(manager, false);
    await manager.EvaluateTransitions();
    Check("re-entrant evaluation defers without mutating state",
        manager.StoryLineData.CurStoryLineId == 0 &&
        manager.StoryLineData.RunningStoryLines.Count == 0 &&
        (bool)pending.GetValue(manager)!);
    evaluating.SetValue(manager, false);
    await manager.EvaluateTransitions();
    Check("retained pending work completes on a later evaluation",
        manager.StoryLineData.CurStoryLineId == line &&
        !(bool)pending.GetValue(manager)!);
}

// 19. Same-ID call with default parameters is a pure no-op.
{
    var (p, line, begin, _) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    var record = p.StoryLineManager.StoryLineData.RunningStoryLines[line];
    var oldCur = p.StoryLineManager.StoryLineData.CurStoryLineId;
    await p.StoryLineManager!.InitStoryLine(line, 0, 0, 0);
    Check("same-ID default call does not reinitialize",
        p.StoryLineManager.StoryLineData.CurStoryLineId == oldCur &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 1 &&
        ReferenceEquals(record, p.StoryLineManager.StoryLineData.RunningStoryLines[line]));
}

// 20. Same-ID call with an entrance repositions without reinitializing.
{
    var (p, line, begin, _) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    var record = p.StoryLineManager.StoryLineData.RunningStoryLines[line];
    const int entrance = 998001;
    const int plane = 998;
    const int floor = 998001;
    RegisterSyntheticEntrance(entrance, plane, floor);
    await p.StoryLineManager!.InitStoryLine(line, entrance, 1, 1);
    Check("same-ID entrance call repositions the player",
        p.Data.EntryId == entrance && p.Data.PlaneId == plane && p.Data.FloorId == floor);
    Check("same-ID entrance call does not duplicate initialization",
        p.StoryLineManager.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 1 &&
        ReferenceEquals(record, p.StoryLineManager.StoryLineData.RunningStoryLines[line]));
}

// 28. An explicit switch must work on an account with no saved storyline state.
{
    var (p, line, begin, _) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    var entryBefore = p.Data.EntryId;
    var planeBefore = p.Data.PlaneId;
    var floorBefore = p.Data.FloorId;
    Check("fixture has no storyline state",
        p.StoryLineManager!.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 0);
    await p.StoryLineManager.EnterStoryLine(line, false);
    var hasRecord = p.StoryLineManager.StoryLineData.RunningStoryLines.TryGetValue(line, out var record);
    Check("explicit switch materializes a record when none is saved",
        p.StoryLineManager.StoryLineData.CurStoryLineId == line && hasRecord && record!.StoryLineId == line &&
        record.SavedEntryId == entryBefore && record.SavedPlaneId == planeBefore && record.SavedFloorId == floorBefore);
    await p.StoryLineManager.EvaluateTransitions();
    Check("materialized record is not duplicated by evaluation",
        p.StoryLineManager.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 1 &&
        ReferenceEquals(record, p.StoryLineManager.StoryLineData.RunningStoryLines[line]));
}

// 29. An unknown line id stays rejected even when no record exists.
{
    var (p, _, _, _) = await Fixture();
    await p.StoryLineManager!.EnterStoryLine(997654321, false);
    Check("unknown line id cannot create a saved record",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 0);
}

// 30. The client's EnterScene switch path (entry_id = 0, game_story_line_id) reaches the same fix.
{
    var (p, line, begin, _) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.TryEnterScene(0, 0, false, line);
    Check("EnterScene switch works without a saved record",
        p.StoryLineManager!.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
}

// 31. Completed non-current lines are reconciled; unfinished ones remain re-enterable.
{
    ClearWorld();
    var uid = ++uidSeed;
    var active = 992001 + uid;
    var residual = 992002 + uid;
    var beginActive = 992101 + uid;
    var endActive = 992201 + uid;
    var beginResidual = 992102 + uid;
    var endResidual = 992202 + uid;
    RegisterLine(active, beginActive, StoryLineConditionTypeEnum.SubMissionTaken, endActive,
        StoryLineConditionTypeEnum.FinishSubMission);
    RegisterLine(residual, beginResidual, StoryLineConditionTypeEnum.SubMissionTaken, endResidual,
        StoryLineConditionTypeEnum.FinishSubMission);
    RegisterMain(992301 + uid, [beginActive, endActive]);
    RegisterMain(992302 + uid, [beginResidual, endResidual]);
    var p = await NewPlayer(uid);
    p.MissionManager!.Data.SetSubMissionStatus(beginResidual, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    Check("residual fixture starts the second line", p.StoryLineManager.StoryLineData.CurStoryLineId == residual);
    p.MissionManager.Data.SetSubMissionStatus(beginActive, MissionPhaseEnum.Accept);
    await p.StoryLineManager.InitStoryLine(active);
    Check("explicit switch keeps the unfinished line saved",
        p.StoryLineManager.StoryLineData.CurStoryLineId == active &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(residual) &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(active));
    await p.StoryLineManager.EvaluateTransitions();
    Check("unfinished residual line is not removed",
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(residual));
    p.MissionManager.Data.SetSubMissionStatus(endResidual, MissionPhaseEnum.Finish);
    await p.StoryLineManager.EvaluateTransitions();
    Check("completed non-current line is reconciled",
        p.StoryLineManager.StoryLineData.CurStoryLineId == active &&
        !p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(residual) &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(active));
    await p.StoryLineManager.EvaluateTransitions();
    Check("residual reconciliation is idempotent",
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 1 &&
        p.StoryLineManager.StoryLineData.CurStoryLineId == active);
}

// 32. Reaccept reaches the evaluator through AcceptSubMission and reconciles the line.
{
    var (p, line, begin, _) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    var mainId = GameData.MainMissionData.Keys.Single();
    await p.MissionManager.ReAcceptMainMission(mainId);
    Check("reaccept reconciles the active line through the evaluator",
        p.StoryLineManager!.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
}

// 33. Most dataset rows carry a configured entrance, but only first automatic initialization consumes
//     it. An explicit switch with no saved record keeps the player where they are.
{
    var (p, line, begin, _) = await Fixture();
    const int entrance = 998101;
    const int plane = 998;
    const int floor = 998101;
    GameData.StoryLineData[line].InitEntranceID = entrance;
    GameData.StoryLineData[line].InitGroupID = 1;
    GameData.StoryLineData[line].InitAnchorID = 1;
    RegisterSyntheticEntrance(entrance, plane, floor);
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    var firstRecord = p.StoryLineManager.StoryLineData.RunningStoryLines[line];
    Check("first automatic entry uses the configured entrance",
        p.Data.EntryId == entrance && p.Data.PlaneId == plane && firstRecord.SavedEntryId == entrance);

    // A fresh account: the same configured line has no record, so the explicit switch materializes one.
    var (p2, line2, begin2, _) = await Fixture();
    const int entrance2 = 998102;
    const int plane2 = 998;
    const int floor2 = 998102;
    GameData.StoryLineData[line2].InitEntranceID = entrance2;
    GameData.StoryLineData[line2].InitGroupID = 1;
    GameData.StoryLineData[line2].InitAnchorID = 1;
    RegisterSyntheticEntrance(entrance2, plane2, floor2);
    p2.MissionManager!.Data.SetSubMissionStatus(begin2, MissionPhaseEnum.Accept);
    var entryBefore = p2.Data.EntryId;
    var planeBefore = p2.Data.PlaneId;
    var floorBefore = p2.Data.FloorId;
    var posBefore = p2.Data.Pos == null ? new Position() : new Position(p2.Data.Pos);
    await p2.StoryLineManager!.EnterStoryLine(line2, false);
    Check("explicit switch keeps the current position despite a configured entrance",
        p2.StoryLineManager.StoryLineData.RunningStoryLines.TryGetValue(line2, out var materialized) &&
        materialized.SavedEntryId == entryBefore && materialized.SavedPlaneId == planeBefore &&
        p2.Data.EntryId == entryBefore && p2.Data.PlaneId == planeBefore && p2.Data.FloorId == floorBefore &&
        (p2.Data.Pos?.X ?? 0) == posBefore.X && (p2.Data.Pos?.Y ?? 0) == posBefore.Y &&
        (p2.Data.Pos?.Z ?? 0) == posBefore.Z);
}

// 34. Reaccept resets the begin subs of an ACTIVE line. While the end condition is unsatisfied the
//     evaluator leaves that line intact. Whether it should instead be abandoned is not known, so no
//     destructive rule is invented here.
{
    var (p, line, begin, end) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    var record = p.StoryLineManager.StoryLineData.RunningStoryLines[line];
    var mainId = GameData.MainMissionData.Keys.Single();
    var oldEntry = p.StoryLineManager.StoryLineData.OldEntryId;
    var oldPlane = p.StoryLineManager.StoryLineData.OldPlaneId;
    var oldFloor = p.StoryLineManager.StoryLineData.OldFloorId;
    var entryBefore = p.Data.EntryId;
    var planeBefore = p.Data.PlaneId;
    var floorBefore = p.Data.FloorId;
    await p.MissionManager.ReAcceptMainMission(mainId);
    Check("reaccept of an active line with unsatisfied EndCondition leaves it active",
        p.StoryLineManager.StoryLineData.CurStoryLineId == line &&
        p.MissionManager.Data.GetSubMissionStatus(begin) == MissionPhaseEnum.Accept &&
        p.MissionManager.Data.GetSubMissionStatus(end) != MissionPhaseEnum.Finish &&
        ReferenceEquals(record, p.StoryLineManager.StoryLineData.RunningStoryLines[line]));
    Check("reaccept does not tear down or relocate an active line",
        p.StoryLineManager.StoryLineData.OldEntryId == oldEntry &&
        p.StoryLineManager.StoryLineData.OldPlaneId == oldPlane &&
        p.StoryLineManager.StoryLineData.OldFloorId == oldFloor &&
        p.Data.EntryId == entryBefore && p.Data.PlaneId == planeBefore && p.Data.FloorId == floorBefore);
    p.MissionManager.Data.SetSubMissionStatus(end, MissionPhaseEnum.Finish);
    await p.StoryLineManager.EvaluateTransitions();
    Check("an active line still completes once its EndCondition becomes satisfied",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        !p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
}

// 35. Publication order and persistence are observable from inside the scene placement await.
{
    var (p, line, begin, _) = await Fixture();
    const int entrance = 998103;
    const int plane = 998;
    const int floor = 998103;
    GameData.StoryLineData[line].InitEntranceID = entrance;
    GameData.StoryLineData[line].InitGroupID = 1;
    GameData.StoryLineData[line].InitAnchorID = 1;
    RegisterSyntheticEntrance(entrance, plane, floor);

    // A running sub whose finish type is dispatched during scene placement acts as the probe.
    var probeMain = 993301 + p.Uid;
    var probeSub = 993401 + p.Uid;
    RegisterMain(probeMain, [probeSub]);
    var probeInfo = GameData.SubMissionInfoData[probeSub].SubMissionInfo!;
    probeInfo.FinishType = MissionFinishTypeEnum.EnterFloor;
    probeInfo.ParamInt2 = 999999; // keep the stock handler from finishing the probe on acceptance
    p.MissionManager!.Data.SetMainMissionStatus(probeMain, MissionPhaseEnum.Accept);
    await p.MissionManager.AcceptSubMission(probeSub, sendPacket: false);

    var originalHandler = MissionManager.FinishTypeHandlers[MissionFinishTypeEnum.EnterFloor];
    MissionManager.FinishTypeHandlers[MissionFinishTypeEnum.EnterFloor] = new ProbeFinishTypeHandler();
    ProbeFinishTypeHandler.Armed = true;
    ProbeFinishTypeHandler.Fired = false;
    ProbeFinishTypeHandler.ObservedRecord = null;
    DatabaseHelper.ClearDirty(p.Uid);
    try
    {
        p.MissionManager.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
        await p.StoryLineManager!.EvaluateTransitions();
    }
    finally
    {
        ProbeFinishTypeHandler.Armed = false;
        MissionManager.FinishTypeHandlers[MissionFinishTypeEnum.EnterFloor] = originalHandler;
    }

    Check("running record is published before the scene placement await",
        ProbeFinishTypeHandler.Fired && ProbeFinishTypeHandler.ObservedCur == line &&
        ReferenceEquals(ProbeFinishTypeHandler.ObservedRecord,
            p.StoryLineManager.StoryLineData.RunningStoryLines[line]));
    Check("publication marks the uid dirty before the scene placement await",
        ProbeFinishTypeHandler.Fired && ProbeFinishTypeHandler.ObservedDirty);
}

// 36. Every state mutation is persisted; the same-ID guard mutates nothing.
{
    var (p, line, begin, end) = await Fixture();
    DatabaseHelper.ClearDirty(p.Uid);
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    Check("InitStoryLine marks dirty", IsDirty(p.Uid));

    DatabaseHelper.ClearDirty(p.Uid);
    var oldEntry = p.StoryLineManager.StoryLineData.OldEntryId;
    var oldPlane = p.StoryLineManager.StoryLineData.OldPlaneId;
    var record = p.StoryLineManager.StoryLineData.RunningStoryLines[line];
    await p.StoryLineManager.InitStoryLine(line);
    Check("same-ID guard neither reinitializes nor marks dirty",
        !IsDirty(p.Uid) && p.StoryLineManager.StoryLineData.OldEntryId == oldEntry &&
        p.StoryLineManager.StoryLineData.OldPlaneId == oldPlane &&
        ReferenceEquals(record, p.StoryLineManager.StoryLineData.RunningStoryLines[line]));

    DatabaseHelper.ClearDirty(p.Uid);
    await p.StoryLineManager.LeaveStoryLine(false);
    Check("LeaveStoryLine marks dirty", IsDirty(p.Uid));

    DatabaseHelper.ClearDirty(p.Uid);
    await p.StoryLineManager.EnterStoryLine(line, false);
    Check("EnterStoryLine marks dirty", IsDirty(p.Uid));

    DatabaseHelper.ClearDirty(p.Uid);
    p.MissionManager.Data.SetSubMissionStatus(end, MissionPhaseEnum.Finish);
    await p.StoryLineManager.EvaluateTransitions();
    Check("FinishStoryLine marks dirty", IsDirty(p.Uid));
}

// 37. Residual reconciliation persists a removal that involves no scene placement.
{
    ClearWorld();
    var uid = ++uidSeed;
    var active = 994001 + uid;
    var residual = 994002 + uid;
    var beginActive = 994101 + uid;
    var endActive = 994201 + uid;
    var beginResidual = 994102 + uid;
    var endResidual = 994202 + uid;
    RegisterLine(active, beginActive, StoryLineConditionTypeEnum.SubMissionTaken, endActive,
        StoryLineConditionTypeEnum.FinishSubMission);
    RegisterLine(residual, beginResidual, StoryLineConditionTypeEnum.SubMissionTaken, endResidual,
        StoryLineConditionTypeEnum.FinishSubMission);
    RegisterMain(994301 + uid, [beginActive, endActive]);
    RegisterMain(994302 + uid, [beginResidual, endResidual]);
    var p = await NewPlayer(uid);
    p.MissionManager!.Data.SetSubMissionStatus(beginResidual, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    p.MissionManager.Data.SetSubMissionStatus(beginActive, MissionPhaseEnum.Accept);
    await p.StoryLineManager.InitStoryLine(active);
    p.MissionManager.Data.SetSubMissionStatus(endResidual, MissionPhaseEnum.Finish);
    DatabaseHelper.ClearDirty(uid);
    await p.StoryLineManager.EvaluateTransitions();
    Check("residual completion removes the record and marks dirty",
        IsDirty(uid) && !p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(residual) &&
        p.StoryLineManager.StoryLineData.CurStoryLineId == active);
}

// 38. OnLogin re-evaluates both conditions but never resumes or finishes an unfinished saved line.
{
    var (p, line, begin, end) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.OnLogin();
    Check("OnLogin evaluates a satisfied begin condition",
        p.StoryLineManager.StoryLineData.CurStoryLineId == line &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
    p.MissionManager.Data.SetSubMissionStatus(end, MissionPhaseEnum.Finish);
    await p.StoryLineManager.OnLogin();
    Check("OnLogin completes an active line whose EndCondition is satisfied",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        !p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
}
{
    var (p, line, begin, _) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    await p.StoryLineManager.LeaveStoryLine(false);
    var saved = p.StoryLineManager.StoryLineData.RunningStoryLines[line];
    var entryBefore = p.Data.EntryId;
    await p.StoryLineManager.OnLogin();
    Check("OnLogin does not auto-resume or finish an unfinished saved line",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 1 &&
        ReferenceEquals(saved, p.StoryLineManager.StoryLineData.RunningStoryLines[line]) &&
        p.Data.EntryId == entryBefore);
}

// 39. Re-accepting a completed line must not resurrect it or teleport the player.
{
    var (p, line, begin, end) = await Fixture();
    const int entrance = 998201;
    const int plane = 998;
    const int floor = 998201;
    GameData.StoryLineData[line].InitEntranceID = entrance;
    GameData.StoryLineData[line].InitGroupID = 1;
    GameData.StoryLineData[line].InitAnchorID = 1;
    RegisterSyntheticEntrance(entrance, plane, floor);

    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    p.MissionManager.Data.SetSubMissionStatus(end, MissionPhaseEnum.Finish);
    await p.StoryLineManager.EvaluateTransitions();
    Check("line completed and record removed",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        !p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));

    var mainId = GameData.MainMissionData.Keys.Single();
    var entryBefore = p.Data.EntryId;
    await p.MissionManager.ReAcceptMainMission(mainId);
    Check("reaccept of a completed line does not resurrect or teleport",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        !p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line) &&
        p.Data.EntryId == entryBefore);
}

// 40. A same-ID entrance reposition must refresh the saved record and mark it dirty.
{
    var (p, line, begin, _) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();

    const int entrance = 998202;
    const int plane = 998;
    const int floor = 998202;
    RegisterSyntheticEntrance(entrance, plane, floor);

    DatabaseHelper.ClearDirty(p.Uid);
    await p.StoryLineManager!.InitStoryLine(line, entrance, 1, 1);
    var record = p.StoryLineManager.StoryLineData.RunningStoryLines[line];
    Check("same-ID entrance updates the saved record",
        record.SavedEntryId == entrance && record.SavedPlaneId == plane && record.SavedFloorId == floor);
    Check("same-ID entrance marks dirty", IsDirty(p.Uid));
}

// 41. An end sub-mission that unlocks a follow-up and carries a ChangeStoryLine exit action. Accepting
//     the follow-up must not let the evaluator finish the line first: the player has to land on the
//     action's entrance, not on the pre-story position, and the scene is loaded once.
{
    var (p, line, begin, end) = await Fixture();
    const int plane = 997;
    const int before = 997101;
    const int inside = 997102;
    const int exit = 997103;
    RegisterSyntheticEntrance(before, plane, before);
    RegisterSyntheticEntrance(inside, plane, inside);
    RegisterSyntheticEntrance(exit, plane, exit);
    GameData.StoryLineData[line].InitEntranceID = inside;
    GameData.StoryLineData[line].InitGroupID = 1;
    GameData.StoryLineData[line].InitAnchorID = 1;

    var mainId = GameData.MainMissionData.Keys.Single();
    var info = GameData.MainMissionData[mainId].MissionInfo;
    var next = 990601 + p.Uid;
    var nextInfo = new SubMissionInfo
    {
        ID = next,
        MainMissionID = mainId,
        FinishType = MissionFinishTypeEnum.Talk,
        Progress = 1,
        TakeType = SubMissionTakeTypeEnum.MultiSequence,
        TakeParamIntList = [end],
        FinishActionList = []
    };
    info.SubMissionList.Add(nextInfo);
    info.FinishSubMissionList.Add(next);
    GameData.MainMissionData[mainId].SubMissionIds = [begin, end, next];
    GameData.SubMissionInfoData[next] = new SubMissionData(next)
    {
        MainMissionId = mainId,
        SubMissionInfo = nextInfo,
        MainMissionInfo = info
    };
    info.SubMissionList.Find(x => x.ID == end)!.FinishActionList =
    [
        new FinishActionInfo
        {
            FinishActionType = FinishActionTypeEnum.ChangeStoryLine,
            FinishActionPara = [0, exit, 1, 1]
        }
    ];

    // A running EnterFloor sub observes every scene placement.
    var probeMain = 993501 + p.Uid;
    var probeSub = 993601 + p.Uid;
    RegisterMain(probeMain, [probeSub]);
    var probeInfo = GameData.SubMissionInfoData[probeSub].SubMissionInfo!;
    probeInfo.FinishType = MissionFinishTypeEnum.EnterFloor;
    probeInfo.ParamInt2 = 999999;
    p.MissionManager!.Data.SetMainMissionStatus(probeMain, MissionPhaseEnum.Accept);
    await p.MissionManager.AcceptSubMission(probeSub, sendPacket: false);

    await p.EnterSceneByEntranceId(before, 1, 1, false);
    p.MissionManager.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    var entered = p.StoryLineManager.StoryLineData.CurStoryLineId == line && p.Data.EntryId == inside &&
                  p.StoryLineManager.StoryLineData.OldEntryId == before;
    p.MissionManager.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Finish);
    p.MissionManager.Data.SetSubMissionStatus(end, MissionPhaseEnum.Accept);

    var originalHandler = MissionManager.FinishTypeHandlers[MissionFinishTypeEnum.EnterFloor];
    MissionManager.FinishTypeHandlers[MissionFinishTypeEnum.EnterFloor] = new SceneLoadCounter();
    SceneLoadCounter.Reset(p.SceneInstance);
    try
    {
        await p.MissionManager.FinishSubMission(end);
    }
    finally
    {
        MissionManager.FinishTypeHandlers[MissionFinishTypeEnum.EnterFloor] = originalHandler;
    }

    Check("fixture entered the line away from the pre-story position", entered);
    Check("end sub with a follow-up still accepts the follow-up",
        p.MissionManager.Data.GetSubMissionStatus(next) == MissionPhaseEnum.Accept);
    Check("ChangeStoryLine exit action wins over the automatic finish",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 && p.Data.EntryId == exit &&
        p.Data.FloorId == exit);
    Check("exit through the action loads the scene once", SceneLoadCounter.Loads == 1);
    Check("line finished by its exit action is marked completed, not left running",
        !p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line) &&
        p.StoryLineManager.StoryLineData.CompletedStoryLineIds.Contains(line));
}

// 42. Without a configured exit action the evaluator still finishes the line after the completion.
{
    var (p, line, begin, end) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager!.EvaluateTransitions();
    p.MissionManager.Data.SetSubMissionStatus(end, MissionPhaseEnum.Accept);
    await p.MissionManager.FinishSubMission(end);
    Check("automatic finish still applies when no action handled the exit",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        !p.StoryLineManager.StoryLineData.RunningStoryLines.ContainsKey(line));
}

// 43. A client switch to a line that is neither running nor startable is rejected before any state
//     changes, on both the direct path and the EnterScene path.
{
    var (p, line, begin, _) = await Fixture();
    p.StoryLineManager!.StoryLineData.CompletedStoryLineIds.Add(line);
    await p.StoryLineManager.EnterStoryLine(line, false);
    Check("explicit switch is rejected while the begin condition is unmet",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 0);
    var result = await p.TryEnterScene(0, 0, false, line);
    Check("EnterScene switch is rejected while the begin condition is unmet",
        !result.Success && p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 0);
    Check("a rejected switch leaves the completion marker alone",
        p.StoryLineManager.StoryLineData.CompletedStoryLineIds.Contains(line));
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    await p.StoryLineManager.EnterStoryLine(line, false);
    Check("explicit switch succeeds once the begin condition holds",
        p.StoryLineManager.StoryLineData.CurStoryLineId == line &&
        !p.StoryLineManager.StoryLineData.CompletedStoryLineIds.Contains(line));
}

// 44. A taken-then-finished sub-mission still counts as taken. A save without the completion marker
//     (written before the marker existed) must not be entered again, neither by a mission change nor
//     at login.
{
    var (p, line, begin, end) = await Fixture(beginType: StoryLineConditionTypeEnum.FinishSubMission,
        endType: StoryLineConditionTypeEnum.SubMissionTaken);
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Finish);
    await p.StoryLineManager!.EvaluateTransitions();
    var entered = p.StoryLineManager.StoryLineData.CurStoryLineId == line;
    p.MissionManager.Data.SetSubMissionStatus(end, MissionPhaseEnum.Accept);
    await p.StoryLineManager.EvaluateTransitions();
    Check("SubMissionTaken end condition finishes the line on acceptance",
        entered && p.StoryLineManager.StoryLineData.CurStoryLineId == 0);
    p.MissionManager.Data.SetSubMissionStatus(end, MissionPhaseEnum.Finish);
    p.StoryLineManager.StoryLineData.CompletedStoryLineIds.Clear();
    await p.StoryLineManager.EvaluateTransitions();
    Check("a finished end sub still counts as taken without a completion marker",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 0);
    await p.StoryLineManager.OnLogin();
    Check("login does not re-enter a line finished before the completion marker existed",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 0);
}

// 45. Login does not start a line over a saved raid; the next evaluation without one does.
{
    var (p, line, begin, _) = await Fixture();
    p.MissionManager!.Data.SetSubMissionStatus(begin, MissionPhaseEnum.Accept);
    p.RaidManager!.Data.CurRaidId = 1;
    await p.StoryLineManager!.OnLogin();
    Check("login does not start a line over a saved raid",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 0);
    p.RaidManager.Data.CurRaidId = 0;
    await p.StoryLineManager.OnLogin();
    Check("login starts the line once no raid owns the lineup",
        p.StoryLineManager.StoryLineData.CurStoryLineId == line);
}

// 46. A silent acceptance does not evaluate, and a deferred batch evaluates once at its end.
{
    var (p, line, begin, _) = await Fixture();
    await p.MissionManager!.AcceptSubMission(begin, sendPacket: false);
    Check("silent acceptance does not run the evaluator",
        p.MissionManager.Data.GetSubMissionStatus(begin) == MissionPhaseEnum.Accept &&
        p.StoryLineManager!.StoryLineData.CurStoryLineId == 0);
    await p.StoryLineManager!.EvaluateTransitions();
    Check("the publishing caller's evaluation enters the line",
        p.StoryLineManager.StoryLineData.CurStoryLineId == line);
}
{
    var (p, line, begin, end) = await Fixture();
    var insideBatch = -1;
    await p.StoryLineManager!.RunDeferred(async () =>
    {
        await p.MissionManager!.AcceptSubMission(begin, sendPacket: true);
        insideBatch = p.StoryLineManager.StoryLineData.CurStoryLineId;
        await p.MissionManager.FinishSubMission(begin);
        await p.MissionManager.AcceptSubMission(end, sendPacket: true);
        await p.MissionManager.FinishSubMission(end);
    });
    Check("a deferred batch does not evaluate per mission", insideBatch == 0);
    Check("a batch that satisfies begin and end never enters the line",
        p.StoryLineManager.StoryLineData.CurStoryLineId == 0 &&
        p.StoryLineManager.StoryLineData.RunningStoryLines.Count == 0);
}
{
    var (p, line, begin, _) = await Fixture();
    await p.StoryLineManager!.RunDeferred(async () =>
        await p.MissionManager!.AcceptSubMission(begin, sendPacket: true));
    Check("a deferred batch evaluates once at its end",
        p.StoryLineManager.StoryLineData.CurStoryLineId == line);
}

Console.WriteLine($"Story Line lifecycle checks: {checks}, failures: {failures.Count}");
foreach (var failure in failures) Console.WriteLine("FAILED: " + failure);
Environment.ExitCode = failures.Count == 0 ? 0 : 1;

/// <summary>
/// Test-only observer installed on the EnterFloor finish type while a Story Line is being initialized.
/// Scene placement dispatches that finish type mid-await, so the snapshot proves the record and dirty
/// mark were published before the first suspension point.
/// </summary>
sealed class ProbeFinishTypeHandler : MissionFinishTypeHandler
{
    private static readonly FieldInfo DirtyUids =
        typeof(DatabaseHelper).GetField("DirtyUids", BindingFlags.Static | BindingFlags.NonPublic)!;

    public static bool Armed;
    public static bool Fired;
    public static int ObservedCur;
    public static StoryLineInfo? ObservedRecord;
    public static bool ObservedDirty;

    public static bool WasDirty(int uid) => ((HashSet<int>)DirtyUids.GetValue(null)!).Contains(uid);

    public override ValueTask HandleMissionFinishType(PlayerInstance player, SubMissionInfo info, object? arg)
    {
        if (Armed)
        {
            Fired = true;
            ObservedCur = player.StoryLineManager!.StoryLineData.CurStoryLineId;
            player.StoryLineManager.StoryLineData.RunningStoryLines.TryGetValue(ObservedCur, out var record);
            ObservedRecord = record;
            ObservedDirty = WasDirty(player.Uid);
        }
        return ValueTask.CompletedTask;
    }

    public override ValueTask HandleQuestFinishType(PlayerInstance player, QuestDataExcel quest, FinishWayExcel excel,
        object? arg) => ValueTask.CompletedTask;
}

/// <summary>
/// Test-only observer that counts scene placements: every scene load dispatches the EnterFloor finish
/// type after it installed a new scene instance.
/// </summary>
sealed class SceneLoadCounter : MissionFinishTypeHandler
{
    private static object? _last;
    public static int Loads;

    public static void Reset(object? current)
    {
        _last = current;
        Loads = 0;
    }

    public override ValueTask HandleMissionFinishType(PlayerInstance player, SubMissionInfo info, object? arg)
    {
        if (ReferenceEquals(_last, player.SceneInstance)) return ValueTask.CompletedTask;
        _last = player.SceneInstance;
        Loads++;
        return ValueTask.CompletedTask;
    }

    public override ValueTask HandleQuestFinishType(PlayerInstance player, QuestDataExcel quest, FinishWayExcel excel,
        object? arg) => ValueTask.CompletedTask;
}
