using March7thHoney.Data.Config.Task;
using Newtonsoft.Json.Linq;

// Resource-free regression for predicate graph loading: the declared Inverse flag must survive
// deserialization for every predicate type that supports it.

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

Console.WriteLine($"Predicate regression checks: {checks}, failures: {failures.Count}");
return failures.Count == 0 ? 0 : 1;
