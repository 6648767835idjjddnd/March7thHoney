using March7thHoney.GameServer.Game.Player;

namespace March7thHoney.GameServer.Game.Mission.FinishAction;

public abstract class MissionFinishActionHandler
{
    public abstract ValueTask OnHandle(List<int> @params, List<string> paramString, PlayerInstance player);

    /// <summary>
    ///     Overload used by handlers that need the main mission owning the finishing sub-mission.
    ///     Existing handlers keep the three-parameter override.
    /// </summary>
    public virtual ValueTask OnHandle(List<int> @params, List<string> paramString, PlayerInstance player,
        int mainMissionId)
    {
        return OnHandle(@params, paramString, player);
    }
}
