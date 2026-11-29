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
        if (paramString.Count < 2) return;
        if (!uint.TryParse(paramString[1], out var value)) return;
        await player.MissionManager!.SetMainMissionCustomValue(mainMissionId, paramString[0], value, false);
    }
}
