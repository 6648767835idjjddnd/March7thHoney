using March7thHoney.Kcp;
using March7thHoney.Proto;

namespace March7thHoney.GameServer.Server.Packet.Send.StoryLine;

/// <summary>
///     Story Line trial avatar change notify (6207 in the current protocol). StarRail.proto declares
///     EDBMIFNEHHH (tag 12), OLPNMKAPDLP (tag 4) and ILIDIIGALKD (tag 3). The same tokens carry the
///     added ids, joined/left flag and removed ids in VirtualLineupTrialAvatarChangeScNotify; that shared
///     vocabulary is the basis for the roles used here, not an independently captured client trace of
///     this notify. No claim is made about how the client renders it.
/// </summary>
public class PacketStoryLineTrialAvatarChangeScNotify : BasePacket
{
    public PacketStoryLineTrialAvatarChangeScNotify(IEnumerable<int> added, IEnumerable<int> removed,
        bool joined) : base(CmdIds.StoryLineTrialAvatarChangeScNotify)
    {
        var proto = new StoryLineTrialAvatarChangeScNotify { OLPNMKAPDLP = joined };
        foreach (var id in added)
            if (id != 0)
                proto.EDBMIFNEHHH.Add((uint)id);
        foreach (var id in removed)
            if (id != 0)
                proto.ILIDIIGALKD.Add((uint)id);

        SetData(proto);
    }
}
