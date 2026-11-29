using MemoryPack;
using March7thHoney.Database.Lineup;
using March7thHoney.Util;

namespace March7thHoney.Database.Quests;

[DbTable("StoryLineData")]
public class StoryLineData : BaseDatabaseDataHelper
{
    public int CurStoryLineId { get; set; }

    public int OldPlaneId { get; set; }
    public int OldFloorId { get; set; }
    public int OldEntryId { get; set; }

    public Position OldPos { get; set; } = new();

    public Position OldRot { get; set; } = new();

    public Dictionary<int, StoryLineInfo> RunningStoryLines { get; set; } = []; // finished one will be deleted

    // A finished line has no running record, but its begin sub-mission can be reset by a forced
    // re-accept. Keep a completion marker so automatic evaluation cannot resurrect it and teleport the
    // player to its initial entrance. An explicit EnterStoryLine clears the marker and re-enters it.
    public HashSet<int> CompletedStoryLineIds { get; set; } = [];
}

[MemoryPackable]
public partial class StoryLineInfo
{
    public int StoryLineId { get; set; }

    // Save Data
    public int SavedPlaneId { get; set; }
    public int SavedFloorId { get; set; }
    public int SavedEntryId { get; set; }
    public Position SavedPos { get; set; } = new();
    public Position SavedRot { get; set; } = new();
    public List<LineupAvatarInfo> Lineup { get; set; } = [];
}
