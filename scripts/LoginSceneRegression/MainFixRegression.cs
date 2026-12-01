using Google.Protobuf;
using March7thHoney.Data;
using March7thHoney.Database;
using March7thHoney.Database.Generated;
using March7thHoney.Database.Lineup;
using March7thHoney.Database.Player;
using March7thHoney.Database.Scene;
using March7thHoney.Database.TrainCakeCatch;
using March7thHoney.Enums.Item;
using March7thHoney.Enums.Mission;
using March7thHoney.Enums.Scene;
using March7thHoney.GameServer.Game.Avatar;
using March7thHoney.GameServer.Game.Mission;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Server.Packet;
using March7thHoney.GameServer.Server.Packet.Recv.Lineup;
using March7thHoney.GameServer.Server.Packet.Recv.PetMarble;
using March7thHoney.GameServer.Server.Packet.Recv.Player;
using March7thHoney.GameServer.Server.Packet.Send.Player;
using March7thHoney.GameServer.Server.Packet.Send.Item;
using March7thHoney.GameServer.Server.Packet.Send.PlayerBoard;
using March7thHoney.GameServer.Server.Packet.Recv.Raid;
using March7thHoney.GameServer.Server.Packet.Recv.RelicPreset;
using March7thHoney.GameServer.Server.Packet.Recv.Rogue;
using March7thHoney.GameServer.Server.Packet.Recv.Scene;
using March7thHoney.GameServer.Server.Packet.Recv.TrainCakeCatch;
using March7thHoney.GameServer.Server.Packet.Send.Avatar;
using March7thHoney.GameServer.Server.Packet.Send.Lineup;
using March7thHoney.Kcp;
using March7thHoney.Kcp.KcpSharp;
using March7thHoney.Proto;
using March7thHoney.Util;
using MemoryPack;
using Microsoft.Data.Sqlite;
using StoredLineup = March7thHoney.Database.Lineup.LineupInfo;

internal static class MainFixRegression
{
    public static async Task Run(string scratch, KcpConversation peer, Action<string, bool> check,
        Func<Func<Task>, Task<List<(ushort Id, byte[] Body)>>> capture)
    {
        var player = new PlayerInstance(60022);
        await player.InitializeAsync();
        var connection = new ProbeConnection(peer) { Player = player };
        player.Connection = connection;
        Task<List<(ushort Id, byte[] Body)>> Request(Handler handler, IMessage req) =>
            capture(() => handler.OnHandle(connection, [], req.ToByteArray()));
        T Response<T>(List<(ushort Id, byte[] Body)> frames, int id, MessageParser<T> parser) where T : IMessage<T> =>
            parser.ParseFrom(frames.Single(frame => frame.Id == id).Body);
        async Task<T> Stored<T>() where T : BaseDatabaseDataHelper
        {
            await using var db = new SqliteConnection($"Data Source={Path.Combine(scratch, "regression.db")}");
            await db.OpenAsync();
            return EntityStores.Map[typeof(T)].LoadAll(db).OfType<T>().Single(data => data.Uid == player.Uid);
        }

        // The 4.8 function-unlock arm is oneof field 15 (4.7 used 10, 4.6 used 1); 3 and 6 are the other two arms.
        var query = new CommonRogueQueryCsReq { AGFFNBFBHDL = { 3, 15, 6, 15, 999 } };
        var queryReply = Response(await Request(new HandlerCommonRogueQueryCsReq(), query),
            CmdIds.CommonRogueQueryScRsp, CommonRogueQueryScRsp.Parser);
        check("CommonRogueQuery uses the active unlock field 15 and preserves requested order and duplicates",
            CCKJAEDDDCL.BBEKBJPHEJKFieldNumber == 15 && CCKJAEDDDCL.MECOEFEJANEFieldNumber == 3 &&
            CCKJAEDDDCL.BMGOLFNGHGHFieldNumber == 6 && queryReply.LFLCDNGALME.Count == 5 &&
            queryReply.LFLCDNGALME[1].BBEKBJPHEJK?.LFCGPOKMJLC.Count == Enum.GetValues<MGJDNGHDIKG>().Length &&
            queryReply.LFLCDNGALME[3].BBEKBJPHEJK?.LFCGPOKMJLC.Count == Enum.GetValues<MGJDNGHDIKG>().Length &&
            new[] { 0, 2, 4 }.All(index => queryReply.LFLCDNGALME[index].KKNBOACNCONCase == CCKJAEDDDCL.KKNBOACNCONOneofCase.None));
        var emptyQuery = Response(await Request(new HandlerCommonRogueQueryCsReq(), new CommonRogueQueryCsReq()),
            CmdIds.CommonRogueQueryScRsp, CommonRogueQueryScRsp.Parser);
        check("empty CommonRogueQuery returns no invented branches", emptyQuery.LFLCDNGALME.Count == 0);

        var social = Response(await Request(new HandlerSocialPlayGetDataCsReq(), new SocialPlayGetDataCsReq()),
            CmdIds.SocialPlayGetDataScRsp, SocialPlayGetDataScRsp.Parser);
        var marble = Response(await Request(new HandlerPetMarbleGetDataCsReq(), new PetMarbleGetDataCsReq()),
            CmdIds.PetMarbleGetDataScRsp, PetMarbleGetDataScRsp.Parser);
        var cycle = Response(await Request(new HandlerPetMarbleGetCycleTrialPetsCsReq(), new PetMarbleGetCycleTrialPetsCsReq()),
            CmdIds.PetMarbleGetCycleTrialPetsScRsp, PetMarbleGetCycleTrialPetsScRsp.Parser);
        check("4.7 minigame data handlers return present nested data through real KCP requests",
            social.Retcode == 0 && social.ELDIONMAAHO != null && social.NDDJFLPBHBL != null && social.AKDPEJABLPI.Count == 0 &&
            marble.Retcode == 0 && marble.BJBJLBIOPKA != null && cycle.Retcode == 0 && cycle.ACCGIILHFKL != null);
        await SocialPlayRoomOwner(scratch, player, check, Request, Response);
        var branchless = ProtoPresence.FillEmptySubMessages(new CCKJAEDDDCL());
        check("empty-message presence helper leaves oneof choices unset",
            branchless.KKNBOACNCONCase == CCKJAEDDDCL.KKNBOACNCONOneofCase.None);
        HandlerManager.Init();
        check("new 4.7 handlers are registered by generated opcode dispatch",
            HandlerManager.GetHandler(CmdIds.MarkPresetLineupCsReq) is HandlerMarkPresetLineupCsReq &&
            HandlerManager.GetHandler(CmdIds.SocialPlayGetDataCsReq) is HandlerSocialPlayGetDataCsReq &&
            HandlerManager.GetHandler(CmdIds.PetMarbleGetDataCsReq) is HandlerPetMarbleGetDataCsReq &&
            HandlerManager.GetHandler(CmdIds.PetMarbleGetCycleTrialPetsCsReq) is HandlerPetMarbleGetCycleTrialPetsCsReq);

        // Legacy dictionary order need not equal team indexes; extra teams also contribute to Count.
        var data = player.LineupManager!.Data;
        var fifth = new StoredLineup { Name = "five", LeaderAvatarId = 1001, BaseAvatars = [new() { BaseAvatarId = 1001 }] };
        var extra = new StoredLineup { Name = "extra", LineupType = (int)ExtraLineupType.LineupChallenge, BaseAvatars = [] };
        data.Lineups.Clear();
        data.Lineups[11] = extra;
        data.Lineups[5] = fifth;
        data.Lineups[0] = new StoredLineup { Name = "", BaseAvatars = null };
        data.CurLineup = 3;
        data.CurExtraLineup = -1;
        player.Connection = null;
        player = new PlayerInstance(player.Data);
        await player.InitializeAsync();
        connection = new ProbeConnection(peer) { Player = player };
        player.Connection = connection;
        var all = GetAllLineupDataScRsp.Parser.ParseFrom(new PacketGetAllLineupDataScRsp(player).Data);
        check("legacy team gaps are padded by id and normal teams precede extra teams",
            Enumerable.Range(0, 9).All(data.Lineups.ContainsKey) && all.LineupList.Count == 10 &&
            all.LineupList.Take(9).Select(team => team.Index).SequenceEqual(Enumerable.Range(0, 9).Select(index => (uint)index)) &&
            all.LineupList[5].Name == "five" && all.LineupList[9].ExtraLineupType == ExtraLineupType.LineupChallenge &&
            data.Lineups[0].BaseAvatars != null);
        check("login repairs current empty normal team using the first playable saved team",
            data.CurLineup == 5 && ReferenceEquals(player.LineupManager!.GetCurLineup(), fifth));
        check("padding teams again preserves populated and virtual teams without creating duplicates",
            player.LineupManager!.GetAllLineup().Count == 10 && ReferenceEquals(data.Lineups[5], fifth) && ReferenceEquals(data.Lineups[11], extra));
        data.CurExtraLineup = 11;
        player.LineupManager.EnsurePlayableCurLineup();
        check("normal team fallback leaves an active virtual team selected", data.CurExtraLineup == 11);
        data.CurExtraLineup = -1;
        DatabaseHelper.Instance!.SaveDatabase();
        var favourite = Response(await Request(new HandlerMarkPresetLineupCsReq(), new MarkPresetLineupCsReq { Index = 5, IsFavourite = true }),
            CmdIds.SetTeamFavourite, SetTeamFavourite.Parser);
        check("favourite team answers the active commands 779 to 721 and marks the correct team",
            CmdIds.MarkPresetLineupCsReq == 779 && CmdIds.SetTeamFavourite == 721 && favourite.Retcode == 0 &&
            favourite.Index == 5 && favourite.IsFavourite && fifth.ToProto().IsFavourite);
        DatabaseHelper.Instance.SaveDatabase();
        check("favourite flag and repaired team indexes survive SQLite storage", (await Stored<LineupData>()).Lineups[5].IsFavourite &&
            (await Stored<LineupData>()).CurLineup == 5);
        var invalidFavourite = Response(await Request(new HandlerMarkPresetLineupCsReq(), new MarkPresetLineupCsReq { Index = uint.MaxValue, IsFavourite = true }),
            CmdIds.SetTeamFavourite, SetTeamFavourite.Parser);
        check("invalid favourite request cannot alter a real or virtual team", invalidFavourite.Retcode == (uint)Retcode.RetLineupNotExist &&
            fifth.IsFavourite && !extra.IsFavourite);
        await Request(new HandlerMarkPresetLineupCsReq(), new MarkPresetLineupCsReq { Index = 5, IsFavourite = false });
        DatabaseHelper.Instance.SaveDatabase();
        check("removing favourite persists without changing the team roster", !(await Stored<LineupData>()).Lineups[5].IsFavourite &&
            fifth.BaseAvatars!.Single().BaseAvatarId == 1001);
        var oldBytes = MemoryPackSerializer.Serialize(new PreFavouriteLineup { Name = "old", Mp = 3, BaseAvatars = [new() { BaseAvatarId = 1001 }] });
        var old = MemoryPackSerializer.Deserialize<StoredLineup>(oldBytes);
        check("pre-favourite MemoryPack contract loads with a default false flag",
            oldBytes[0] == 5 && old is { Name: "old", Mp: 3, IsFavourite: false } && old.BaseAvatars!.Single().BaseAvatarId == 1001);

        var hero = player.AvatarManager!.GetHero()!;
        player.Data.CurrentGender = Gender.Woman;
        hero.AvatarId = 8001;
        check("hero login normalization corrects mismatched gender and is idempotent",
            player.AvatarManager.NormalizeHeroCurPath() && hero.AvatarId == 8002 && player.Data.CurBasicType == 8002 &&
            !player.AvatarManager.NormalizeHeroCurPath());
        hero.AvatarId = 1001;
        player.AvatarManager.NormalizeHeroCurPath();
        var avatarReply = GetAvatarDataScRsp.Parser.ParseFrom(new PacketGetAvatarDataScRsp(player).Data);
        check("invalid hero current id falls back to an announced owned path",
            hero.AvatarId == 8002 && avatarReply.AvatarList.Single(avatar => avatar.BaseAvatarId == 8001).CurMultiPathAvatarType == 8002 &&
            avatarReply.AvatarPathDataInfoList.Any(path => path.AvatarId == 8002));
        player.Data.CurBasicType = 8001;
        check("hero repair also reconciles a stale player basic type with the existing path",
            player.AvatarManager.NormalizeHeroCurPath() && hero.AvatarId == 8002 && player.Data.CurBasicType == 8002);
        hero.PathInfos.Remove(8002);
        check("missing current hero path is recreated before client serialization",
            player.AvatarManager.NormalizeHeroCurPath() && hero.PathInfos.ContainsKey(8002));
        // Story prologue before the gender prompt: the opening mission runs and no team holds the Trailblazer.
        player.MissionManager!.Data.EnableMissionOverride = true;
        player.MissionManager.Data.SetMainMissionStatus(AvatarManager.OpeningMainMissionId, MissionPhaseEnum.Accept);
        var savedTeams = player.LineupManager!.GetAllLineup().ToDictionary(lineup => lineup, lineup => lineup.BaseAvatars?.ToList());
        foreach (var lineup in savedTeams.Keys) lineup.BaseAvatars?.RemoveAll(avatar => avatar.BaseAvatarId == 8001);
        hero.AvatarId = 8001;
        player.Data.CurBasicType = 8001;
        check("unselected story gender is not forced to the saved default gender",
            player.AvatarManager.IsHeroGenderPending && !player.AvatarManager.NormalizeHeroCurPath() && hero.AvatarId == 8001);
        var pendingAvatars = GetAvatarDataScRsp.Parser.ParseFrom(new PacketGetAvatarDataScRsp(player).Data);
        check("story login hides the Trailblazer and reports the gender unset until the prompt",
            !GetBasicInfoScRsp.Parser.ParseFrom(new PacketGetBasicInfoScRsp(player).Data).IsGenderSet &&
            pendingAvatars.AvatarList.All(avatar => avatar.BaseAvatarId != 8001) &&
            pendingAvatars.BasicTypeIdList.All(id => !TrailblazerAvatar.IsPath((int)id)) &&
            pendingAvatars.AvatarPathDataInfoList.All(path => !TrailblazerAvatar.IsPath((int)path.AvatarId)) &&
            GetLineupAvatarDataScRsp.Parser.ParseFrom(new PacketGetLineupAvatarDataScRsp(player).Data).AvatarDataList
                .All(avatar => !TrailblazerAvatar.IsPath((int)avatar.Id)));
        player.LineupManager.GetCurLineup()!.BaseAvatars!.Add(new LineupAvatarInfo { BaseAvatarId = 8001 });
        check("a Trailblazer already in a team stays visible when the prologue is replayed",
            !player.AvatarManager.IsHeroGenderPending);
        player.LineupManager.GetCurLineup()!.BaseAvatars!.RemoveAll(avatar => avatar.BaseAvatarId == 8001);
        player.MissionManager.Data.SetMainMissionStatus(AvatarManager.OpeningMainMissionId, MissionPhaseEnum.None);
        check("story mode outside the prologue (enabled on an existing save) keeps the Trailblazer visible",
            !player.AvatarManager.IsHeroGenderPending &&
            GetBasicInfoScRsp.Parser.ParseFrom(new PacketGetBasicInfoScRsp(player).Data).IsGenderSet);
        foreach (var (lineup, avatars) in savedTeams) lineup.BaseAvatars = avatars;
        player.MissionManager.Data.EnableMissionOverride = false;
        player.AvatarManager.NormalizeHeroCurPath();

        // The gender choice introduces the hidden Trailblazer once, with only the chosen path: the client keeps any
        // path it is shown for the session. /hero gender before the prompt must not show it early either.
        foreach (var (uid, gender, chosenPath) in new[] { (60043, Gender.Woman, 8002u), (60044, Gender.Man, 8001u) })
        {
            var story = new PlayerInstance(uid);
            await story.InitializeAsync();
            var storyConnection = new ProbeConnection(peer) { Player = story };
            story.Connection = storyConnection;
            story.MissionManager!.Data.EnableMissionOverride = true;
            story.MissionManager.Data.SetMainMissionStatus(AvatarManager.OpeningMainMissionId, MissionPhaseEnum.Accept);
            foreach (var lineup in story.LineupManager!.GetAllLineup())
                lineup.BaseAvatars?.RemoveAll(avatar => avatar.BaseAvatarId == 8001);
            story.AvatarManager!.GetHero()!.AvatarId = 8001;
            story.Data.CurBasicType = 8001;
            var early = await capture(() =>
                story.AvatarManager.SetHeroGender(gender == Gender.Woman ? Gender.Man : Gender.Woman).AsTask());
            var choice = await capture(() => new HandlerSetPlayerInfoCsReq().OnHandle(storyConnection, [],
                new SetPlayerInfoCsReq { IsModify = true, Nickname = "story", Gender = gender }.ToByteArray()));
            var heroSyncs = choice.Where(frame => frame.Id == CmdIds.PlayerSyncScNotify)
                .Select(frame => PlayerSyncScNotify.Parser.ParseFrom(frame.Body).AvatarSync)
                .Where(sync => sync?.AvatarList.Any(avatar => avatar.BaseAvatarId == 8001) == true).ToList();
            var heroPaths = heroSyncs.SelectMany(sync => sync.AvatarPathDataInfoList)
                .Select(path => path.AvatarId).Where(id => TrailblazerAvatar.IsPath((int)id));
            var afterChoice = GetAvatarDataScRsp.Parser.ParseFrom(new PacketGetAvatarDataScRsp(story).Data);
            check($"story gender choice ({gender}) introduces the Trailblazer once with only the chosen path",
                early.Count == 0 && choice.All(frame => frame.Id != CmdIds.AvatarPathChangedNotify) &&
                heroSyncs.Count == 1 && heroPaths.SequenceEqual([chosenPath]) && !story.AvatarManager.IsHeroGenderPending &&
                afterChoice.AvatarList.Single(avatar => avatar.BaseAvatarId == 8001).CurMultiPathAvatarType == chosenPath);
        }

        var relicExcel = GameData.RelicConfigData.Values.First(relic => GameData.ItemConfigData.ContainsKey(relic.ID) &&
            GameData.RelicMainAffixData.ContainsKey(relic.MainAffixGroup) && GameData.RelicSubAffixData.ContainsKey(relic.SubAffixGroup));
        var relic = (await player.InventoryManager!.AddItem(relicExcel.ID, 1, false, sync: false, returnRaw: true))!;
        DatabaseHelper.MarkDirty(player.Uid);
        DatabaseHelper.Instance.SaveDatabase();
        var addReq = new RelicPresetAddPlanCsReq { AvatarId = 1001, Name = "owned", RelicIds = { (uint)relic.UniqueId, 0 } };
        var added = Response(await Request(new HandlerRelicPresetAddPlanCsReq(), addReq), CmdIds.RelicPresetAddPlanScRsp, RelicPresetAddPlanScRsp.Parser);
        var planId = added.RelicPlan?.UniqueId ?? 0;
        check("relic preset accepts owned relics and empty slots using the 4.7 handler",
            added.Retcode == 0 && planId > 0 && added.RelicPlan!.RelicIds.SequenceEqual(addReq.RelicIds));
        DatabaseHelper.Instance.SaveDatabase();
        check("valid relic preset creation alone marks data for SQLite persistence",
            (await Stored<March7thHoney.Database.Inventory.InventoryData>()).RelicPresetPlans[(int)planId].Name == "owned");
        foreach (var (name, avatarId, ids) in new (string, uint, uint[])[]
        {
            ("unowned avatar", 999999, [(uint)relic.UniqueId]),
            ("empty list", 1001, []),
            ("unowned relic", 1001, [uint.MaxValue]),
            ("mixed valid and invalid relics", 1001, [(uint)relic.UniqueId, uint.MaxValue])
        })
        {
            var count = player.InventoryManager.Data.RelicPresetPlans.Count;
            var request = new RelicPresetAddPlanCsReq { AvatarId = avatarId, Name = "invalid" };
            request.RelicIds.AddRange(ids);
            var rejected = Response(await Request(new HandlerRelicPresetAddPlanCsReq(), request), CmdIds.RelicPresetAddPlanScRsp, RelicPresetAddPlanScRsp.Parser);
            check("relic preset rejects " + name + " without creating state", rejected.Retcode == (uint)Retcode.RetReqParaInvalid &&
                player.InventoryManager.Data.RelicPresetPlans.Count == count);
        }
        foreach (var req in new[]
        {
            new RelicPresetUpdatePlanCsReq { UniqueId = planId },
            new RelicPresetUpdatePlanCsReq { UniqueId = planId, RelicList = new HPPOINFLEPJ() },
            new RelicPresetUpdatePlanCsReq { UniqueId = planId, RelicList = new HPPOINFLEPJ { RelicIds = { uint.MaxValue } } }
        })
        {
            var rejected = Response(await Request(new HandlerRelicPresetUpdatePlanCsReq(), req), CmdIds.RelicPresetUpdatePlanScRsp, RelicPresetUpdatePlanScRsp.Parser);
            check("invalid relic preset update preserves the stored loadout", rejected.Retcode != 0 &&
                player.InventoryManager.Data.RelicPresetPlans[(int)planId].Name == "owned" &&
                player.InventoryManager.Data.RelicPresetPlans[(int)planId].RelicIds.SequenceEqual(new[] { relic.UniqueId, 0 }));
        }
        await Request(new HandlerRelicPresetUpdatePlanCsReq(), new RelicPresetUpdatePlanCsReq { UniqueId = planId, Name = "renamed" });
        DatabaseHelper.Instance.SaveDatabase();
        check("relic preset rename alone persists with unchanged relic references",
            (await Stored<March7thHoney.Database.Inventory.InventoryData>()).RelicPresetPlans[(int)planId].Name == "renamed");
        await Request(new HandlerRelicPresetDeletePlanCsReq(), new RelicPresetDeletePlanCsReq { ONIAFLNBNPN = planId });
        DatabaseHelper.Instance.SaveDatabase();
        check("relic preset deletion alone persists", !(await Stored<March7thHoney.Database.Inventory.InventoryData>()).RelicPresetPlans.ContainsKey((int)planId));

        // Missing config/record and stale return entrance must all release the player.
        var raid = player.RaidManager!.Data;
        const int absentRaid = 999999;
        async Task SeedOrphan(int oldEntry, RaidStatus status = RaidStatus.Doing)
        {
            await capture(async () => await player.TryEnterScene(101010102, 0, false));
            raid.CurRaidId = absentRaid;
            raid.CurRaidWorldLevel = 0;
            raid.RaidRecordDatas[absentRaid] = new() { [0] = new RaidRecord
            {
                RaidId = absentRaid, Status = status, OldEntryId = oldEntry,
                OldPos = new(111, 222, 333), OldRot = new(0, 90000, 0)
            } };
            player.LineupManager!.SetExtraLineup(ExtraLineupType.LineupHeliobus, [1001]);
        }
        await SeedOrphan(101010102);
        var leaveFrames = await Request(new HandlerLeaveRaidCsReq(), new LeaveRaidCsReq { RaidId = absentRaid, IsSave = true });
        check("leaving a config-less raid returns to saved entrance and releases its virtual team",
            raid.CurRaidId == 0 && raid.CurRaidWorldLevel == 0 && !raid.RaidRecordDatas.ContainsKey(absentRaid) &&
            player.Data.EntryId == 101010102 && player.Data.Pos!.X == 111 && data.CurExtraLineup == -1 &&
            leaveFrames.Any(frame => frame.Id == CmdIds.LeaveRaidScRsp));
        var repeatLeave = await Request(new HandlerLeaveRaidCsReq(), new LeaveRaidCsReq { RaidId = absentRaid });
        check("repeated leave request is ACK-only after raid release", repeatLeave.Select(frame => frame.Id)
            .SequenceEqual(new[] { (ushort)CmdIds.LeaveRaidScRsp }));
        await SeedOrphan(0, RaidStatus.Finish);
        await Request(new HandlerLeaveRaidCsReq(), new LeaveRaidCsReq { RaidId = absentRaid, IsSave = true });
        check("finished orphan raid with invalid return point falls back to default spawn",
            raid.CurRaidId == 0 && !raid.RaidRecordDatas.ContainsKey(absentRaid) && player.Data.EntryId == PlayerInstance.DefaultSpawnEntryId);
        raid.CurRaidId = absentRaid;
        raid.CurRaidWorldLevel = 4;
        await Request(new HandlerLeaveRaidCsReq(), new LeaveRaidCsReq { RaidId = absentRaid, IsSave = true });
        check("missing raid record cannot trap the leave request", raid.CurRaidId == 0 && raid.CurRaidWorldLevel == 0 &&
            player.Data.EntryId == PlayerInstance.DefaultSpawnEntryId);
        await SeedOrphan(101010102);
        await capture(async () => await player.RaidManager.OnLogin());
        check("login abandons a raid removed from resource tables before the saved scene loads",
            raid.CurRaidId == 0 && !raid.RaidRecordDatas.ContainsKey(absentRaid) && data.CurExtraLineup == -1 &&
            player.Data.EntryId == 101010102 && player.Data.Pos!.X == 111);
        var raidEntrance = GameData.MapEntranceData.Values.First(entrance =>
            GameData.MazePlaneData.GetValueOrDefault(entrance.PlaneID)?.PlaneType == PlaneTypeEnum.Raid);
        await SeedOrphan(raidEntrance.ID);
        await Request(new HandlerLeaveRaidCsReq(), new LeaveRaidCsReq { RaidId = absentRaid, IsSave = true });
        check("a stale raid return entrance cannot re-enter a run after release", raid.CurRaidId == 0 &&
            player.Data.EntryId == PlayerInstance.DefaultSpawnEntryId);
        player.Data.PlaneId = raidEntrance.PlaneID;
        player.Data.FloorId = raidEntrance.FloorID;
        player.Data.EntryId = raidEntrance.ID;
        raid.CurRaidId = absentRaid;
        await capture(async () => await player.OnLogin());
        check("login with a lost raid record loads a playable fallback scene", raid.CurRaidId == 0 &&
            player.SceneInstance?.EntryId == PlayerInstance.DefaultSpawnEntryId);
        player.Data.PlaneId = raidEntrance.PlaneID;
        player.Data.FloorId = raidEntrance.FloorID;
        player.Data.EntryId = raidEntrance.ID;
        player.StoryLineManager!.StoryLineData.CurStoryLineId = 1;
        await capture(async () => await player.RaidManager.OnLogin());
        check("raid login recovery leaves a story-owned location intact", player.Data.EntryId == raidEntrance.ID);
        player.StoryLineManager.StoryLineData.CurStoryLineId = 0;
        var validConfig = GameData.RaidConfigData.Values.First();
        raid.CurRaidId = validConfig.RaidID;
        raid.CurRaidWorldLevel = validConfig.HardLevel;
        raid.RaidRecordDatas[validConfig.RaidID] = new() { [validConfig.HardLevel] = new RaidRecord
            { RaidId = validConfig.RaidID, WorldLevel = validConfig.HardLevel, Status = RaidStatus.Doing,
                OldEntryId = 101010102, OldPos = new(111, 222, 333), OldRot = new() } };
        var validResume = await capture(async () => await player.RaidManager.OnLogin());
        check("valid raid remains resumable and announces its existing record", raid.CurRaidId == validConfig.RaidID &&
            validResume.Any(frame => frame.Id == CmdIds.RaidInfoNotify && RaidInfoNotify.Parser.ParseFrom(frame.Body).RaidId == validConfig.RaidID));
        await Request(new HandlerLeaveRaidCsReq(), new LeaveRaidCsReq { RaidId = (uint)validConfig.RaidID, IsSave = true });
        check("leaving a valid raid with save retains its resumable record and returns outside",
            raid.CurRaidId == 0 && raid.RaidRecordDatas[validConfig.RaidID].ContainsKey(validConfig.HardLevel) &&
            raid.RaidRecordDatas[validConfig.RaidID][validConfig.HardLevel].Status == RaidStatus.Doing &&
            player.Data.EntryId == 101010102);
        check("reset raid notify carries an empty item list", RaidInfoNotify.Parser.ParseFrom(
            new March7thHoney.GameServer.Server.Packet.Send.Raid.PacketRaidInfoNotify().Data).ItemList != null);
        if (GameData.MainMissionData.ContainsKey(1054705) && GameData.SubMissionInfoData.ContainsKey(105470508))
        {
            var cancelPlayer = new PlayerInstance(60946);
            await cancelPlayer.InitializeAsync();
            cancelPlayer.Connection = new ProbeConnection(peer) { Player = cancelPlayer };
            var mm = cancelPlayer.MissionManager!;
            mm.Data.EnableMissionOverride = true;
            mm.Data.SetMainMissionStatus(1054705, MissionPhaseEnum.Accept);
            mm.Data.SetSubMissionStatus(105470507, MissionPhaseEnum.Finish);
            mm.Data.SetSubMissionStatus(105470508, MissionPhaseEnum.Accept);
            mm.Data.SetSubMissionStatus(105470523, MissionPhaseEnum.Accept);
            await mm.HandleTalkStr("Mission_105470508");
            check("delSubMission cancels 105470523 without running its teleport or follow-up branch",
                mm.GetSubMissionStatus(105470508) == MissionPhaseEnum.Finish &&
                mm.GetSubMissionStatus(105470523) == MissionPhaseEnum.Cancel &&
                mm.GetSubMissionStatus(105470516) == MissionPhaseEnum.None &&
                cancelPlayer.Data.FloorId == 10502001);
            await mm.HandleTalkStr("Mission_105470536");
            check("cancelled sub-mission 105470523 does not resurrect when subsequent sub-missions finish",
                mm.GetSubMissionStatus(105470523) == MissionPhaseEnum.Cancel);
            cancelPlayer.Connection = null;
        }
        if (GameData.MapEntranceData.ContainsKey(2056101))
        {
            await player.EnterSceneByEntranceId(2056101, 0, 0, false);
            if (player.SceneInstance is { FloorId: 20561001 } scene20561 &&
                scene20561.FloorInfo?.Groups.TryGetValue(4, out var g4) == true &&
                g4.PropList.Any(p => p.ID == 300002 && p.HasEditorOnlyLevelGraph()))
            {
                var g4Props = scene20561.GetEntitiesInGroup<March7thHoney.GameServer.Game.Scene.Entity.EntityProp>(4);
                check("20561001 G4 DesignerBackup prop 300002 is excluded while normal prop 300001 loads",
                    g4Props.All(p => p.InstId != 300002) && g4Props.Any(p => p.InstId == 300001));
            }
        }
        if (GameData.MapEntranceData.ContainsKey(40571001) &&
            GameData.SubMissionInfoData.ContainsKey(105470307))
        {
            player.RaidManager!.Data.CurRaidId = 40571;
            player.MissionManager!.Data.EnableMissionOverride = true;
            player.MissionManager.Data.SetMainMissionStatus(1054703, MissionPhaseEnum.Accept);
            player.MissionManager.Data.SetSubMissionStatus(105470307, MissionPhaseEnum.Accept);
            await player.EnterSceneByEntranceId(40571001, 0, 0, false);
            var g5Loaded = player.SceneInstance!.Groups.Contains(5);
            await player.BattleManager!.StartStage(20571084);
            var battleStageId = player.BattleInstance?.StageId ?? 0;
            player.BattleInstance = null;
            player.RaidManager.Data.CurRaidId = 0;
            check("40571001 G5 loads for 105470307 and StartStage(20571084) resolves StageWin 20571085x",
                g5Loaded && battleStageId.ToString().StartsWith("20571085"));
        }
        {
            // Synthetic rows: event 99000015 has its own stage and also equals the PlaneEvent key of event
            // 9900001 at world level 5; event 99000020 is only reachable through its PlaneEvent row.
            const int collidingEvent = 99000015, otherStage = 99000016, planeOnlyEvent = 99000020;
            GameData.StageConfigData[collidingEvent] = new March7thHoney.Data.Excel.StageConfigExcel { StageID = collidingEvent };
            GameData.StageConfigData[otherStage] = new March7thHoney.Data.Excel.StageConfigExcel { StageID = otherStage };
            GameData.PlaneEventData[collidingEvent] = new March7thHoney.Data.Excel.PlaneEventExcel
                { EventID = 9900001, WorldLevel = 5, StageID = otherStage };
            GameData.PlaneEventData[planeOnlyEvent * 10] = new March7thHoney.Data.Excel.PlaneEventExcel
                { EventID = planeOnlyEvent, WorldLevel = 0, StageID = otherStage };
            check("StartStage keeps the direct StageConfig lookup ahead of a colliding PlaneEvent key",
                March7thHoney.GameServer.Game.Battle.BattleManager.TryResolveStartStage(collidingEvent, 0,
                    out var directStage) && directStage?.StageID == collidingEvent);
            check("StartStage still falls back to PlaneEvent when no StageConfig key matches",
                March7thHoney.GameServer.Game.Battle.BattleManager.TryResolveStartStage(planeOnlyEvent, 0,
                    out var planeStage) && planeStage?.StageID == otherStage);
            GameData.StageConfigData.Remove(collidingEvent);
            GameData.StageConfigData.Remove(otherStage);
            GameData.PlaneEventData.Remove(collidingEvent);
            GameData.PlaneEventData.Remove(planeOnlyEvent * 10);
        }
        if (GameData.MapEntranceData.ContainsKey(40571002) &&
            GameData.SubMissionInfoData.TryGetValue(105470310, out var raidTransferSub))
        {
            player.RaidManager!.Data.CurRaidId = 40571;
            player.MissionManager!.Data.EnableMissionOverride = true;
            player.MissionManager.Data.SetMainMissionStatus(1054703, MissionPhaseEnum.Accept);
            player.MissionManager.Data.SetSubMissionStatus(105470310, MissionPhaseEnum.Accept);
            var raidTransferTask = raidTransferSub.SubMissionTaskInfo?.OnStartSequece
                .SelectMany(x => x.TaskList)
                .FirstOrDefault(x => x.Type == "RPG.GameCore.RaidSceneTransfer");
            if (raidTransferTask != null)
                await player.TaskManager!.LevelTask.RaidSceneTransfer(raidTransferTask, raidTransferSub);
            check("RaidSceneTransfer moves player to target raid floor 40571002 and finishes 105470310",
                raidTransferTask != null && player.Data.FloorId == 40571002 &&
                player.MissionManager.GetSubMissionStatus(105470310) == MissionPhaseEnum.Finish);
            player.RaidManager.Data.CurRaidId = 0;
            // A saved leave keeps the sub-mission running outside the raid; the transfer must then stay put
            // instead of loading a raid floor without a raid.
            player.MissionManager.Data.SetSubMissionStatus(105470310, MissionPhaseEnum.Accept);
            await player.EnterScene(PlayerInstance.DefaultSpawnEntryId, 0, false);
            var floorOutsideRaid = player.Data.FloorId;
            if (raidTransferTask != null)
                await player.TaskManager!.LevelTask.RaidSceneTransfer(raidTransferTask, raidTransferSub);
            check("RaidSceneTransfer does nothing while no raid is active",
                player.Data.FloorId == floorOutsideRaid &&
                player.MissionManager.GetSubMissionStatus(105470310) == MissionPhaseEnum.Accept);
            player.MissionManager.Data.SetSubMissionStatus(105470310, MissionPhaseEnum.Finish);
        }
        if (GameData.RaidConfigData.ContainsKey(4057300) &&
            GameData.MainMissionData.ContainsKey(1054705) &&
            GameData.MainMissionData.ContainsKey(1054708))
        {
            var raidPlayer = new PlayerInstance(60947);
            await raidPlayer.InitializeAsync();
            raidPlayer.Connection = new ProbeConnection(peer) { Player = raidPlayer };
            var mm = raidPlayer.MissionManager!;
            mm.Data.EnableMissionOverride = true;
            mm.Data.SetMainMissionStatus(1054705, MissionPhaseEnum.Accept);
            mm.Data.SetSubMissionStatus(105470534, MissionPhaseEnum.Accept);
            mm.Data.SetSubMissionStatus(105470535, MissionPhaseEnum.Accept);
            var raidRec = await raidPlayer.RaidManager!.EnterRaid(40573, 0);
            await mm.HandleTalkStr("Mission_105470801");
            await mm.HandleTalkStr("Mission_105470802");
            await raidPlayer.RaidManager.LeaveRaid(false);
            check("leaving finished Raid 40573 clears CurRaidId and immediately settles 105470534 & 105470535",
                raidRec != null && raidPlayer.RaidManager.Data.CurRaidId == 0 &&
                mm.GetSubMissionStatus(105470534) == MissionPhaseEnum.Finish &&
                mm.GetSubMissionStatus(105470535) == MissionPhaseEnum.Finish);
            raidPlayer.Connection = null;
        }
        check("TeleportRotatableRegion mission finish action handler is registered",
            MissionManager.ActionHandlers.ContainsKey(FinishActionTypeEnum.TeleportRotatableRegion));
        check("SetCustomValue mission finish action handler is registered",
            MissionManager.ActionHandlers.ContainsKey(FinishActionTypeEnum.SetCustomValue));
        var tpEntry = GameData.MapEntranceData.ContainsKey(2056101) ? 2056101 : PlayerInstance.DefaultSpawnEntryId;
        var tpGroup = tpEntry == 2056101 ? 360 : 0;
        var tpAnchor = tpEntry == 2056101 ? 1 : 0;
        await MissionManager.ActionHandlers[FinishActionTypeEnum.TeleportRotatableRegion]
            .OnHandle([tpEntry, tpGroup, tpAnchor, 0, 0], [], player);
        check("TeleportRotatableRegion moves player to target entrance", player.Data.EntryId == tpEntry);
        if (GameData.MainMissionData.TryGetValue(1054707, out var m1054707) && m1054707.MissionInfo != null)
        {
            player.MissionManager!.Data.EnableMissionOverride = true;
            player.MissionManager.Data.SetMainMissionStatus(1054707, MissionPhaseEnum.Accept);
            await player.MissionManager.HandleFinishAction(m1054707.MissionInfo, 105470711);
            check("SetCustomValue finish action stores MCV_BallCheckpoint=1 on main 1054707",
                player.MissionManager.Data.MainMissionCustomValues.TryGetValue(1054707, out var cvList) &&
                cvList.Any(x => x.Key == "MCV_BallCheckpoint" && x.CustomValue == 1));
        }
        if (GameData.SubMissionInfoData.ContainsKey(105470503))
        {
            player.MissionManager!.Data.EnableMissionOverride = true;
            player.MissionManager.Data.SetMainMissionStatus(1054705, MissionPhaseEnum.Accept);
            player.MissionManager.Data.SetSubMissionStatus(105470503, MissionPhaseEnum.Accept);
            await player.MessageManager!.FinishPerformSection(1508701);
            check("FinishPerformSection completes standalone IsPerformMessage sub-mission 105470503 (1508701)",
                player.MissionManager.GetSubMissionStatus(105470503) == MissionPhaseEnum.Finish);
            var performItem = GameData.MessageSectionConfigData.TryGetValue(1508701, out var performConfig)
                ? performConfig.StartMessageItemIDList.FirstOrDefault()
                : 0;
            if (performItem > 0)
            {
                await player.MessageManager.FinishPerformSection(1508701, [performItem, performItem]);
                await player.MessageManager.FinishPerformSection(1508701, [performItem]);
                check("a resent FinishPerformSection does not repeat the confirmed history",
                    player.MessageManager.GetMessageSectionData(1508701)?.ConfirmedItemIds
                        .Count(id => id == performItem) == 1);
            }
        }
        var idleSection = GameData.MessageSectionConfigData.Values.FirstOrDefault(section =>
            !section.IsPerformMessage && player.MessageManager!.GetMessageSectionData(section.ID) == null);
        if (idleSection != null)
        {
            await player.MessageManager!.FinishPerformSection(idleSection.ID);
            await player.MessageManager.FinishPerformSection(999999999);
            check("FinishPerformSection does not fabricate an ordinary or unknown section",
                player.MessageManager.GetMessageSectionData(idleSection.ID) == null &&
                player.MessageManager.GetMessageSectionData(999999999) == null);
        }
        if (GameData.SubMissionInfoData.ContainsKey(105470507))
        {
            player.MissionManager!.Data.EnableMissionOverride = true;
            player.MissionManager.Data.SetMainMissionStatus(1054705, MissionPhaseEnum.Accept);
            player.MissionManager.Data.SetSubMissionStatus(105470507, MissionPhaseEnum.Accept);
            var talkReq = new FinishTalkMissionCsReq { TalkStr = "Mission_105470507", SubMissionId = 0 };
            talkReq.CustomValueList.Add(new MissionCustomValue { Index = 1, BGDFHBAANLB = "FareWellChoice", CustomValue = 1 });
            await new March7thHoney.GameServer.Server.Packet.Recv.Mission.HandlerFinishTalkMissionCsReq()
                .OnHandle(connection, [], talkReq.ToByteArray());
            var statusReq = new GetMissionStatusCsReq();
            statusReq.MainMissionIdList.Add(1054705);
            var statusRsp = GetMissionStatusScRsp.Parser.ParseFrom(
                new March7thHoney.GameServer.Server.Packet.Send.Mission.PacketGetMissionStatusScRsp(statusReq, player).Data);
            var sceneMission = player.MissionManager.BuildSceneMissionInfo(
                player.SceneInstance?.FloorInfo, player.SceneInstance?.FloorId ?? 0);
            check("FinishTalkMissionCsReq(SubMissionId=0) stores CustomValueList and GetMissionStatus/SceneMissionInfo ship it",
                player.MissionManager.GetSubMissionStatus(105470507) == MissionPhaseEnum.Finish &&
                statusRsp.MainMissionMcvList.Any(m => m.MainMissionId == 1054705 &&
                    m.CustomValueList.CustomValueList.Any(v => v.BGDFHBAANLB == "FareWellChoice" && v.CustomValue == 1)) &&
                sceneMission.JLMGBADJBKN.Any(m => m.MainMissionId == 1054705));
        }
        if (GameData.MapEntranceData.ContainsKey(2057101) &&
            GameData.SubMissionInfoData.TryGetValue(105470106, out var fdSub))
        {
            player.MissionManager!.Data.EnableMissionOverride = true;
            player.MissionManager.Data.SetMainMissionStatus(1054701, MissionPhaseEnum.Accept);
            player.MissionManager.Data.SetSubMissionStatus(105470106, MissionPhaseEnum.Accept);
            await player.EnterSceneByEntranceId(2057101, 0, 0, false);
            var fdEntryPipe = player.SceneInstance!.GetEntitiesInGroup<March7thHoney.GameServer.Game.Scene.Entity.EntityProp>(134)
                .FirstOrDefault(prop => prop.InstId == 300001);
            var fdExitPipe = player.SceneInstance.GetEntitiesInGroup<March7thHoney.GameServer.Game.Scene.Entity.EntityProp>(134)
                .FirstOrDefault(prop => prop.InstId == 300002);
            check("running FiveDim mission 105470106 auto-opens G134 entry pipe 300001 without opening exit pipe 300002",
                fdEntryPipe?.State == PropStateEnum.Open && fdExitPipe?.State != PropStateEnum.Open);
            await player.SceneInstance.UpdateGroupProperty(134, "LG_110001_Finish", 2, false);
            check("a level-graph group property write (callEvent: false) does not evaluate sub-mission 105470106",
                player.MissionManager.GetSubMissionStatus(105470106) == MissionPhaseEnum.Accept);
            await player.SceneInstance.UpdateGroupProperty(134, "LG_110001_Finish", 2);
            check("FiveDimFinish sub-mission 105470106 completes when LG_110001_Finish reaches 2",
                fdSub.SubMissionInfo != null &&
                player.MissionManager.GetSubMissionStatus(105470106) == MissionPhaseEnum.Finish);
        }
        if (GameData.MapEntranceData.ContainsKey(2057201) &&
            GameData.SubMissionInfoData.ContainsKey(105470609))
        {
            player.MissionManager!.Data.EnableMissionOverride = true;
            player.MissionManager.Data.SetMainMissionStatus(1054706, MissionPhaseEnum.Accept);
            player.MissionManager.Data.SetSubMissionStatus(105470609, MissionPhaseEnum.Accept);
            await player.EnterSceneByEntranceId(2057201, 0, 0, false);
            var fsv20572 = player.SceneInstance!.BuildClientFloorSavedData();
            await player.SceneInstance.UpdateGroupProperty(14, "CrystalBall_State_GP", 1);
            check("20572001 exposes zero-default FSVs and CrystalBall_State_GP syncs FSV_StageState_01 to finish 105470609",
                fsv20572.ContainsKey("FSV_CrystalBallCanUse") && fsv20572.ContainsKey("FSV_StageState_01") &&
                player.SceneInstance.GetFloorSavedValue("FSV_StageState_01") == 1 &&
                player.MissionManager.GetSubMissionStatus(105470609) == MissionPhaseEnum.Finish);
            if (GameData.SubMissionInfoData.ContainsKey(105470618))
            {
                player.MissionManager.Data.SetSubMissionStatus(105470618, MissionPhaseEnum.Accept);
                await player.MissionManager.EnsureRunningFiveDimEntryPropsOpen();
                var musicPipe = player.SceneInstance.GetEntitiesInGroup<March7thHoney.GameServer.Game.Scene.Entity.EntityProp>(9)
                    .FirstOrDefault(prop => prop.InstId == 300001);
                await player.SceneInstance.UpdateGroupProperty(9, "LG_110001_MusicLevelFinished", 1);
                check("105470618 opens 20572001 G9 music pipe 300001 and finishes via LG_110001_MusicLevelFinished",
                    musicPipe?.State == PropStateEnum.Open &&
                    player.MissionManager.GetSubMissionStatus(105470618) == MissionPhaseEnum.Finish);
            }
        }
        player.Connection = null;

        await HeadFrameDisplay(scratch, peer, check, capture);
    }

    /// <summary>
    ///     Head-frame display switch. UpdatePlayerSetting oneof 1600 and PlayerSettingInfo field 11 both mean "hidden"
    ///     (the client sets IsDisplayHeadFrame to the negated value), and the client only offers the switch when a
    ///     HeadIconFrame item is in the bag. Hiding blanks the frame for other players, not on the player's own board.
    /// </summary>
    // Room owner uids come from the client, so naming an unknown uid must neither save nor cache a record for it.
    private static async Task SocialPlayRoomOwner(string scratch, PlayerInstance player, Action<string, bool> check,
        Func<Handler, IMessage, Task<List<(ushort Id, byte[] Body)>>> request,
        Func<List<(ushort Id, byte[] Body)>, int, MessageParser<SocialPlayPreCheckEnterRoomScRsp>, SocialPlayPreCheckEnterRoomScRsp> response)
    {
        async Task<bool> HasStoredCakeData(int uid)
        {
            await using var db = new SqliteConnection($"Data Source={Path.Combine(scratch, "regression.db")}");
            await db.OpenAsync();
            return EntityStores.Map[typeof(TrainCakeCatchData)].LoadAll(db).Any(data => data.Uid == uid);
        }

        async Task<SocialPlayPreCheckEnterRoomScRsp> PreCheck(uint ownerUid) =>
            response(await request(new HandlerPreCheckEnterRoomReq(), new SocialPlayPreCheckEnterRoomCsReq { TeleportId = ownerUid }),
                CmdIds.SocialPlayPreCheckEnterRoomScRsp, SocialPlayPreCheckEnterRoomScRsp.Parser);

        var manager = player.TrainCakeCatchManager!;
        var rejected = true;
        foreach (var unknownUid in new uint[] { 1_999_999_001, 3_900_000_001 })
        {
            var reply = await PreCheck(unknownUid);
            rejected &= reply.Retcode == (uint)Retcode.RetFriendPlayerNotFound && manager.PendingRoomOwnerUid == null &&
                        !DatabaseHelper.UidInstanceMap.ContainsKey(unchecked((int)unknownUid)) &&
                        !await HasStoredCakeData(unchecked((int)unknownUid));
        }
        check("social-play pre-check rejects an unknown room owner uid without saving or caching a record for it", rejected);

        var enterFrames = await request(new HandlerEnterSceneCsReq(), new EnterSceneCsReq
        {
            SceneIdentifier = new SceneIdentifier { TeleportInfo = new TeleportInfo { TeleportId = 1_999_999_002, Reason = 2 } }
        });
        var enter = EnterSceneScRsp.Parser.ParseFrom(enterFrames.Single(frame => frame.Id == CmdIds.EnterSceneScRsp).Body);
        check("social-play EnterScene rejects an unknown room owner uid without joining or caching a room",
            enter.Retcode == (uint)Retcode.RetFriendPlayerNotFound && manager.CurrentRoomOwnerUid == null &&
            manager.PendingRoomOwnerUid == null && !DatabaseHelper.UidInstanceMap.ContainsKey(1_999_999_002));

        const int offlineOwnerUid = 60_097;
        DatabaseHelper.SaveInstance(new PlayerData { Uid = offlineOwnerUid, Name = "offline owner" });
        var offline = await PreCheck(offlineOwnerUid);
        check("social-play pre-check for an offline account reads an unsaved default room view",
            offline.Retcode == 0 && offline.CMHKFNFKGOI > 0 && manager.PendingRoomOwnerUid == offlineOwnerUid &&
            DatabaseHelper.Instance!.GetInstance<TrainCakeCatchData>(offlineOwnerUid) == null &&
            !await HasStoredCakeData(offlineOwnerUid));
        manager.LeaveSocialPlayRoom();
    }

    private static async Task HeadFrameDisplay(string scratch, KcpConversation peer, Action<string, bool> check,
        Func<Func<Task>, Task<List<(ushort Id, byte[] Body)>>> capture)
    {
        var frames = GameData.ItemConfigData.Values.Where(item => item.ItemSubType == ItemSubTypeEnum.HeadIconFrame)
            .Select(item => (uint)item.ID).Order().Take(2).ToList();
        check("cache carries at least two head-frame items", frames.Count == 2);
        if (frames.Count < 2) return;

        var player = new PlayerInstance(60028);
        await player.InitializeAsync();
        var connection = new ProbeConnection(peer) { Player = player };
        player.Connection = connection;
        var bag = player.InventoryManager!;
        int Owned(uint id) => bag.GetItem((int)id)?.Count ?? 0;
        uint SeenByOthers() => player.Data.ToSimpleProto(FriendOnlineStatus.Online).HeadFrameInfo?.HeadFrameItemId ?? 0;
        uint SeenInDetail() => player.Data.ToDetailProto().HeadFrameInfo?.HeadFrameItemId ?? 0;
        uint OwnBoard() => GetPlayerBoardDataScRsp.Parser.ParseFrom(new PacketGetPlayerBoardDataScRsp(player).Data)
            .HeadFrameInfo?.HeadFrameItemId ?? 0;
        bool HiddenAtLogin() => GetBasicInfoScRsp.Parser.ParseFrom(new PacketGetBasicInfoScRsp(player).Data)
            .PlayerSettingInfo?.BOMGNMDOGLM == true;
        async Task<UpdatePlayerSettingScRsp> Setting(UpdatePlayerSetting setting)
        {
            var sent = await capture(() => new HandlerUpdatePlayerSettingCsReq().OnHandle(connection, [],
                new UpdatePlayerSettingCsReq { PlayerSetting = setting }.ToByteArray()));
            return UpdatePlayerSettingScRsp.Parser.ParseFrom(
                sent.Single(frame => frame.Id == CmdIds.UpdatePlayerSettingScRsp).Body);
        }

        var granted = await capture(async () => await HeadFrameService.Grant(player, frames[0], long.MaxValue));
        check("granting a head frame puts one item in the bag and syncs it to the client",
            Owned(frames[0]) == 1 && granted.Any(frame => frame.Id == CmdIds.PlayerSyncScNotify &&
                PlayerSyncScNotify.Parser.ParseFrom(frame.Body).MaterialList.Any(item => item.Tid == frames[0])));
        await capture(async () => await HeadFrameService.Grant(player, frames[0], long.MaxValue));
        check("granting the same head frame again does not add a second item", Owned(frames[0]) == 1);
        check("a head frame is shown by default: login setting, other players and the own board",
            !player.Data.PrivacySettings.HideHeadFrame && !HiddenAtLogin() && SeenByOthers() == frames[0] &&
            SeenInDetail() == frames[0] && OwnBoard() == frames[0]);

        // The client reads the expiry as a seconds timestamp through xLua, which rejects integers past 2^53
        // ("beyond double int limits" aborted the head-icon page); it also expires a frame item sent with 0.
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        const long luaIntegerLimit = 1L << 53;
        bool Readable(long seconds) => seconds > now && seconds <= luaIntegerLimit &&
                                       seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds();
        var boardExpiry = GetPlayerBoardDataScRsp.Parser.ParseFrom(new PacketGetPlayerBoardDataScRsp(player).Data)
            .HeadFrameInfo.HeadFrameExpireTime;
        check("a frame stored with the old long.MaxValue expiry reaches the client as a readable future timestamp",
            player.Data.HeadFrame.HeadFrameExpireTime == long.MaxValue && Readable(boardExpiry) &&
            player.Data.ToSimpleProto(FriendOnlineStatus.Online).HeadFrameInfo.HeadFrameExpireTime == boardExpiry);
        var bagList = GetBagScRsp.Parser.ParseFrom(new PacketGetBagScRsp(player).Data).MaterialList;
        check("the head-frame item in the bag carries the frame's expiry while other materials keep none",
            bagList.Single(item => item.Tid == frames[0]).ExpireTime == (ulong)boardExpiry &&
            bagList.Where(item => item.Tid != frames[0] && !frames.Contains(item.Tid)).All(item => item.ExpireTime == 0));

        var hide = await Setting(new UpdatePlayerSetting { BOMGNMDOGLM = true });
        check("hiding the head frame echoes oneof 1600 and is sent back at login",
            hide.PlayerSetting?.BKAGLMFNKKACase == UpdatePlayerSetting.BKAGLMFNKKAOneofCase.BOMGNMDOGLM &&
            hide.PlayerSetting.BOMGNMDOGLM && player.Data.PrivacySettings.HideHeadFrame && HiddenAtLogin());
        check("a hidden head frame is blanked for other players but stays worn and on the own board",
            SeenByOthers() == 0 && SeenInDetail() == 0 && OwnBoard() == frames[0] &&
            player.Data.HeadFrame.HeadFrameId == frames[0] && Owned(frames[0]) == 1);
        await Setting(new UpdatePlayerSetting { NJAKOMDMFJD = true });
        check("another player setting leaves the head-frame switch alone", player.Data.PrivacySettings.HideHeadFrame);
        await capture(async () => await HeadFrameService.Grant(player, frames[1], long.MaxValue));
        check("a head frame granted while hidden is worn but stays hidden",
            player.Data.PrivacySettings.HideHeadFrame && SeenByOthers() == 0 && OwnBoard() == frames[1] &&
            Owned(frames[1]) == 1);

        DatabaseHelper.Instance!.SaveDatabase();
        await using (var db = new SqliteConnection($"Data Source={Path.Combine(scratch, "regression.db")}"))
        {
            await db.OpenAsync();
            var stored = EntityStores.Map[typeof(PlayerData)].LoadAll(db).OfType<PlayerData>()
                .Single(data => data.Uid == player.Uid);
            check("the hidden head-frame switch survives SQLite storage", stored.PrivacySettings.HideHeadFrame);
        }

        var show = await Setting(new UpdatePlayerSetting { BOMGNMDOGLM = false });
        check("showing the head frame again restores it for other players",
            show.PlayerSetting?.BKAGLMFNKKACase == UpdatePlayerSetting.BKAGLMFNKKAOneofCase.BOMGNMDOGLM &&
            !player.Data.PrivacySettings.HideHeadFrame && !HiddenAtLogin() && SeenByOthers() == frames[1]);

        var oldBlob = MemoryPackSerializer.Serialize(new PreHeadFramePrivacySettings
            { DisplayActiveState = false, DisplayCollection = false });
        check("a privacy-settings blob saved before the switch loads with the head frame shown",
            MemoryPackSerializer.Deserialize<PrivacySettingsPb>(oldBlob) is
            {
                HideHeadFrame: false, DisplayChallengeLineup: true, DisplayActiveState: false,
                DisplayRecentlyState: true, DisplayBattleRecord: true, DisplayCollection: false
            });

        // Old saves wore a frame without owning the item; login adds it so the client offers the switch.
        player.Data.HeadFrame = new PlayerHeadFrameInfo { HeadFrameId = frames[0], HeadFrameExpireTime = long.MaxValue };
        bag.Data.MaterialItems.RemoveAll(item => item.ItemId == frames[0]);
        await capture(async () => await player.OnLogin());
        check("login puts the worn head frame of an old save into the bag", Owned(frames[0]) == 1);
        await capture(async () => await player.OnLogin());
        check("a second login does not add the worn head frame twice", Owned(frames[0]) == 1);
        player.Connection = null;
    }
}

// Independent copy of the five-member privacy contract saved before the head-frame switch existed.
[MemoryPackable]
internal partial class PreHeadFramePrivacySettings
{
    public bool DisplayChallengeLineup { get; set; } = true;
    public bool DisplayActiveState { get; set; } = true;
    public bool DisplayRecentlyState { get; set; } = true;
    public bool DisplayBattleRecord { get; set; } = true;
    public bool DisplayCollection { get; set; } = true;
}

// Independent copy of the old five-member wire contract; does not derive its fixture from the new model.
[MemoryPackable]
internal partial class PreFavouriteLineup
{
    public string? Name { get; set; }
    public int LineupType { get; set; }
    public int LeaderAvatarId { get; set; }
    public List<LineupAvatarInfo>? BaseAvatars { get; set; }
    public int Mp { get; set; } = 5;
}
