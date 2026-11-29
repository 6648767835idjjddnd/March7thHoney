using Google.Protobuf;
using March7thHoney.Database;
using March7thHoney.Database.Quests;
using March7thHoney.Data.Config;
using March7thHoney.Enums.Mission;
using March7thHoney.GameServer.Game.Mission;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Server;
using March7thHoney.Internationalization;
using March7thHoney.Proto;
using March7thHoney.Util;
using ConfigMissionInfo = March7thHoney.Data.Config.MissionInfo;

// Mission custom-value regression: server-authored set/add, per-key upsert, packet filling and
// source-generated finish-action registration. Resource-free: isolated config, temporary SQLite.
var repository = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var scratch = Path.Combine(Path.GetTempPath(), "m7h-customvalue-regression-" + Guid.NewGuid().ToString("N"));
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

// Only the mission manager is wired: PlayerInstance.InitializeAsync needs the full resource tables.
var player = new PlayerInstance(71001) { Uid = 71001 };
var mission = new MissionManager(player);
if (typeof(PlayerInstance).GetProperty(nameof(PlayerInstance.MissionManager)) is { } managerProperty)
    managerProperty.SetValue(player, mission);
else
    throw new InvalidOperationException("PlayerInstance.MissionManager is missing");
mission.Data.EnableMissionOverride = true;

ServerUtils.InitializeHandlers();
Check("SetCustomValue and AddCustomValue handlers are source-generated",
    MissionManager.ActionHandlers.ContainsKey(FinishActionTypeEnum.SetCustomValue) &&
    MissionManager.ActionHandlers.ContainsKey(FinishActionTypeEnum.AddCustomValue));

const int MainId = 1000001;
await mission.SetMainMissionCustomValue(MainId, "Choice", 5, false);
var entry = mission.GetMainMissionCustomValues(MainId).Single();
Check("set creates a named entry",
    entry.Key == "Choice" && entry.CustomValue == 5 && entry.Index == 0);

await mission.SetMainMissionCustomValue(MainId, "Choice", 9, false);
Check("set overwrites the named entry in place",
    mission.GetMainMissionCustomValues(MainId).Count == 1 &&
    mission.GetMainMissionCustomValues(MainId)[0].CustomValue == 9);

await mission.SetMainMissionCustomValue(MainId, "Choice", uint.MaxValue, false);
await mission.SetMainMissionCustomValue(MainId, "Choice", 10, true);
Check("add saturates instead of wrapping",
    mission.GetMainMissionCustomValues(MainId).Count == 1 &&
    mission.GetMainMissionCustomValues(MainId)[0].CustomValue == uint.MaxValue);

await mission.SetMainMissionCustomValue(MainId, "Count", 3, false);
await mission.SetMainMissionCustomValue(MainId, "Count", 4, true);
entry = mission.GetMainMissionCustomValues(MainId).First(x => x.Key == "Count");
Check("add increments an existing value", entry.CustomValue == 7);

await mission.SetMainMissionCustomValue(0, "Ignored", 1, false);
await mission.SetMainMissionCustomValue(MainId, "", 1, false);
Check("invalid mission id and empty key are ignored",
    mission.GetMainMissionCustomValues(MainId).Count == 2 &&
    mission.GetMainMissionCustomValues(0).Count == 0);

var actions = new ConfigMissionInfo
{
    SubMissionList =
    [
        new SubMissionInfo
        {
            ID = 123456,
            FinishActionList =
            [
                new FinishActionInfo
                {
                    FinishActionType = FinishActionTypeEnum.SetCustomValue,
                    FinishActionParaString = ["ActionKey", "12"]
                },
                new FinishActionInfo
                {
                    FinishActionType = FinishActionTypeEnum.AddCustomValue,
                    FinishActionParaString = ["ActionKey", "8"]
                }
            ]
        }
    ]
};
await mission.HandleFinishAction(actions, 123456, MainId);
entry = mission.GetMainMissionCustomValues(MainId).First(x => x.Key == "ActionKey");
Check("finish actions update the owning main mission", entry.CustomValue == 20);

var malformed = new ConfigMissionInfo
{
    SubMissionList =
    [
        new SubMissionInfo
        {
            ID = 123457,
            FinishActionList =
            [
                new FinishActionInfo
                {
                    FinishActionType = FinishActionTypeEnum.SetCustomValue,
                    FinishActionParaString = ["MissingValue"]
                },
                new FinishActionInfo
                {
                    FinishActionType = FinishActionTypeEnum.AddCustomValue,
                    FinishActionParaString = ["MissingValue", "not-a-number"]
                }
            ]
        }
    ]
};
await mission.HandleFinishAction(malformed, 123457, MainId);
Check("malformed finish-action parameters are ignored",
    mission.GetMainMissionCustomValues(MainId).Count == 3 &&
    mission.GetMainMissionCustomValues(MainId).All(x => x.Key != "MissingValue"));

var stored = mission.GetMainMissionCustomValues(MainId);
var main = new MainMission { Id = MainId, Status = MissionStatus.MissionDoing };
MissionSyncBuilder.FillMainCustomValues(main, stored);
Check("MainMission.custom_value_list carries stored records",
    main.CustomValueList.Count == stored.Count &&
    main.CustomValueList.Any(x => x.BGDFHBAANLB == "ActionKey" && x.CustomValue == 20));

var status = new GetMissionStatusScRsp();
MissionSyncBuilder.FillMainMissionMcvList(status.MainMissionMcvList, MainId, stored);
var parsed = GetMissionStatusScRsp.Parser.ParseFrom(status.ToByteArray());
Check("GetMissionStatusScRsp.main_mission_mcv_list survives serialization",
    parsed.MainMissionMcvList.Count == 1 &&
    parsed.MainMissionMcvList[0].MainMissionId == MainId &&
    parsed.MainMissionMcvList[0].CustomValueList.CustomValueList.Any(x =>
        x.BGDFHBAANLB == "ActionKey" && x.CustomValue == 20));

var ignored = new GetMissionStatusScRsp();
MissionSyncBuilder.FillMainMissionMcvList(ignored.MainMissionMcvList, 0, stored);
MissionSyncBuilder.FillMainMissionMcvList(ignored.MainMissionMcvList, MainId, []);
Check("invalid main id and empty records emit no field", ignored.MainMissionMcvList.Count == 0);

var sync = new MissionSync();
MissionSyncBuilder.AttachCustomValues(sync, MainId, stored);
MissionSyncBuilder.AttachCustomValues(sync, MainId, [new MissionCustomValueRecord { Key = "Only", CustomValue = 1 }]);
MissionSyncBuilder.Finalize(sync);
Check("a later sync entry replaces the earlier one for the same main",
    sync.NLPKLNDCMOC.Count == 1 &&
    sync.NLPKLNDCMOC[0].CustomValueList.CustomValueList.Count == 1 &&
    sync.NLPKLNDCMOC[0].CustomValueList.CustomValueList[0].BGDFHBAANLB == "Only");

Console.WriteLine($"CustomValue regression checks: {checks}, failures: {failures.Count}");
foreach (var failure in failures) Console.WriteLine($"  FAIL {failure}");
try { Directory.Delete(scratch, true); } catch (IOException) { }
return failures.Count == 0 ? 0 : 1;
