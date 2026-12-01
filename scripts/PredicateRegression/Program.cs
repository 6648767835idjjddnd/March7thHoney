using March7thHoney.Data.Config;
using March7thHoney.Data.Config.Task;
using March7thHoney.Data.Excel;
using March7thHoney.Database.Player;
using March7thHoney.Enums.Mission;
using March7thHoney.Enums.Task;
using March7thHoney.GameServer.Game.LevelTasks;
using March7thHoney.GameServer.Game.Player;
using Newtonsoft.Json.Linq;

// Resource-free regression for predicate graph loading and dispatch: the declared Inverse flag must
// survive deserialization and be honoured when a mission graph selects a branch.

var repository = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var scratch = Path.Combine(Path.GetTempPath(), "m7h-predicate-regression-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
Environment.CurrentDirectory = scratch;
var config = March7thHoney.Util.ConfigManager.Config;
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
March7thHoney.Internationalization.I18NManager.LoadLanguage();
new March7thHoney.Database.DatabaseHelper().Initialize(startSaveThread: false);

var failures = new List<string>();
var checks = 0;
void Check(string name, bool pass)
{
    checks++;
    Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {name}");
    if (!pass) failures.Add(name);
}

Check("ByAnd preserves Inverse",
    PredicateConfigInfo.LoadFromJsonObject(JObject.Parse(
        """{"Type":"RPG.GameCore.ByAnd","Inverse":true,"PredicateList":[]}""")) is ByAnd { Inverse: true });

Check("ByIsContainAdventureModifier preserves Inverse",
    PredicateConfigInfo.LoadFromJsonObject(JObject.Parse(
        """{"Type":"RPG.GameCore.ByIsContainAdventureModifier","Inverse":true,"ModifierName":"x"}"""))
        is ByIsContainAdventureModifier { Inverse: true });

Check("AdvByContainBehaviorFlag already preserves Inverse",
    PredicateConfigInfo.LoadFromJsonObject(JObject.Parse(
        """{"Type":"RPG.GameCore.AdvByContainBehaviorFlag","Inverse":true,"Flag":"x"}"""))
        is AdvByContainBehaviorFlag { Inverse: true });

Check("a missing Inverse stays false",
    PredicateConfigInfo.LoadFromJsonObject(JObject.Parse(
        """{"Type":"RPG.GameCore.ByAnd","PredicateList":[]}""")) is ByAnd { Inverse: false });

// A handled predicate with Inverse must select the opposite branch in a mission level graph.
// A derived LevelTask exposes the two branch handlers through the same name-based dispatch so the
// real PredicateTaskList method can be observed without wiring the full mission/waiter machinery.
{
    var player = new PlayerInstance(new PlayerData { Uid = 910001 }) { Uid = 910001 };
    var mission = new March7thHoney.GameServer.Game.Mission.MissionManager(player);
    mission.Data.EnableMissionOverride = true;
    mission.Data.SetSubMissionStatus(990002, March7thHoney.Enums.Mission.MissionPhaseEnum.Finish);
    typeof(PlayerInstance).GetProperty(nameof(PlayerInstance.MissionManager))!.SetValue(player, mission);

    var probe = new ProbeLevelTask(player);
    static PredicateTaskList Inverted(bool inverse) => new()
    {
        Type = "RPG.GameCore.PredicateTaskList",
        Predicate = new ByCompareSubMissionState
        {
            Type = "RPG.GameCore.ByCompareSubMissionState",
            SubMissionID = 990002,
            SubMissionState = SubMissionStateEnum.Finish,
            Inverse = inverse
        },
        SuccessTaskList = [new UnknownTaskConfigInfo { Type = "RPG.GameCore.MarkSuccess" }],
        FailedTaskList = [new UnknownTaskConfigInfo { Type = "RPG.GameCore.MarkFailed" }]
    };

    await probe.PredicateTaskList(Inverted(false), new SubMissionData(990001));
    Check("a satisfied predicate without Inverse takes SuccessTaskList",
        probe.Branches.Count == 1 && probe.Branches[0] == "Success");

    probe.Branches.Clear();
    await probe.PredicateTaskList(Inverted(true), new SubMissionData(990001));
    Check("a satisfied predicate with Inverse takes FailedTaskList",
        probe.Branches.Count == 1 && probe.Branches[0] == "Failed");
}

// The summon graph's ByIsContainAdventureModifier is not evaluated on the server. Before Inverse was
// preserved at load it always took SuccessTaskList, which is where "if NOT has modifier, AddMazeBuff"
// graphs deliver their buff; a preserved Inverse must not move it to FailedTaskList.
{
    var probe = new ProbeSummonUnitLevelTask();
    static PredicateTaskList Summon(bool inverse) => new()
    {
        Type = "RPG.GameCore.PredicateTaskList",
        Predicate = PredicateConfigInfo.LoadFromJsonObject(JObject.Parse(
            $$"""{"Type":"RPG.GameCore.ByIsContainAdventureModifier","Inverse":{{(inverse ? "true" : "false")}},"ModifierName":"x"}""")),
        SuccessTaskList = [new UnknownTaskConfigInfo { Type = "RPG.GameCore.MarkSuccess" }],
        FailedTaskList = [new UnknownTaskConfigInfo { Type = "RPG.GameCore.MarkFailed" }]
    };

    await probe.PredicateTaskList(Summon(false), [], null);
    Check("the unevaluated summon modifier predicate takes SuccessTaskList",
        probe.Branches.Count == 1 && probe.Branches[0] == "Success");

    probe.Branches.Clear();
    await probe.PredicateTaskList(Summon(true), [], null);
    Check("the unevaluated summon modifier predicate with Inverse still takes SuccessTaskList",
        probe.Branches.Count == 1 && probe.Branches[0] == "Success");
}

Console.WriteLine($"Predicate regression checks: {checks}, failures: {failures.Count}");
return failures.Count == 0 ? 0 : 1;

sealed class ProbeLevelTask(PlayerInstance player) : LevelTask(player)
{
    public List<string> Branches { get; } = [];

    public ValueTask<object?> MarkSuccess(TaskConfigInfo act, SubMissionData subMission,
        March7thHoney.Data.Config.Scene.GroupInfo? group = null)
    {
        Branches.Add("Success");
        return ValueTask.FromResult<object?>(null);
    }

    public ValueTask<object?> MarkFailed(TaskConfigInfo act, SubMissionData subMission,
        March7thHoney.Data.Config.Scene.GroupInfo? group = null)
    {
        Branches.Add("Failed");
        return ValueTask.FromResult<object?>(null);
    }
}

sealed class ProbeSummonUnitLevelTask : March7thHoney.GameServer.Game.LevelTasks.AvatarTask.SummonUnitLevelTask
{
    public List<string> Branches { get; } = [];

    public ValueTask<object?> MarkSuccess(TaskConfigInfo act,
        List<March7thHoney.GameServer.Game.Scene.Entity.BaseGameEntity> targetEntities,
        March7thHoney.GameServer.Game.Scene.Entity.EntitySummonUnit? summonUnit)
    {
        Branches.Add("Success");
        return ValueTask.FromResult<object?>(null);
    }

    public ValueTask<object?> MarkFailed(TaskConfigInfo act,
        List<March7thHoney.GameServer.Game.Scene.Entity.BaseGameEntity> targetEntities,
        March7thHoney.GameServer.Game.Scene.Entity.EntitySummonUnit? summonUnit)
    {
        Branches.Add("Failed");
        return ValueTask.FromResult<object?>(null);
    }
}
