using March7thHoney.Data.Config;
using March7thHoney.Data.Excel;
using March7thHoney.Enums.Mission;
using March7thHoney.GameServer.Game.Player;

namespace March7thHoney.GameServer.Game.Mission.FinishType.Handler;

[MissionFinishType(MissionFinishTypeEnum.GroupPropertyValue)]
public class MissionHandlerGroupPropertyValue : MissionFinishTypeHandler
{
    public static bool MatchesMission(SubMissionInfo info) =>
        info.FinishType == MissionFinishTypeEnum.GroupPropertyValue || IsFiveDimMission(info);

    // A cache built before FiveDimFinish existed stores these sub-missions as Unknown; they are recognised by the
    // LittleGame group property they compare (LG_<id>_<key> on group ParamInt1).
    public static bool IsFiveDimMission(SubMissionInfo info) =>
        info.FinishType == MissionFinishTypeEnum.FiveDimFinish ||
        (info.FinishType == MissionFinishTypeEnum.Unknown &&
         info.ParamInt1 > 0 &&
         info.ParamStr1.StartsWith("LG_", StringComparison.Ordinal));

    public override async ValueTask HandleMissionFinishType(PlayerInstance player, SubMissionInfo info, object? arg)
    {
        var floorId = info.LevelFloorID;
        var groupId = info.ParamInt1;
        var value = info.ParamInt2;
        var name = info.ParamStr1;

        if (player.SceneInstance?.FloorId != floorId) return;
        var prop = player.SceneInstance.GetGroupProperty(groupId, name);
        if (prop == value) await player.MissionManager!.FinishSubMission(info.ID);
    }

    public override async ValueTask HandleQuestFinishType(PlayerInstance player, QuestDataExcel quest,
        FinishWayExcel excel, object? arg)
    {
        var floorId = excel.MazeFloorID;
        var groupId = excel.ParamInt1;
        var value = excel.ParamInt2;
        var name = excel.ParamStr1;

        if (player.SceneInstance?.FloorId != floorId) return;
        var prop = player.SceneInstance.GetGroupProperty(groupId, name);
        if (prop == value) await player.QuestManager!.AddQuestProgress(quest.QuestID, 1);
    }
}

[MissionFinishType(MissionFinishTypeEnum.FiveDimFinish)]
public class MissionHandlerFiveDimFinish : MissionHandlerGroupPropertyValue;
