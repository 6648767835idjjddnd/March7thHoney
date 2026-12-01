using March7thHoney.Data;
using March7thHoney.Data.Config;
using March7thHoney.Data.Excel;
using March7thHoney.Enums.Mission;
using March7thHoney.GameServer.Game.Mission;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Game.Player.Components;
using March7thHoney.Database;
using March7thHoney.Database.Player;
using March7thHoney.Internationalization;
using March7thHoney.Util;

// Resource-free regression for ReAcceptMainMission state reset. Re-accept restarts a mission run, so the
// per-submission progress counter must be cleared just as RemoveMainMission and the tutorial replay do.

var repository = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var scratch = Path.Combine(Path.GetTempPath(), "m7h-reaccept-regression-" + Guid.NewGuid().ToString("N"));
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
config.ServerOption.Language = "EN";
config.ServerOption.EnableMission = false;
config.ServerOption.WelcomeMail.Enabled = false;
I18NManager.LoadLanguage();
new DatabaseHelper().Initialize(startSaveThread: false);

var failures = new List<string>();
var checks = 0;
void Check(string name, bool pass)
{
    checks++;
    Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {name}");
    if (!pass) failures.Add(name);
}

void Register(int mainId, int subId)
{
    var info = new MissionInfo { MainMissionID = mainId };
    info.StartSubMissionList.Add(subId);
    info.FinishSubMissionList.Add(subId);
    info.SubMissionList.Add(new SubMissionInfo { ID = subId, MainMissionID = mainId, FinishType = MissionFinishTypeEnum.Talk });
    var main = new MainMissionExcel { MainMissionID = mainId };
    typeof(MainMissionExcel).GetProperty(nameof(MainMissionExcel.MissionInfo))!.SetValue(main, info);
    main.SubMissionIds = [subId];
    GameData.MainMissionData[mainId] = main;
    GameData.SubMissionInfoData[subId] = new SubMissionData(subId)
    {
        MainMissionId = mainId,
        MainMissionInfo = info,
        SubMissionInfo = info.SubMissionList[0]
    };
}

const int mainId = 990001, subId = 990002, otherSub = 990009;
Register(mainId, subId);
Register(990003, otherSub);

var player = new PlayerInstance(new PlayerData { Uid = 910001 }) { Uid = 910001 };
var mission = new MissionManager(player);
mission.Data.EnableMissionOverride = true;
typeof(PlayerInstance).GetProperty(nameof(PlayerInstance.MissionManager))!.SetValue(player, mission);
typeof(PlayerInstance).GetProperty(nameof(PlayerInstance.QuestManager))!.SetValue(player,
    new March7thHoney.GameServer.Game.Quest.QuestManager(player));
typeof(PlayerInstance).GetProperty(nameof(PlayerInstance.RaidManager))!.SetValue(player,
    new March7thHoney.GameServer.Game.Raid.RaidManager(player));

mission.Data.SetMainMissionStatus(mainId, MissionPhaseEnum.Accept);
mission.Data.SetSubMissionStatus(subId, MissionPhaseEnum.Accept);
mission.Data.SubMissionProgressDict[subId] = 3;
mission.Data.SubMissionProgressDict[otherSub] = 5;

await mission.ReAcceptMainMission(mainId, sendPacket: false);
Check("ReAccept resets the main and its submissions",
    mission.GetMainMissionStatus(mainId) == MissionPhaseEnum.Accept &&
    mission.GetSubMissionStatus(subId) == MissionPhaseEnum.Accept);
Check("ReAccept clears the restarted submission's progress",
    mission.Data.SubMissionProgressDict.GetValueOrDefault(subId) == 0);
Check("ReAccept leaves another mission's progress untouched",
    mission.Data.SubMissionProgressDict.GetValueOrDefault(otherSub) == 5);

// delSubMission: a finished sub stays finished, and a cancelled sub does not hold the main's finish gate open.
{
    const int branchMain = 990010, keptSub = 990011, deletedSub = 990012, doneSub = 990013;
    var info = new MissionInfo { MainMissionID = branchMain };
    var main = new MainMissionExcel { MainMissionID = branchMain };
    typeof(MainMissionExcel).GetProperty(nameof(MainMissionExcel.MissionInfo))!.SetValue(main, info);
    main.SubMissionIds = [keptSub, deletedSub, doneSub];
    GameData.MainMissionData[branchMain] = main;
    foreach (var id in main.SubMissionIds)
    {
        var sub = new SubMissionInfo { ID = id, MainMissionID = branchMain, FinishType = MissionFinishTypeEnum.Talk };
        info.SubMissionList.Add(sub);
        info.FinishSubMissionList.Add(id);
        GameData.SubMissionInfoData[id] = new SubMissionData(id)
        {
            MainMissionId = branchMain,
            MainMissionInfo = info,
            SubMissionInfo = sub
        };
    }

    // Finishing the main mission pays its reward through the inventory.
    typeof(PlayerInstance).GetProperty(nameof(PlayerInstance.InventoryManager))!.SetValue(player,
        new March7thHoney.GameServer.Game.Inventory.InventoryManager(player));
    mission.Data.SetMainMissionStatus(branchMain, MissionPhaseEnum.Accept);
    mission.Data.SetSubMissionStatus(keptSub, MissionPhaseEnum.Accept);
    mission.Data.SetSubMissionStatus(deletedSub, MissionPhaseEnum.Accept);
    mission.Data.SetSubMissionStatus(doneSub, MissionPhaseEnum.Finish);

    await mission.DeleteSubMission(doneSub);
    Check("Deleting a finished submission leaves it finished",
        mission.GetSubMissionStatus(doneSub) == MissionPhaseEnum.Finish &&
        mission.Data.FinishedSubMissionIds.Contains(doneSub) &&
        !mission.Data.CancelledSubMissionIds.Contains(doneSub));
    await mission.DeleteSubMission(deletedSub);
    Check("Deleting a running submission cancels it",
        mission.GetSubMissionStatus(deletedSub) == MissionPhaseEnum.Cancel);
    await mission.DeleteSubMission(990019);
    Check("Deleting a submission that was never accepted is a no-op",
        mission.GetSubMissionStatus(990019) == MissionPhaseEnum.None);
    await mission.FinishSubMission(keptSub);
    Check("A cancelled submission in the finish gate does not block the main mission",
        mission.GetSubMissionStatus(keptSub) == MissionPhaseEnum.Finish &&
        mission.GetMainMissionStatus(branchMain) == MissionPhaseEnum.Finish);
}

Console.WriteLine($"Reaccept regression checks: {checks}, failures: {failures.Count}");
try { Directory.Delete(scratch, true); } catch (IOException) { }
return failures.Count == 0 ? 0 : 1;
