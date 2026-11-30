using March7thHoney.Data;
using March7thHoney.Enums.Mission;
using March7thHoney.Enums.Quest;
using March7thHoney.Util;

namespace March7thHoney.GameServer.Game.Player;

/// <summary>Evaluates the conditions of a FuncUnlockData entry against the player's progress.</summary>
public class FuncUnlockChecker(PlayerInstance player)
{
    public PlayerInstance Player { get; } = player;
    private static readonly Logger UnlockLogger = new("FuncUnlock");

    // Types without a server-side manager (Elf Restaurant, event windows, offering levels, ...) are client
    // presentation gates in the 4.7 data. The server does not load the tables that consume them, so treating
    // an unknown type as satisfied preserves access to content whose state this server does not own.
    private static bool IsPresentationOnly(ConditionTypeEnum type) => type is
        ConditionTypeEnum.ElfProgressDay or
        ConditionTypeEnum.ActivityInSchedule or
        ConditionTypeEnum.ActivityInTimeLimit or
        ConditionTypeEnum.OfferingLevel or
        ConditionTypeEnum.QuestClose or
        ConditionTypeEnum.SubMissionTaken or
        ConditionTypeEnum.FinishQuest or
        ConditionTypeEnum.FinishSimulatedRogueAreaProgress or
        ConditionTypeEnum.CanUseFoodInRogue;

    public bool GetUnlockStatus(int unlockId)
    {
        GameData.FuncUnlockDataData.TryGetValue(unlockId, out var unlockData);
        if (unlockData == null) return false;

        // judge
        foreach (var condition in unlockData.Conditions)
            switch (condition.Type)
            {
                case ConditionTypeEnum.WorldLevel:
                    if (Player.Data.WorldLevel < int.Parse(condition.Param)) return false; // less than it
                    break;
                case ConditionTypeEnum.FinishMainMission:
                    if (Player.MissionManager?.GetMainMissionStatus(int.Parse(condition.Param)) !=
                        MissionPhaseEnum.Finish) return false;
                    break;
                case ConditionTypeEnum.InStoryLine:
                    if (Player.StoryLineManager?.StoryLineData.CurStoryLineId != int.Parse(condition.Param))
                        return false;
                    break;
                case ConditionTypeEnum.PlayerLevel:
                    if (Player.Data.Level < int.Parse(condition.Param)) return false;
                    break;
                case ConditionTypeEnum.FinishSubMission:
                case ConditionTypeEnum.RealFinishSubMission:
                    if (Player.MissionManager?.GetSubMissionStatus(int.Parse(condition.Param)) !=
                        MissionPhaseEnum.Finish) return false;
                    break;
                case ConditionTypeEnum.AvatarPathUnlock:
                    if (!int.TryParse(condition.Param, out var pathAvatarId)) return false;

                    var hasPath = false;
                    if (GameData.MultiplePathAvatarConfigData.TryGetValue(pathAvatarId, out var pathConfig))
                    {
                        var formal = Player.AvatarManager?.GetFormalAvatar(pathConfig.BaseAvatarID);
                        hasPath = formal?.PathInfos.ContainsKey(pathAvatarId) == true;
                    }
                    else
                    {
                        hasPath = Player.AvatarManager?.Data.FormalAvatars.Any(x =>
                            x.AvatarId == pathAvatarId || x.PathInfos.ContainsKey(pathAvatarId)) == true;
                    }

                    if (!hasPath) return false;
                    break;
                default:
                    if (!IsPresentationOnly(condition.Type))
                        UnlockLogger.Warn($"unsupported condition {condition.Type} on unlock {unlockId}");
                    break;
            }

        return true;
    }
}
