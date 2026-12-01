using MemoryPack;

namespace March7thHoney.Data.Config.Task;

/// <summary>
///     Level-graph task that hands player control to the FakePlayer entity declared by a
///     <c>SpecialNPCData</c> row. The client owns the visual handover; the server keeps the
///     authoritative session state so the task is not skipped by level-graph dispatch.
/// </summary>
[MemoryPackable]
public partial class PlayerRemoteControlOtherEntity : TaskConfigInfo
{
    /// <summary>Key of the SpecialNPCData entry (FakePlayer prefab/config) taking control.</summary>
    public int SpecialNPCID { get; set; }

    /// <summary>Client-side hint: start the controlled entity at the local player position.</summary>
    public bool UseLocalPlayerPosition { get; set; }

    /// <summary>Client-side hint: restore the controlled entity position when control is returned.</summary>
    public bool RecoverControlEntityPosition { get; set; }

    /// <summary>Client-side hint: allow rush movement while controlling the entity.</summary>
    public bool SupportRush { get; set; }

    /// <summary>Client-side hint: stream the controlled entity position back to the server.</summary>
    public bool SyncPositionToServer { get; set; }
}
