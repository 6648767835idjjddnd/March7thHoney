namespace March7thHoney.GameServer.Game.Player.Components;

/// <summary>
///     Session-only state for a level graph's PlayerRemoteControlOtherEntity task: the SpecialNPCData key of the
///     FakePlayer that holds control, the sub-mission and main mission that handed it over. Never persisted to the
///     account database; a logout, scene rebuild or finished/re-accepted mission releases the values.
/// </summary>
public class RemoteControlComponent(PlayerInstance player) : BasePlayerComponent(player)
{
    /// <summary>SpecialNPCData key of the controlled FakePlayer. Zero means no remote control is active.</summary>
    public int RemoteControlledNpcId { get; set; }

    /// <summary>Sub-mission that activated the current remote control. Zero for scene/group graphs.</summary>
    public int RemoteControlSubMissionId { get; set; }

    /// <summary>Main mission owning the activation. Zero for scene/group graphs.</summary>
    public int RemoteControlMainMissionId { get; set; }

    /// <summary>Releases any active handover. Used for logout and full session teardown.</summary>
    public void ClearRemoteControl()
    {
        RemoteControlledNpcId = 0;
        RemoteControlSubMissionId = 0;
        RemoteControlMainMissionId = 0;
    }

    /// <summary>
    ///     Releases a handover only when it belongs to this main mission. Scene/group handovers (main id 0) and
    ///     handovers owned by another mission survive, so finishing or re-accepting one mission cannot clear a
    ///     newer handover started by its successors.
    /// </summary>
    public void ClearRemoteControl(int mainMissionId)
    {
        if (mainMissionId <= 0 || RemoteControlledNpcId == 0 || RemoteControlMainMissionId != mainMissionId) return;
        ClearRemoteControl();
    }
}
