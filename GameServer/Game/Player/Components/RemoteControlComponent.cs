namespace March7thHoney.GameServer.Game.Player.Components;

/// <summary>
///     Session-only state for a level graph's PlayerRemoteControlOtherEntity task: the SpecialNPCData key of the
///     FakePlayer that holds control and the sub-mission that handed it over. Never persisted to the account
///     database; a logout, scene change or finished main mission releases both values.
/// </summary>
public class RemoteControlComponent(PlayerInstance player) : BasePlayerComponent(player)
{
    /// <summary>SpecialNPCData key of the controlled FakePlayer. Zero means no remote control is active.</summary>
    public int RemoteControlledNpcId { get; set; }

    /// <summary>Sub-mission that activated the current remote control, for scoped cleanup.</summary>
    public int RemoteControlSubMissionId { get; set; }

    public void ClearRemoteControl()
    {
        RemoteControlledNpcId = 0;
        RemoteControlSubMissionId = 0;
    }
}
