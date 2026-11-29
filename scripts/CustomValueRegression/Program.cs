using Google.Protobuf;
using March7thHoney.Database;
using March7thHoney.Database.Generated;
using March7thHoney.Database.Quests;
using March7thHoney.Data;
using March7thHoney.Data.Config;
using March7thHoney.Data.Excel;
using March7thHoney.Enums.Mission;
using March7thHoney.GameServer.Game.Mission;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Server;
using March7thHoney.GameServer.Server.Packet.Send.Mission;
using March7thHoney.GameServer.Server.Packet.Send.PlayerSync;
using March7thHoney.Internationalization;
using March7thHoney.Proto;
using March7thHoney.Util;
using Microsoft.Data.Sqlite;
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

// Declared slots, client interop, boundary values, duplicate reports and real packet shapes.
const int DeclaredMainId = 3000001;
var declaredMain = new MainMissionExcel { MainMissionID = DeclaredMainId };
declaredMain.SetMissionInfo(new ConfigMissionInfo
{
    MainMissionID = DeclaredMainId,
    MissionCustomValueList =
    [
        new CustomValueInfo { Index = 1, Name = "LoadGroup_1" },
        new CustomValueInfo { Index = 3, Name = "LoadGroup_3" }
    ],
    SubMissionList = [new SubMissionInfo { ID = 123458 }]
});
GameData.MainMissionData[DeclaredMainId] = declaredMain;
mission.Data.SetMainMissionStatus(DeclaredMainId, MissionPhaseEnum.Accept);

await mission.SetMainMissionCustomValue(DeclaredMainId, "LoadGroup_1", 1, false);
await mission.SetMainMissionCustomValue(DeclaredMainId, "LoadGroup_3", 1, true);
Check("finish actions write the declared slot index",
    mission.GetMainMissionCustomValues(DeclaredMainId).Any(x =>
        x.Key == "LoadGroup_1" && x.Index == 1 && x.CustomValue == 1) &&
    mission.GetMainMissionCustomValues(DeclaredMainId).Any(x =>
        x.Key == "LoadGroup_3" && x.Index == 3 && x.CustomValue == 1));

Check("client update keeps the declared name and index",
    await mission.UpdateMainMissionCustomValue(DeclaredMainId, 7, "LoadGroup_1") == Retcode.RetSucc &&
    mission.GetMainMissionCustomValues(DeclaredMainId).Single(x => x.Key == "LoadGroup_1") is
        { Index: 1, CustomValue: 7 });
await mission.SetMainMissionCustomValue(DeclaredMainId, "LoadGroup_1", 5, true);
Check("finish-action add increments the client-written record in place",
    mission.GetMainMissionCustomValues(DeclaredMainId).Count(x => x.Key == "LoadGroup_1") == 1 &&
    mission.GetMainMissionCustomValues(DeclaredMainId).Single(x => x.Key == "LoadGroup_1") is
        { Index: 1, CustomValue: 12 });

await mission.HandleCustomValue([
    new MissionCustomValue { BGDFHBAANLB = "LoadGroup_1", Index = 1, CustomValue = 22 },
    new MissionCustomValue { Index = 1, CustomValue = 33 }
], 123458);
var separated = mission.GetMainMissionCustomValues(DeclaredMainId);
Check("an index-only report does not overwrite a named record with the same index",
    separated.Count(x => x.Key == "LoadGroup_1" && x.CustomValue == 22) == 1 &&
    separated.Count(x => x.Key == "" && x.Index == 1 && x.CustomValue == 33) == 1);

await mission.HandleCustomValue([
    new MissionCustomValue { BGDFHBAANLB = "Dup", CustomValue = 1 },
    new MissionCustomValue { BGDFHBAANLB = "Dup", CustomValue = 2 },
    new MissionCustomValue { Index = 9, CustomValue = 11 },
    new MissionCustomValue { Index = 9, CustomValue = 12 }
], 123458);
var duplicates = mission.GetMainMissionCustomValues(DeclaredMainId);
Check("duplicate client keys and indices keep only the last report",
    duplicates.Count(x => x.Key == "Dup") == 1 && duplicates.Single(x => x.Key == "Dup").CustomValue == 2 &&
    duplicates.Count(x => x.Key == "" && x.Index == 9) == 1 &&
    duplicates.Single(x => x.Key == "" && x.Index == 9).CustomValue == 12);

await mission.SetMainMissionCustomValue(MainId, "FreshAdd", 7, true);
Check("add on a missing key creates the record",
    mission.GetMainMissionCustomValues(MainId).Count(x => x.Key == "FreshAdd") == 1 &&
    mission.GetMainMissionCustomValues(MainId).Single(x => x.Key == "FreshAdd").CustomValue == 7);

await mission.SetMainMissionCustomValue(MainId, "AddThenSet", 4, true);
await mission.SetMainMissionCustomValue(MainId, "AddThenSet", 30, false);
Check("set after add replaces the created value in place",
    mission.GetMainMissionCustomValues(MainId).Count(x => x.Key == "AddThenSet") == 1 &&
    mission.GetMainMissionCustomValues(MainId).Single(x => x.Key == "AddThenSet").CustomValue == 30);

await mission.SetMainMissionCustomValue(MainId, "Multi", 1, false);
await mission.SetMainMissionCustomValue(MainId, "Multi", 2, true);
await mission.SetMainMissionCustomValue(MainId, "Multi", uint.MaxValue, false);
await mission.SetMainMissionCustomValue(MainId, "Multi", 5, true);
Check("many operations on one key keep a single saturated record",
    mission.GetMainMissionCustomValues(MainId).Count(x => x.Key == "Multi") == 1 &&
    mission.GetMainMissionCustomValues(MainId).Single(x => x.Key == "Multi").CustomValue == uint.MaxValue);

await mission.SetMainMissionCustomValue(MainId, "Zero", 0, false);
await mission.SetMainMissionCustomValue(MainId, "Zero", 0, true);
Check("zero set and zero add keep one zero record",
    mission.GetMainMissionCustomValues(MainId).Count(x => x.Key == "Zero") == 1 &&
    mission.GetMainMissionCustomValues(MainId).Single(x => x.Key == "Zero").CustomValue == 0);

await mission.SetMainMissionCustomValue(MainId, "MaxZero", uint.MaxValue, false);
await mission.SetMainMissionCustomValue(MainId, "MaxZero", 0, true);
Check("uint.MaxValue plus zero stays saturated",
    mission.GetMainMissionCustomValues(MainId).Single(x => x.Key == "MaxZero").CustomValue == uint.MaxValue);

const int CapMainId = 3000002;
var capMain = new MainMissionExcel { MainMissionID = CapMainId };
capMain.SetMissionInfo(new ConfigMissionInfo
{
    MainMissionID = CapMainId,
    MissionCustomValueList = Enumerable.Range(1, 18)
        .Select(i => new CustomValueInfo { Index = i, Name = $"Cap_{i}" }).ToList(),
    SubMissionList = [new SubMissionInfo { ID = 123459 }]
});
GameData.MainMissionData[CapMainId] = capMain;
for (var i = 1; i <= 16; i++) await mission.SetMainMissionCustomValue(CapMainId, $"Cap_{i}", 1, false);
await mission.SetMainMissionCustomValue(CapMainId, "Cap_17", 1, false);
Check("authored keys are not dropped by the client-report cap when slots declare more",
    mission.GetMainMissionCustomValues(CapMainId).Count == 17 &&
    mission.GetMainMissionCustomValues(CapMainId).Any(x => x.Key == "Cap_17" && x.Index == 17));

var dataResponse = GetMissionDataScRsp.Parser.ParseFrom(new PacketGetMissionDataScRsp(player).Data);
Check("GetMissionDataScRsp carries stored custom values",
    dataResponse.MainMissionList.Any(x => x.Id == DeclaredMainId &&
        x.CustomValueList.Any(value => value.BGDFHBAANLB == "LoadGroup_1" && value.CustomValue == 22)));

var statusRequest = new GetMissionStatusCsReq { MainMissionIdList = { (uint)DeclaredMainId, (uint)DeclaredMainId } };
var statusResponse = GetMissionStatusScRsp.Parser.ParseFrom(
    new PacketGetMissionStatusScRsp(statusRequest, player).Data);
Check("GetMissionStatusScRsp carries one wrapper per requested main",
    statusResponse.MainMissionMcvList.Count == 1 &&
    statusResponse.MainMissionMcvList[0].MainMissionId == DeclaredMainId &&
    statusResponse.MainMissionMcvList[0].CustomValueList.CustomValueList.Any(value =>
        value.BGDFHBAANLB == "LoadGroup_1" && value.CustomValue == 22));

var pushSync = new MissionSync();
MissionSyncBuilder.AttachCustomValues(pushSync, DeclaredMainId, mission.GetMainMissionCustomValues(DeclaredMainId));
MissionSyncBuilder.Finalize(pushSync);
var pushed = PlayerSyncScNotify.Parser.ParseFrom(new PacketPlayerSyncScNotify(pushSync).Data);
Check("PlayerSyncScNotify carries MissionSync custom values",
    pushed.MissionSync.NLPKLNDCMOC.Any(record => record.Id == DeclaredMainId &&
        record.CustomValueList.CustomValueList.Any(value =>
            value.BGDFHBAANLB == "LoadGroup_1" && value.CustomValue == 22)));

DatabaseHelper.Instance!.SaveUidData(player.Uid);
using (var db = new SqliteConnection($"Data Source={Path.Combine(scratch, "regression.db")}"))
{
    db.Open();
    var saved = EntityStores.Map[typeof(MissionData)].LoadAll(db).OfType<MissionData>()
        .Single(x => x.Uid == player.Uid);
    Check("custom values are written into the Mission table",
        saved.MainMissionCustomValues.TryGetValue(DeclaredMainId, out var savedValues) &&
        savedValues.Any(value => value.Key == "LoadGroup_1" && value.CustomValue == 22));
}
DatabaseHelper.UidInstanceMap.Clear();
new DatabaseHelper().Initialize(startSaveThread: false);
var reloaded = new MissionManager(player);
Check("custom values survive a database reload",
    reloaded.GetMainMissionCustomValues(DeclaredMainId).Any(value => value.Key == "LoadGroup_1" && value.CustomValue == 22));

Console.WriteLine($"CustomValue regression checks: {checks}, failures: {failures.Count}");
foreach (var failure in failures) Console.WriteLine($"  FAIL {failure}");
try { Directory.Delete(scratch, true); } catch (IOException) { }
return failures.Count == 0 ? 0 : 1;
