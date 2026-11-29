using March7thHoney.Data;
using March7thHoney.Data.Config;
using March7thHoney.Data.Config.Task;
using March7thHoney.Data.Excel;
using March7thHoney.Database.Player;
using March7thHoney.Enums.Avatar;
using March7thHoney.GameServer.Game.LevelTasks;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Game.Player.Components;
using March7thHoney.Proto;
using MemoryPack;
using Newtonsoft.Json.Linq;

// Remote-control regression: graph configuration, gender predicate and authoritative session state.
// Resource-free: synthetic graphs and an isolated in-memory player session, with no client verification.
var failures = new List<string>();
var checks = 0;
void Check(string name, bool pass)
{
    checks++;
    Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {name}");
    if (!pass) failures.Add(name);
}

PolymorphicJson.EnsureRegistered();

// 1. Deserialization of every declared graph field.
const string json = """
{
  "Type": "RPG.GameCore.PlayerRemoteControlOtherEntity",
  "SpecialNPCID": 37002,
  "UseLocalPlayerPosition": true,
  "RecoverControlEntityPosition": true,
  "SupportRush": false,
  "SyncPositionToServer": true
}
""";
var config = TaskConfigInfo.LoadFromJsonObject(JObject.Parse(json));
Check("task type resolves by Type suffix", config is PlayerRemoteControlOtherEntity);
if (config is PlayerRemoteControlOtherEntity remote)
{
    Check("SpecialNPCID deserialized", remote.SpecialNPCID == 37002);
    Check("UseLocalPlayerPosition deserialized", remote.UseLocalPlayerPosition);
    Check("RecoverControlEntityPosition deserialized", remote.RecoverControlEntityPosition);
    Check("SupportRush deserialized", !remote.SupportRush);
    Check("SyncPositionToServer deserialized", remote.SyncPositionToServer);
}

// 2. Predicate deserialization used by the ByHeroGender branches.
const string predicateJson = """{"Type":"RPG.GameCore.ByHeroGender","Gender":"GENDER_MAN"}""";
var predicate = PredicateConfigInfo.LoadFromJsonObject(JObject.Parse(predicateJson));
Check("ByHeroGender predicate resolves", predicate is ByHeroGender);
Check("ByHeroGender enum deserialized", predicate is ByHeroGender { Gender: GenderTypeEnum.GENDER_MAN });

// 3. MemoryPack union registration: new types get fresh tags, the existing tags stay with their old types.
var bytes = MemoryPackSerializer.Serialize<TaskConfigInfo>(config);
var roundTrip = MemoryPackSerializer.Deserialize<TaskConfigInfo>(bytes);
Check("task survives MemoryPack base-type round-trip",
    roundTrip is PlayerRemoteControlOtherEntity { SpecialNPCID: 37002 });
var predicateBytes = MemoryPackSerializer.Serialize<PredicateConfigInfo>(predicate);
Check("predicate survives MemoryPack base-type round-trip",
    MemoryPackSerializer.Deserialize<PredicateConfigInfo>(predicateBytes) is ByHeroGender
        { Gender: GenderTypeEnum.GENDER_MAN });
Check("tag 35 still decodes as WaitCustomString",
    MemoryPackSerializer.Deserialize<TaskConfigInfo>(MemoryPackSerializer.Serialize<TaskConfigInfo>(
        new WaitCustomString { Type = "RPG.GameCore.WaitCustomString" })) is WaitCustomString);
Check("tag 36 still decodes as FinishPerformanceMission",
    MemoryPackSerializer.Deserialize<TaskConfigInfo>(MemoryPackSerializer.Serialize<TaskConfigInfo>(
        new FinishPerformanceMission { Type = "RPG.GameCore.FinishPerformanceMission" })) is
        FinishPerformanceMission);

// 4. Runtime dispatch through the real level-graph entry point; no reflection-based registration is involved.
var player = new PlayerInstance(new PlayerData { Uid = 80001 });
var state = new RemoteControlComponent(player);
player.Components.Add(state);
var levelTask = new LevelTask(player);
var subMission = new SubMissionData(105441811)
{
    SubMissionInfo = new SubMissionInfo { ID = 105441811 }
};
levelTask.TriggerInitAct(new LevelInitSequeceConfigInfo { TaskList = [config] }, subMission);
Check("graph dispatch records SpecialNPCID", state.RemoteControlledNpcId == 37002);
Check("graph dispatch records originating sub-mission", state.RemoteControlSubMissionId == 105441811);

var invalid = new PlayerRemoteControlOtherEntity
{
    Type = "RPG.GameCore.PlayerRemoteControlOtherEntity",
    SpecialNPCID = 0
};
levelTask.TriggerInitAct(new LevelInitSequeceConfigInfo { TaskList = [invalid] }, subMission);
Check("invalid SpecialNPCID does not overwrite active state", state.RemoteControlledNpcId == 37002);

state.ClearRemoteControl();
Check("cleanup releases control and sub-mission scope",
    state.RemoteControlledNpcId == 0 && state.RemoteControlSubMissionId == 0);

// 5. Gender branches select the right FakePlayer; the client's visual handover is not asserted here.
PredicateTaskList Branch(GenderTypeEnum gender, bool inverse) => new()
{
    Type = "RPG.GameCore.PredicateTaskList",
    Predicate = new ByHeroGender { Type = "RPG.GameCore.ByHeroGender", Gender = gender, Inverse = inverse },
    SuccessTaskList =
    [
        new PlayerRemoteControlOtherEntity
        {
            Type = "RPG.GameCore.PlayerRemoteControlOtherEntity",
            SpecialNPCID = 16002
        }
    ],
    FailedTaskList =
    [
        new PlayerRemoteControlOtherEntity
        {
            Type = "RPG.GameCore.PlayerRemoteControlOtherEntity",
            SpecialNPCID = 16003
        }
    ]
};

var manBranch = Branch(GenderTypeEnum.GENDER_MAN, false);
player.Data.CurrentGender = Gender.Man;
levelTask.TriggerInitAct(new LevelInitSequeceConfigInfo { TaskList = [manBranch] }, subMission);
Check("GENDER_MAN predicate selects the male-branch FakePlayer", state.RemoteControlledNpcId == 16002);

state.ClearRemoteControl();
player.Data.CurrentGender = Gender.Woman;
levelTask.TriggerInitAct(new LevelInitSequeceConfigInfo { TaskList = [manBranch] }, subMission);
Check("GENDER_WOMAN predicate selects the female-branch FakePlayer", state.RemoteControlledNpcId == 16003);

state.ClearRemoteControl();
player.Data.CurrentGender = Gender.Man;
levelTask.TriggerInitAct(new LevelInitSequeceConfigInfo
{
    TaskList = [Branch(GenderTypeEnum.GENDER_WOMAN, true)]
}, subMission);
Check("predicate Inverse is honoured", state.RemoteControlledNpcId == 16002);

// 6. Regression: an existing task type still resolves through the same dispatcher.
Check("existing TriggerPerformance task still resolves",
    TaskConfigInfo.LoadFromJsonObject(JObject.Parse(
        """{"Type":"RPG.GameCore.TriggerPerformance","PerformanceType":"D","PerformanceID":104367106}"""))
        is TriggerPerformance { PerformanceID: 104367106 });

Console.WriteLine($"\n{checks - failures.Count}/{checks} checks passed");
return failures.Count == 0 ? 0 : 1;
