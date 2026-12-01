using March7thHoney.Data.Config;
using March7thHoney.Data.Config.Scene;
using March7thHoney.Data.Config.Task;
using March7thHoney.Data.Excel;
using March7thHoney.Database.Player;
using March7thHoney.Enums.Scene;
using March7thHoney.Enums.Task;
using March7thHoney.GameServer.Game.LevelTasks;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Game.Scene;
using March7thHoney.GameServer.Game.Scene.Entity;

// Resource-free regression for mission level graphs that change prop state.
// The graph objects and the scene entity are built directly; no private resources, network or client are used.

var failures = new List<string>();
var checks = 0;
void Check(string name, bool pass)
{
    checks++;
    Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {name}");
    if (!pass) failures.Add(name);
}

static DynamicFloat Constant(int value) => new()
{
    FixedValue = new FixedValueInfo<int> { Value = value }
};

var player = new PlayerInstance(new PlayerData { Uid = 910001 }) { Uid = 910001 };
var plane = new MazePlaneExcel { PlaneID = 998, StartFloorID = 9981 };
var scene = new SceneInstance(player, plane, 9981, 1);
typeof(PlayerInstance).GetProperty(nameof(PlayerInstance.SceneInstance))!.SetValue(player, scene);

var group = new GroupInfo { Id = 51, SaveType = SaveTypeEnum.Reset };
var propInfo = new PropInfo { ID = 300005, PropID = 300005 };
var excel = new MazePropExcel { ID = 300005 };
var prop = new EntityProp(scene, excel, group, propInfo)
{
    GroupId = 51,
    InstId = 300005,
    State = PropStateEnum.Closed
};
scene.Entities[1] = prop;

var task = new PropStateExecute
{
    Type = "RPG.GameCore.PropStateExecute",
    State = PropStateEnum.Open,
    TargetType = new TargetFetchAdvPropEx
    {
        Type = "RPG.GameCore.TargetFetchAdvPropEx",
        FetchType = TargetFetchAdvPropFetchTypeEnum.SinglePropByPropID,
        SinglePropID = new FetchAdvPropData
        {
            GroupID = Constant(51),
            ID = Constant(300005)
        }
    }
};

var levelTask = new LevelTask(player);
await levelTask.PropStateExecute(task, new March7thHoney.Data.Excel.SubMissionData(0));
Check("PropStateExecute applies the requested state to the resolved prop", prop.State == PropStateEnum.Open);

prop.State = PropStateEnum.Closed;
var missing = new PropStateExecute
{
    Type = "RPG.GameCore.PropStateExecute",
    State = PropStateEnum.Open,
    TargetType = new TargetFetchAdvPropEx
    {
        Type = "RPG.GameCore.TargetFetchAdvPropEx",
        FetchType = TargetFetchAdvPropFetchTypeEnum.SinglePropByPropID,
        SinglePropID = new FetchAdvPropData
        {
            GroupID = Constant(51),
            ID = Constant(999999)
        }
    }
};
await levelTask.PropStateExecute(missing, new March7thHoney.Data.Excel.SubMissionData(0));
Check("an unknown prop leaves the state unchanged", prop.State == PropStateEnum.Closed);

// A PropSetupUITrigger's ButtonCallback is the player's press. The server dispatches it early, at mission
// accept, so a PropStateExecute inside it must leave the prop for the real interaction.
prop.State = PropStateEnum.Closed;
var uiTrigger = new PropSetupUITrigger
{
    Type = "RPG.GameCore.PropSetupUITrigger",
    ButtonCallback = [task]
};
levelTask.TriggerInitAct(new LevelInitSequeceConfigInfo { TaskList = [uiTrigger] },
    new March7thHoney.Data.Excel.SubMissionData(0));
Check("a ButtonCallback PropStateExecute dispatched at accept leaves the prop state unchanged",
    prop.State == PropStateEnum.Closed);

levelTask.TriggerInitAct(new LevelInitSequeceConfigInfo { TaskList = [task] },
    new March7thHoney.Data.Excel.SubMissionData(0));
Check("a PropStateExecute in the graph's own task list still applies after a button dispatch",
    prop.State == PropStateEnum.Open);

Console.WriteLine($"Mission graph regression checks: {checks}, failures: {failures.Count}");
return failures.Count == 0 ? 0 : 1;
