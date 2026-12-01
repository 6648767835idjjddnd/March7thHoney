using March7thHoney.Enums.Mission;
using March7thHoney.GameServer.Game.Player;

namespace March7thHoney.GameServer.Game.Mission.FinishAction.Handler;

[MissionFinishAction(FinishActionTypeEnum.SetCustomValue)]
public class MissionHandlerSetCustomValue : MissionFinishActionHandler
{
    public override ValueTask OnHandle(List<int> @params, List<string> paramString, PlayerInstance player)
    {
        return OnHandle(@params, paramString, player, 0);
    }

    public override async ValueTask OnHandle(List<int> @params, List<string> paramString, PlayerInstance player,
        int mainMissionId)
    {
        if (player.MissionManager == null) return;

        // Two authored shapes exist: [key, value] targets the main that owns the finishing sub-mission,
        // [mainId, key, value] names the target main explicitly.
        string key;
        uint value;
        if (paramString.Count >= 3 && int.TryParse(paramString[0], out var explicitMainId) &&
            uint.TryParse(paramString[2], out value))
        {
            key = paramString[1];
            mainMissionId = explicitMainId;
        }
        else if (paramString.Count >= 2 && uint.TryParse(paramString[1], out value))
        {
            key = paramString[0];
        }
        else
        {
            return;
        }

        await player.MissionManager.SetMainMissionCustomValue(mainMissionId, key, value, false);
    }
}
