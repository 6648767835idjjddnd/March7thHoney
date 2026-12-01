using March7thHoney.Enums.Mission;
using March7thHoney.GameServer.Server.Packet.Send.Mission;
using March7thHoney.Kcp;
using March7thHoney.Proto;

namespace March7thHoney.GameServer.Server.Packet.Recv.Mission;

[Opcode(CmdIds.FinishCosumeItemMissionCsReq)]
public class HandlerFinishCosumeItemMissionCsReq : Handler<FinishCosumeItemMissionCsReq>
{
    protected override async Task OnHandle(Connection connection, PlayerInstance player, FinishCosumeItemMissionCsReq req)
    {
        var manager = player.MissionManager;
        var mission = manager?.GetSubMissionInfo((int)req.SubMissionId);
        // Materials are a completion cost. Validate the running state before touching the inventory,
        // otherwise a repeated request silently consumes items again and still returns success.
        if (mission == null || manager == null ||
            manager.GetSubMissionStatus((int)req.SubMissionId) != MissionPhaseEnum.Accept)
        {
            await connection.SendPacket(new PacketFinishCosumeItemMissionScRsp(req.SubMissionId,
                Retcode.RetMissionNotDoing));
            return;
        }

        foreach (var param in mission.ParamItemList ?? [])
            await player.InventoryManager!.RemoveItem(param.ItemID, param.ItemNum);

        await player.MissionManager!.FinishSubMission((int)req.SubMissionId);

        await connection.SendPacket(new PacketFinishCosumeItemMissionScRsp(req.SubMissionId));
    }
}
