using March7thHoney.Data;
using March7thHoney.Data.Excel;
using March7thHoney.Database;
using March7thHoney.Database.Player;
using March7thHoney.Enums.Quest;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.Internationalization;
using March7thHoney.Util;

// Resource-free regression for FuncUnlockChecker fallback semantics. The server has no tables behind
// several unlock conditions; those gates stay permissive, while the implemented conditions still gate.

var repository = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var scratch = Path.Combine(Path.GetTempPath(), "m7h-unlock-regression-" + Guid.NewGuid().ToString("N"));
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

var player = new PlayerInstance(new PlayerData { Uid = 910001 }) { Uid = 910001 };
var checker = new FuncUnlockChecker(player);
void Register(int id, ConditionTypeEnum type, string param) =>
    GameData.FuncUnlockDataData[id] = new FuncUnlockDataExcel
    {
        UnlockID = id,
        Conditions = [new FuncUnlockCondition { Type = type, Param = param }]
    };

player.Data.Level = 10;
Register(1, ConditionTypeEnum.PlayerLevel, "5");
Register(2, ConditionTypeEnum.PlayerLevel, "50");
Check("an implemented condition still gates progress",
    checker.GetUnlockStatus(1) && !checker.GetUnlockStatus(2));

Register(3, ConditionTypeEnum.ElfProgressDay, "1-1");
Register(4, ConditionTypeEnum.ActivityInSchedule, "50101");
Register(5, ConditionTypeEnum.OfferingLevel, "8-20");
Check("presentation-only conditions stay permissive",
    checker.GetUnlockStatus(3) && checker.GetUnlockStatus(4) && checker.GetUnlockStatus(5));

Register(6, ConditionTypeEnum.FinishChallenge, "9001");
Check("an unhandled condition stays permissive", checker.GetUnlockStatus(6));

Console.WriteLine($"Unlock regression checks: {checks}, failures: {failures.Count}");
try { Directory.Delete(scratch, true); } catch (IOException) { }
return failures.Count == 0 ? 0 : 1;
