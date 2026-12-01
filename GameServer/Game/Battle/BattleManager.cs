using March7thHoney.Data;
using March7thHoney.Data.Excel;
using March7thHoney.Database.Avatar;
using March7thHoney.Database.Inventory;
using March7thHoney.Enums.Item;
using March7thHoney.Enums.Mission;
using March7thHoney.GameServer.Game.Friend;
using March7thHoney.GameServer.Game.GridFight;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Game.Scene;
using March7thHoney.GameServer.Game.Scene.Entity;
using March7thHoney.GameServer.Server.Packet.Send.Battle;
using March7thHoney.GameServer.Server.Packet.Send.Lineup;
using March7thHoney.GameServer.Server.Packet.Send.Scene;
using March7thHoney.Proto;
using March7thHoney.Util;

namespace March7thHoney.GameServer.Game.Battle;

public class BattleManager(PlayerInstance player) : BasePlayerManager(player)
{
    /// <summary>Lets every game mode that can own a battle adjust it before it is sent to the client.</summary>
    private void NotifyBattleStart(BattleInstance battleInstance)
    {
        Player.ChallengeManager!.ChallengeInstance?.OnBattleStart(battleInstance);
        Player.RogueManager?.OnBattleStart(battleInstance);
        Player.RogueTournManager?.OnBattleStart(battleInstance);
        Player.RogueMagicManager?.OnBattleStart(battleInstance);
        Player.ChessRogueManager?.OnBattleStart(battleInstance);
        Player.QuestManager!.OnBattleStart(battleInstance);
    }

    public StageConfigExcel? NextBattleStageConfig { get; set; }
    public List<int> NextBattleMonsterIds { get; set; } = [];

    public async ValueTask<BattleInstance?> StartBattle(BaseGameEntity attackEntity,
        List<BaseGameEntity> targetEntityList,
        bool isSkill)
    {
        if (Player.BattleInstance != null) return Player.BattleInstance;
        var targetList = new List<EntityMonster>();
        var avatarList = new List<AvatarSceneInfo>();
        var propList = new List<EntityProp>();
        Player.SceneInstance!.AvatarInfo.TryGetValue(attackEntity.EntityId, out var castAvatar);

        if (castAvatar != null)
        {
            foreach (var entity in targetEntityList)
                switch (entity)
                {
                    case EntityMonster monster:
                        targetList.Add(monster);
                        break;
                    case EntityProp prop:
                        propList.Add(prop);
                        break;
                }
        }
        else
        {
            var isAmbushed =
                targetEntityList.Any(entity => Player.SceneInstance!.AvatarInfo.ContainsKey(entity.EntityId));

            if (!isAmbushed) return null;

            var monsterEntity = Player.SceneInstance!.Entities[attackEntity.EntityId];
            if (monsterEntity is EntityMonster monster) targetList.Add(monster);
        }

        if (targetList.Count == 0 && propList.Count == 0) return null;

        foreach (var prop in propList)
        {
            await Player.SceneInstance!.RemoveEntity(prop);
            if (prop.Excel.IsMpRecover)
            {
                await Player.LineupManager!.GainMp(2, true, SyncLineupReason.SyncReasonMpAddPropHit);
            }
            else if (prop.Excel.IsHpRecover)
            {
                Player.LineupManager!.GetCurLineup()!.Heal(GameConstants.PROP_HP_RECOVER, false);
                await Player.SendPacket(new PacketSyncLineupNotify(Player.LineupManager!.GetCurLineup()!));
            }
            else if (prop.PropInfo.Name == "SpeedDestruct")
            {
                var avatar = Player.SceneInstance!.AvatarInfo.Values.ToList().RandomElement();
                await avatar.AddBuff(new SceneBuff(SceneCompatRules.SpeedDestructBuffId, 1, -1,
                    SceneCompatRules.SpeedDestructBuffDurationSec));
            }
            else
            {
                await Player.InventoryManager!.HandlePlaneEvent(prop.PropInfo.EventID);
            }

        }

        if (targetList.Count > 0)
        {
            var triggerBattle = targetList.Any(target => target.IsAlive);

            if (!triggerBattle) return null;

            BattleInstance battleInstance =
                new(Player, Player.LineupManager!.GetCurLineup()!, targetList.Where(x => x.IsAlive).ToList())
                {
                    WorldLevel = Player.Data.WorldLevel
                };

            if (NextBattleStageConfig != null)
            {
                battleInstance =
                    new BattleInstance(Player, Player.LineupManager!.GetCurLineup()!, [NextBattleStageConfig])
                    {
                        WorldLevel = Player.Data.WorldLevel
                    };
                NextBattleStageConfig = null;
            }

            avatarList.AddRange(Player.LineupManager!.GetCurLineup()!.BaseAvatars!
                .Select(item =>
                    Player.SceneInstance!.AvatarInfo.Values.FirstOrDefault(x =>
                        x.AvatarInfo.BaseAvatarId == item.BaseAvatarId))
                .OfType<AvatarSceneInfo>());

            MazeBuff? mazeBuff = null;
            if (castAvatar != null)
            {
                var index = battleInstance.Lineup.BaseAvatars!.FindIndex(x =>
                    x.BaseAvatarId == castAvatar.AvatarInfo.BaseAvatarId);
                GameData.AvatarConfigData.TryGetValue(castAvatar.AvatarInfo.AvatarId, out var avatarExcel);
                if (avatarExcel != null)
                {
                    mazeBuff = new MazeBuff((int)avatarExcel.DamageType, 1, index);
                    mazeBuff.DynamicValues.Add("SkillIndex", isSkill ? 2 : 1);
                }
            }
            else
            {
                mazeBuff = new MazeBuff(GameConstants.AMBUSH_BUFF_ID, 1, -1)
                {
                    WaveFlag = 1
                };
            }

            if (mazeBuff != null && mazeBuff.BuffID != 0) // avoid adding a buff with ID 0
                battleInstance.Buffs.Add(mazeBuff);

            battleInstance.AvatarInfo = avatarList;

            var gmSpawnLevel = ApplyGmSpawnLoadout(battleInstance, targetList.Where(x => x.IsAlive));

            // call battle start
            NotifyBattleStart(battleInstance);

            // A mode's own level override (challenge/rogue) always wins over the /spawn lvN request.
            if (gmSpawnLevel > 0 && battleInstance.CustomLevel == 0) battleInstance.CustomLevel = gmSpawnLevel;

            Player.BattleInstance = battleInstance;


            return battleInstance;
        }

        return null;
    }

    /// <summary>
    ///     Copies the /spawn custom battle carried by GM-spawned monsters onto the battle. A battle is one
    ///     encounter, so the first monster that sets a field supplies it for the whole fight.
    /// </summary>
    /// <returns>The requested battle level, applied by the caller only when no mode set its own.</returns>
    private static int ApplyGmSpawnLoadout(BattleInstance battle, IEnumerable<EntityMonster> monsters)
    {
        var level = 0;
        foreach (var monster in monsters)
        {
            if (!monster.IsGmSpawned) continue;

            if (battle.CustomWaves is not { Count: > 0 } && monster.CustomBattleWaves is { Count: > 0 } waves)
                battle.CustomWaves = waves.Select(wave => wave.ToList()).ToList();
            if (battle.CustomHp == 0 && monster.CustomBattleHp > 0) battle.CustomHp = monster.CustomBattleHp;
            if (level == 0 && monster.CustomLevel > 0) level = monster.CustomLevel;
        }

        return level;
    }

    public async ValueTask StartStage(int eventId)
    {
        if (Player.BattleInstance != null)
        {
            await Player.SendPacket(new PacketSceneEnterStageScRsp(Player.BattleInstance));
            return;
        }

        // Fixed-level trials resolve the stage at world level 0. World-level-scaled story
        // trials (IsUseWorldLevel) keep the player's own world level.
        var resolveLevel = Player.LineupManager!.StageResolveWorldLevel();
        var stageConfig = ResolveStageForEvent(eventId, resolveLevel);
        if (stageConfig == null)
        {
            await Player.SendPacket(new PacketSceneEnterStageScRsp());
            return;
        }

        if (NextBattleStageConfig != null)
        {
            stageConfig = NextBattleStageConfig;
            NextBattleStageConfig = null;
        }

        BattleInstance battleInstance = new(Player, Player.LineupManager!.GetCurLineup()!, [stageConfig])
        {
            WorldLevel = Player.Data.WorldLevel,
            EventId = eventId
        };

        var avatarList = Player.LineupManager!.GetCurLineup()!.BaseAvatars!.Select(item =>
                Player.SceneInstance!.AvatarInfo.Values.FirstOrDefault(x => x.AvatarInfo.BaseAvatarId == item.BaseAvatarId))
            .OfType<AvatarSceneInfo>().ToList();

        battleInstance.AvatarInfo = avatarList;

        // call battle start
        NotifyBattleStart(battleInstance);

        Player.BattleInstance = battleInstance;


        await Player.SendPacket(new PacketSceneEnterStageScRsp(battleInstance));
        Player.SceneInstance?.OnEnterStage();
    }

    /// <summary>
    ///     Stage for an event id passed to StartStage. The two direct StageConfig keys keep their priority:
    ///     PlaneEvent rows are keyed by EventID * 10 + WorldLevel, so an event id can equal the key of an
    ///     unrelated plane event, and looking that table up first would start the other event's stage.
    /// </summary>
    public static bool TryResolveStartStage(int eventId, int resolveLevel, out StageConfigExcel? stage)
    {
        if (GameData.StageConfigData.TryGetValue(eventId, out stage)) return true;
        if (GameData.StageConfigData.TryGetValue(eventId * 10 + resolveLevel, out stage)) return true;
        return TryResolveStageFromEvent(eventId, resolveLevel, out stage);
    }

    private StageConfigExcel? ResolveStageForEvent(int eventId, int resolveLevel)
    {
        if (TryResolveStartStage(eventId, resolveLevel, out var stageConfig) && stageConfig != null)
            return stageConfig;

        var floorInfo = Player.SceneInstance?.FloorInfo;
        var floorId = Player.SceneInstance?.FloorId ?? 0;
        if (floorInfo == null || Player.MissionManager == null) return null;

        foreach (var sub in Player.MissionManager.GetRunningSubMissionList())
        {
            if (sub.FinishType != MissionFinishTypeEnum.StageWin || sub.ParamInt1 <= 0) continue;
            if (sub.LevelFloorID != 0 && sub.LevelFloorID != floorId) continue;
            if (sub.GroupIDList == null || !sub.GroupIDList.Any(gid =>
                    floorInfo.Groups.TryGetValue(gid, out var g) && g.RelatedBattleId.Contains(eventId)))
                continue;

            if (TryResolveStartStage(sub.ParamInt1, resolveLevel, out stageConfig) && stageConfig != null)
                return stageConfig;
        }

        return null;
    }

    public async ValueTask<BattleInstance?> StartCocoonStage(int cocoonId, int wave, int worldLevel)
    {
        if (Player.BattleInstance != null) return null;

        if (Player.CalyxOverrideManager?.IsActive == true)
            return await Player.CalyxOverrideManager.BuildOverrideBattle(cocoonId, wave, worldLevel);

        GameData.CocoonConfigData.TryGetValue(cocoonId * 100 + worldLevel, out var config);
        if (config == null) return null;

        wave = Math.Max(wave, 1);

        var cost = config.StaminaCost * wave;
        if (Player.Data.Stamina < cost) return null;

        List<StageConfigExcel> stageConfigExcels = [];
        for (var i = 0; i < wave; i++)
        {
            var stageId = config.StageIDList.RandomElement();
            GameData.StageConfigData.TryGetValue(stageId, out var stageConfig);
            if (stageConfig == null) continue;

            stageConfigExcels.Add(stageConfig);
        }

        if (stageConfigExcels.Count == 0) return null;

        BattleInstance battleInstance = new(Player, Player.LineupManager!.GetCurLineup()!, stageConfigExcels)
        {
            StaminaCost = cost,
            WorldLevel = config.WorldLevel,
            CocoonWave = wave,
            CocoonId = cocoonId,
            MappingInfoId = config.MappingInfoID
        };

        if (NextBattleStageConfig != null)
        {
            battleInstance = new BattleInstance(Player, Player.LineupManager!.GetCurLineup()!, [NextBattleStageConfig])
            {
                WorldLevel = Player.Data.WorldLevel
            };
            NextBattleStageConfig = null;
        }

        var avatarList = Player.LineupManager!.GetCurLineup()!.BaseAvatars!.Select(item =>
                Player.SceneInstance!.AvatarInfo.Values.FirstOrDefault(x => x.AvatarInfo.BaseAvatarId == item.BaseAvatarId))
            .OfType<AvatarSceneInfo>().ToList();

        battleInstance.AvatarInfo = avatarList;

        Player.BattleInstance = battleInstance;
        Player.QuestManager!.OnBattleStart(battleInstance);

        await ValueTask.CompletedTask;
        return battleInstance;
    }

    public async ValueTask<BattleInstance?> StartFarmElementStage(FarmElementConfigExcel config)
    {
        if (Player.BattleInstance != null) return null;
        if (Player.Data.Stamina < config.StaminaCost) return null;

        GameData.StageConfigData.TryGetValue(config.StageID, out var stageConfig);
        if (stageConfig == null) return null;

        BattleInstance battleInstance = new(Player, Player.LineupManager!.GetCurLineup()!, [stageConfig])
        {
            StaminaCost = config.StaminaCost,
            WorldLevel = config.WorldLevel,
            CocoonWave = 1,
            MappingInfoId = config.MappingInfoID
        };

        var avatarList = Player.LineupManager!.GetCurLineup()!.BaseAvatars!.Select(item =>
                Player.SceneInstance!.AvatarInfo.Values.FirstOrDefault(x => x.AvatarInfo.BaseAvatarId == item.BaseAvatarId))
            .OfType<AvatarSceneInfo>().ToList();

        battleInstance.AvatarInfo = avatarList;

        Player.BattleInstance = battleInstance;
        Player.QuestManager!.OnBattleStart(battleInstance);

        await ValueTask.CompletedTask;
        return battleInstance;
    }

    public (Retcode, BattleInstance?) StartBattleCollege(int collegeId)
    {
        if (Player.BattleInstance != null) return (Retcode.RetInBattleNow, null);

        GameData.BattleCollegeConfigData.TryGetValue(collegeId, out var config);
        if (config == null) return (Retcode.RetFail, null);

        var stageId = config.StageID;

        GameData.StageConfigData.TryGetValue(stageId, out var stageConfig);
        if (stageConfig == null) return (Retcode.RetStageConfigNotExist, null);

        BattleInstance battleInstance = new(Player, Player.LineupManager!.GetCurLineup()!, [stageConfig])
        {
            WorldLevel = Player.Data.WorldLevel,
            CollegeConfigExcel = config,
            AvatarInfo = []
        };

        // call battle start
        Player.ChallengeManager!.ChallengeInstance?.OnBattleStart(battleInstance);
        Player.RogueTournManager?.OnBattleStart(battleInstance);
        Player.QuestManager!.OnBattleStart(battleInstance);

        Player.BattleInstance = battleInstance;

        return (Retcode.RetSucc, battleInstance);
    }

    public async ValueTask EndBattle(PVEBattleResultCsReq req)
    {

        if (Player.BattleInstance == null)
        {
            await Player.SendPacket(new PacketPVEBattleResultScRsp());
            return;
        }

        Player.BattleInstance.BattleEndStatus = req.EndStatus;
        var battle = Player.BattleInstance;
        var updateStatus = true;
        var teleportToAnchor = false;
        var isActiveFarmBattle = false;
        var minimumHp = 0;
        var dropItems = new List<ItemData>();
        if (battle.GridFightContext != null || battle.HasActivityLineup)
            updateStatus = false;
        else switch (req.EndStatus)
        {
            case BattleEndStatus.BattleEndWin:
                if (battle.EntityMonsters.Count == 0)
                    battle.EntityMonsters = ResolveSceneMonstersByStageId(battle.StageId);

                // Drops
                var farmEntityId = (int)Player.ActiveFarmElementEntityId;
                isActiveFarmBattle = farmEntityId != 0 &&
                                     battle.EntityMonsters.Any(monster => monster.EntityId == farmEntityId);
                foreach (var monster in battle.EntityMonsters)
                {
                    // A Divergent Universe room pays the run currency, never the open-world drop table.
                    if (battle.IsTournRogue)
                    {
                        await Player.SceneInstance!.RemoveEntity(monster);
                        continue;
                    }

                    var keepInScene = farmEntityId != 0 && monster.EntityId == farmEntityId;
                    dropItems.AddRange(await monster.Kill(false, removeFromScene: !keepInScene));
                }
                // Spend stamina
                if (battle.StaminaCost > 0) await Player.SpendStamina(battle.StaminaCost);
                // A won calyx pays 50 Trailblaze EXP after the stamina and before the drops (official wire). Only
                // the calyx value is measured; Cavern / Echo of War / Stagnant Shadow pay nothing here.
                if (battle.CocoonId > 0 &&
                    GameData.CocoonConfigData.TryGetValue(battle.CocoonId * 100 + battle.WorldLevel,
                        out var calyx) && calyx.CocoonType == CocoonTypeEnum.TYPE_NORMAL)
                    await Player.InventoryManager!.AddItem((int)VirtualItemEnum.PlayerExp, CalyxClearExp);
                break;
            case BattleEndStatus.BattleEndLose:
                // Set avatar hp to 20% if the player's party is downed
                minimumHp = GameConstants.REVIVE_HP;
                teleportToAnchor = true;
                break;
            default:
                teleportToAnchor = true;
                if (battle.CocoonWave > 0) teleportToAnchor = false;
                updateStatus = false;
                break;
        }

        if (battle.CalyxOverride?.HasLineupOverride == true || battle.HasActivityLineup)
            updateStatus = false;

        if (updateStatus)
        {
            var lineup = Player.LineupManager!.GetCurLineup()!;
            // Update battle status
            foreach (var avatar in req.Stt.BattleAvatarList)
            {
                BaseAvatarInfo? avatarInstance = Player.AvatarManager!.GetFormalAvatar((int)avatar.Id);
                var prop = avatar.AvatarStatus;
                var curHp = (int)Math.Max(Math.Round(prop.LeftHp / prop.MaxHp * GameConstants.FULL_HP), minimumHp);
                // The client reports energy units (e.g. 45 of 120); stored SP is a 0..10000 ratio.
                var curSp = prop.MaxSp > 0
                    ? (int)Math.Round(prop.LeftSp / prop.MaxSp * 10000)
                    : (int)(prop.LeftSp * 100);
                if (avatarInstance == null)
                {
                    avatarInstance = Player.AvatarManager!.GetTrialAvatar((int)avatar.Id);
                    avatarInstance?.SetCurHp(curHp, lineup.LineupType != 0);
                    avatarInstance?.SetCurSp(curSp, lineup.LineupType != 0);
                }
                else
                {
                    avatarInstance.SetCurHp(curHp, lineup.LineupType != 0);
                    avatarInstance.SetCurSp(curSp, lineup.LineupType != 0);
                }
            }

            if (!lineup.IsExtraLineup()) await RepointDeadLeader(lineup);
            await Player.SendPacket(new PacketSyncLineupNotify(lineup));
        }

        if (teleportToAnchor)
        {
            var anchorProp = Player.SceneInstance?.GetNearestSpring(long.MaxValue);
            if (anchorProp != null)
            {
                var anchor = Player.SceneInstance?.FloorInfo?.GetAnchorInfo(
                    anchorProp.PropInfo.AnchorGroupID,
                    anchorProp.PropInfo.AnchorID
                );
                if (anchor != null) await Player.MoveTo(anchor.ToPositionProto());
            }
        }
        else if (isActiveFarmBattle && Player.FarmElementReturnPos != null)
        {
            await Player.MoveTo(Player.FarmElementReturnPos, Player.FarmElementReturnRot ?? Player.Data.Rot!);
        }

        // call battle end
        battle.MonsterDropItems = dropItems;
        battle.BattleResult = req;

        Player.BattleInstance = null;

        if (battle.GridFightContext != null && Player.GridFightManager != null)
        {
            await Player.GridFightManager.EndBattle(battle, req);
            Player.GridFightManager.Persist();
        }

        // A fight made only of /spawn monsters reuses real group/instance/stage IDs; it must not finish missions.
        if (!battle.IsGmSpawnedEncounter)
            battle.OnBattleEnd += Player.MissionManager!.OnBattleFinish;
        // Support reward: a won Calyx, Stagnant Shadow or raid stage credits the support's owner.
        if (!battle.IsGmSpawnedEncounter && req.EndStatus == BattleEndStatus.BattleEndWin &&
            battle.GridFightContext == null &&
            (battle.CocoonId != 0 || battle.MappingInfoId > 0 || Player.RaidManager?.Data.CurRaidId > 0))
            await AssistRewardService.CreditBattle(Player, req,
                battle.Lineup.BaseAvatars?.Where(slot => slot.AssistUid != 0).Select(slot => slot.AssistUid) ?? []);
        if (!battle.IsGmSpawnedEncounter && req.EndStatus == BattleEndStatus.BattleEndWin &&
            req.Stt.BattleAvatarList.Any(avatar =>
                avatar.AvatarType is AvatarType.AvatarAssistType or AvatarType.AvatarReturnAssistType))
            await Player.MissionManager!.TriggerCountEvent(MissionFinishTypeEnum.WinBattleWithAssistAvatarCnt);
        await battle.TriggerOnBattleEnd();

        // Only a won trial battle clears the trial. The clear notifies and the return scene go out before the
        // battle result, matching the official order.
        var trialActivity = Player.ActivityManager!.TrialActivityInstance;
        if (req.EndStatus == BattleEndStatus.BattleEndWin && battle.IsTrialActivityBattle &&
            trialActivity is { Data.CurTrialStageId: not 0 })
            await trialActivity.FinishActivity();

        var dropItemList = await battle.GetDropItemListAsync();
        await Player.SendPacket(new PacketPVEBattleResultScRsp(req, Player, battle, dropItemList));
    }

    private List<EntityMonster> ResolveSceneMonstersByStageId(int stageId)
    {
        if (stageId == 0 || Player.SceneInstance == null) return [];

        var monsters = new List<EntityMonster>();
        foreach (var monster in Player.SceneInstance.Entities.Values.OfType<EntityMonster>())
        {
            if (!monster.IsAlive) continue;
            if (!TryResolveStageFromEvent(monster.GetStageId(), Player.Data.WorldLevel, out var stage) || stage == null)
                continue;
            if (stage.StageID == stageId) monsters.Add(monster);
        }

        if (monsters.Count > 0) return monsters;

        foreach (var monster in Player.SceneInstance.Entities.Values.OfType<EntityMonster>())
        {
            if (!monster.IsAlive) continue;
            if (!TryResolveStageFromEvent(monster.Info.EventID, Player.Data.WorldLevel, out var stage) || stage == null)
                continue;
            if (stage.StageID == stageId) monsters.Add(monster);
        }

        return monsters;
    }

    private static bool TryResolveStageFromEvent(int eventId, int worldLevel, out StageConfigExcel? stage)
    {
        stage = null;
        if (eventId <= 0) return false;

        if (GameData.PlaneEventData.TryGetValue(eventId * 10 + worldLevel, out var exactPlaneEvent) &&
            GameData.StageConfigData.TryGetValue(exactPlaneEvent.StageID, out stage))
            return true;

        if (GameData.PlaneEventData.TryGetValue(eventId, out var directPlaneEvent) &&
            GameData.StageConfigData.TryGetValue(directPlaneEvent.StageID, out stage))
            return true;

        if (GameData.StageConfigData.TryGetValue(eventId * 10 + worldLevel, out stage))
            return true;

        if (GameData.StageConfigData.TryGetValue(eventId, out stage))
            return true;

        stage = null;
        return false;
    }
    /// <summary>
    ///     A leader who fell in the fight hands the lead to the first living member, as the official server
    ///     does before the lineup sync. Otherwise the overworld keeps a downed leader.
    /// </summary>
    private const int CalyxClearExp = 50;

    private async ValueTask RepointDeadLeader(Database.Lineup.LineupInfo lineup)
    {
        var avatars = lineup.BaseAvatars ?? [];
        bool Alive(int baseAvatarId) =>
            (Player.AvatarManager!.GetFormalAvatar(baseAvatarId) as BaseAvatarInfo ??
             Player.AvatarManager.GetTrialAvatar(baseAvatarId))?.GetCurHp(false) > 0;

        if (avatars.Count == 0 || Alive(lineup.LeaderAvatarId)) return;
        var next = avatars.FirstOrDefault(slot => Alive(slot.BaseAvatarId));
        if (next == null || next.BaseAvatarId == lineup.LeaderAvatarId) return;

        lineup.LeaderAvatarId = next.BaseAvatarId;
        if (Player.SceneInstance != null)
        {
            await Player.SceneInstance.SyncLineup(true);
            await Player.SceneInstance.OnChangeLeader(next.BaseAvatarId);
        }

        await Player.MissionManager!.HandleFinishType(MissionFinishTypeEnum.TeamLeaderChange);
    }
}
