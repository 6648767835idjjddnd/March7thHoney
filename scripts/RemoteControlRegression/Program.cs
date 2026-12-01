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
using Newtonsoft.Json;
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

// 4. Runtime dispatch through the real level-graph entry point. LevelTask resolves handlers by name with
// cached GetMethod delegates; there is no source-generated task registry to bypass.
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

// 7. Component lifecycle: invalid targets, repeated activation, entity changes and scoped cleanup.
static PlayerRemoteControlOtherEntity Rc(int id) => new()
{
    Type = "RPG.GameCore.PlayerRemoteControlOtherEntity",
    SpecialNPCID = id
};
static SubMissionData Sub(int id, int main = 0) => new(id)
{
    MainMissionId = main,
    SubMissionInfo = new SubMissionInfo { ID = id }
};

var bare = new PlayerInstance(new PlayerData { Uid = 80002 });
Check("component is absent before player wiring", bare.GetComponentOrDefault<RemoteControlComponent>() is null);
new LevelTask(bare).TriggerInitAct(new LevelInitSequeceConfigInfo { TaskList = [Rc(16002)] }, Sub(1));
Check("handover without a component is a safe no-op", bare.GetComponentOrDefault<RemoteControlComponent>() is null);

var p2 = new PlayerInstance(new PlayerData { Uid = 80003 });
var s2 = new RemoteControlComponent(p2);
p2.Components.Add(s2);
var t2 = new LevelTask(p2);

t2.TriggerInitAct(new LevelInitSequeceConfigInfo { TaskList = [Rc(0), Rc(-1)] }, Sub(2));
Check("invalid targets leave a clean state empty",
    s2.RemoteControlledNpcId == 0 && s2.RemoteControlSubMissionId == 0 && s2.RemoteControlMainMissionId == 0);

t2.TriggerInitAct(new LevelInitSequeceConfigInfo { TaskList = [Rc(16002)] }, Sub(2, 1043714));
t2.TriggerInitAct(new LevelInitSequeceConfigInfo { TaskList = [Rc(16002)] }, Sub(3, 1043714));
Check("repeated activation keeps one handover with the latest scope",
    s2.RemoteControlledNpcId == 16002 && s2.RemoteControlSubMissionId == 3 &&
    s2.RemoteControlMainMissionId == 1043714);

t2.TriggerInitAct(new LevelInitSequeceConfigInfo { TaskList = [Rc(16003)] }, Sub(4, 1054418));
Check("changing entity replaces target and scope",
    s2.RemoteControlledNpcId == 16003 && s2.RemoteControlSubMissionId == 4 &&
    s2.RemoteControlMainMissionId == 1054418);

t2.TriggerInitAct(new LevelInitSequeceConfigInfo { TaskList = [Rc(16004)] }, null!);
Check("scene/group graph records a zero mission scope",
    s2.RemoteControlledNpcId == 16004 && s2.RemoteControlSubMissionId == 0 &&
    s2.RemoteControlMainMissionId == 0);

s2.ClearRemoteControl(999);
Check("an unrelated mission clear preserves the handover", s2.RemoteControlledNpcId == 16004);
s2.ClearRemoteControl(1043714);
Check("a mission-scoped clear preserves a group-origin handover", s2.RemoteControlledNpcId == 16004);

t2.TriggerInitAct(new LevelInitSequeceConfigInfo { TaskList = [Rc(16002)] }, Sub(5, 1043714));
s2.ClearRemoteControl(1043714);
Check("the owning mission clear releases the handover",
    s2.RemoteControlledNpcId == 0 && s2.RemoteControlSubMissionId == 0 &&
    s2.RemoteControlMainMissionId == 0);

s2.ClearRemoteControl();
s2.ClearRemoteControl();
Check("repeated cleanup is idempotent",
    s2.RemoteControlledNpcId == 0 && s2.RemoteControlSubMissionId == 0 &&
    s2.RemoteControlMainMissionId == 0);

// 8. Predicate values not present in the shipped graphs.
t2.TriggerInitAct(new LevelInitSequeceConfigInfo
{
    TaskList =
    [
        new PredicateTaskList
        {
            Type = "RPG.GameCore.PredicateTaskList",
            Predicate = new ByHeroGender
            {
                Type = "RPG.GameCore.ByHeroGender",
                Gender = GenderTypeEnum.GENDER_NONE
            },
            SuccessTaskList = [Rc(17001)],
            FailedTaskList = [Rc(17002)]
        }
    ]
}, Sub(6));
Check("GENDER_NONE takes the failed branch", s2.RemoteControlledNpcId == 17002);

// A Resource.bin written before ByHeroGender had a typed model stores the predicate as the unknown fallback
// and keeps its Type string. The handler is found by that string but cannot read the gender, so neither
// branch may run, as for any predicate without a handler.
var staleCachePredicate = MemoryPackSerializer.Deserialize<PredicateConfigInfo>(
    MemoryPackSerializer.Serialize<PredicateConfigInfo>(
        new UnknownPredicateConfigInfo { Type = "RPG.GameCore.ByHeroGender" }));
Check("a stale-cache ByHeroGender entry stays an unknown predicate with its Type",
    staleCachePredicate is UnknownPredicateConfigInfo { Type: "RPG.GameCore.ByHeroGender" });
foreach (var gender in new[] { Gender.Man, Gender.Woman })
{
    s2.ClearRemoteControl();
    p2.Data.CurrentGender = gender;
    t2.TriggerInitAct(new LevelInitSequeceConfigInfo
    {
        TaskList =
        [
            new PredicateTaskList
            {
                Type = "RPG.GameCore.PredicateTaskList",
                Predicate = staleCachePredicate!,
                SuccessTaskList = [Rc(17003)],
                FailedTaskList = [Rc(17004)]
            }
        ]
    }, Sub(7));
    Check($"a stale-cache ByHeroGender entry runs neither branch ({gender})", s2.RemoteControlledNpcId == 0);
}

var invalidGenderRejected = false;
try
{
    PredicateConfigInfo.LoadFromJsonObject(JObject.Parse(
        """{"Type":"RPG.GameCore.ByHeroGender","Gender":"NOPE"}"""));
}
catch (JsonSerializationException)
{
    invalidGenderRejected = true;
}
Check("an invalid gender name is rejected instead of becoming MAN", invalidGenderRejected);

// 9. Session-only state and the full MemoryPack tag space of both unions.
Check("RemoteControlComponent is not persisted with the player",
    !typeof(RemoteControlComponent).IsDefined(typeof(MemoryPackableAttribute), false) &&
    typeof(PlayerData).GetProperties().All(property =>
        property.Name is not ("RemoteControlledNpcId" or "RemoteControlSubMissionId" or
            "RemoteControlMainMissionId")));

var serialize = typeof(TagProbe).GetMethod(nameof(TagProbe.S))!;
var deserialize = typeof(TagProbe).GetMethod(nameof(TagProbe.D))!;
foreach (var (baseType, expectedMax) in new[] { (typeof(TaskConfigInfo), 38), (typeof(PredicateConfigInfo), 10) })
{
    var unions = baseType.GetCustomAttributesData()
        .Where(attribute => attribute.AttributeType == typeof(MemoryPackUnionAttribute))
        .Select(attribute => (Tag: (ushort)attribute.ConstructorArguments[0].Value!,
            Type: (Type)attribute.ConstructorArguments[1].Value!))
        .ToList();
    Check($"{baseType.Name}: MemoryPack tags are unique",
        unions.Select(value => value.Tag).Distinct().Count() == unions.Count);
    Check($"{baseType.Name}: MemoryPack tags cover 0..{expectedMax}",
        unions.Select(value => (int)value.Tag).OrderBy(value => value)
            .SequenceEqual(Enumerable.Range(0, expectedMax + 1)));
    var allRoundTrip = true;
    foreach (var (tag, type) in unions)
    {
        var tagBytes = (byte[])serialize.MakeGenericMethod(baseType)
            .Invoke(null, [Activator.CreateInstance(type)!])!;
        var back = deserialize.MakeGenericMethod(baseType).Invoke(null, [tagBytes]);
        if (tagBytes[0] != (byte)tag || back?.GetType() != type) allRoundTrip = false;
    }
    Check($"{baseType.Name}: all {unions.Count} union tags round-trip", allRoundTrip);
}

Console.WriteLine($"\n{checks - failures.Count}/{checks} checks passed");
return failures.Count == 0 ? 0 : 1;

// Generic helpers used by the MemoryPack tag sweep above; top-level statements cannot declare generic methods.
static class TagProbe
{
    public static byte[] S<T>(object value) => MemoryPackSerializer.Serialize<T>((T)value);
    public static object? D<T>(byte[] bytes) => MemoryPackSerializer.Deserialize<T>(bytes);
}
