using March7thHoney.Data;
using March7thHoney.Data.Activity;
using March7thHoney.Data.Excel;
using March7thHoney.Database;
using March7thHoney.Enums.Mission;
using March7thHoney.GameServer.Game.Mission;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.Kcp;
using March7thHoney.Proto;

namespace March7thHoney.GameServer.Server.Packet.Send.Mission;

public class PacketGetMissionDataScRsp : BasePacket
{
    public PacketGetMissionDataScRsp(PlayerInstance player) : base(CmdIds.GetMissionDataScRsp)
    {
        var storedTrackId = player.MissionManager!.Data.TrackingMainMissionId;
        var trackMissionId = storedTrackId;
        if (trackMissionId <= 0 || player.MissionManager.GetMainMissionStatus(trackMissionId) != MissionPhaseEnum.Accept)
            // Same auto-select rule as UpdateTrackMainMissionCsReq: never land on a hidden
            // Branch/Gap transition mission, and follow NextTrackMainMission after a beat closes.
            trackMissionId = player.MissionManager.ResolveTrackingMainMissionId(0);
        if (trackMissionId != storedTrackId)
        {
            // This query path was the only assignment that skipped persistence. The response below
            // already carries the resolved id, so no extra tracker response is needed here.
            player.MissionManager.Data.TrackingMainMissionId = trackMissionId;
            DatabaseHelper.MarkDirty(player.Uid);
        }

        var proto = new GetMissionDataScRsp
        {
            TrackMissionId = (uint)trackMissionId
        };

        var preparedMainIds = player.MissionManager.Data.PreparedMainMissionIds ?? [];
        // With nothing tracked, official still sends the anchor of a Prepared frontier main, without a
        // track id, so the client can point at the locked quest it selects locally.
        var anchorMainId = trackMissionId > 0 ? trackMissionId : preparedMainIds.FirstOrDefault();
        var anchorSubMissionId = player.MissionManager.GetTrackMissionAnchorSubMissionId(anchorMainId);
        if (anchorSubMissionId > 0) proto.GKFPKBGJBGN = (uint)anchorSubMissionId;

        proto.FinishedMainMissionIdList.AddRange(player.MissionManager.Data.FinishedMainMissionIds
            .Concat(player.B51RacingManager?.CompletedMainMissionIDs ?? [])
            .Where(x => x > 0)
            .Select(x => (uint)x)
            .Distinct());

        foreach (var mission in GameData.MainMissionData.Keys)
            if (player.MissionManager!.GetMainMissionStatus(mission) == MissionPhaseEnum.Accept)
            {
                var mainMission = new MainMission
                {
                    Id = (uint)mission,
                    Status = MissionStatus.MissionDoing
                };
                MissionSyncBuilder.FillMainCustomValues(mainMission,
                    player.MissionManager.GetMainMissionCustomValues(mission));
                proto.MainMissionList.Add(mainMission);
            }

        // Prepared mains ride the same list, and their opener subs ride mission_list as Prepared: the
        // client builds a quest row from its subs, so a main without one shows no locked entry.
        var preparedSubIds = new List<int>();
        foreach (var mission in preparedMainIds)
        {
            if (!GameData.MainMissionData.TryGetValue(mission, out var preparedMain)) continue;
            var mainMission = new MainMission
            {
                Id = (uint)mission,
                Status = MissionStatus.MissionPrepared
            };
            MissionSyncBuilder.FillMainCustomValues(mainMission,
                player.MissionManager.GetMainMissionCustomValues(mission));
            proto.MainMissionList.Add(mainMission);
            preparedSubIds.AddRange(preparedMain.MissionInfo?.StartSubMissionList.Where(id => id > 0) ?? []);
        }

        foreach (var mission in GameData.SubMissionInfoData.Keys.Concat(GameData.SubMissionData.Keys)
                     .Concat(MechCraftResourceCatalog.BlockingSubMissionIDs)
                     .Append(MechCraftResourceCatalog.TutorialSubMissionID).Where(id => id > 0).Distinct())
        {
            var isCompletedActivityMission = player.MechCraftManager?.IsCompletedSubMission(mission) == true ||
                player.B51RacingManager?.IsCompletedSubMission(mission) == true;
            if (isCompletedActivityMission || player.MissionManager!.GetSubMissionStatus(mission) == MissionPhaseEnum.Accept)
                proto.MissionList.Add(new Proto.Mission
                {
                    Id = (uint)mission,
                    Status = isCompletedActivityMission ? MissionStatus.MissionFinish : MissionStatus.MissionDoing,
                    Progress = (uint)player.MissionManager!.GetMissionProgress(mission)
                });
        }

        foreach (var mission in preparedSubIds.Distinct())
            proto.MissionList.Add(new Proto.Mission
            {
                Id = (uint)mission,
                Status = MissionStatus.MissionPrepared
            });

        SetData(proto);
    }
}
