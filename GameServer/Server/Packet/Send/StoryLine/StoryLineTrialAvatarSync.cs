using March7thHoney.Data;

namespace March7thHoney.GameServer.Server.Packet.Send.StoryLine;

/// <summary>
///     Single source of truth for the trial avatars a Story Line advertises to the client.
///     The info notify and the info response must agree: both read the same config row for the
///     current line.
/// </summary>
internal static class StoryLineTrialAvatarSync
{
    public static IReadOnlyList<uint> InitTrialAvatarIds(int storyLineId)
    {
        if (!GameData.StroyLineTrialAvatarDataData.TryGetValue(storyLineId, out var excel) || excel == null)
            return [];

        return excel.InitTrialAvatarList?.Select(id => (uint)id).ToList() ?? [];
    }
}
