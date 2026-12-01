using March7thHoney.Data;
using March7thHoney.Data.Config.Scene;
using March7thHoney.Data.Excel;
using March7thHoney.Database.Avatar;
using March7thHoney.Enums.Avatar;
using March7thHoney.Enums.Mission;
using March7thHoney.Enums.Scene;
using March7thHoney.GameServer.Game.Activity.Loaders;
using March7thHoney.GameServer.Game.Battle;
using March7thHoney.GameServer.Game.Mission;
using March7thHoney.GameServer.Game.Player;
using March7thHoney.GameServer.Game.Scene.Component;
using March7thHoney.GameServer.Game.Scene.Entity;
using March7thHoney.GameServer.Server.Packet.Send.Scene;
using March7thHoney.Proto;
using March7thHoney.Util;

namespace March7thHoney.GameServer.Game.Scene;

public partial class SceneInstance
{
    #region Scene Actions

    /// <param name="callEvent">
    ///     False for level-graph writes (RainbowSceneComponent): no GroupPropertyUpdated event and no follow-up.
    /// </param>
    /// <param name="deferFollowUp">
    ///     True when the caller runs <see cref="HandleGroupPropertyFollowUp" /> itself, after sending its response.
    /// </param>
    public async ValueTask<GroupPropertyRefreshData> UpdateGroupProperty(int groupId, string name, int value,
        bool callEvent = true, bool deferFollowUp = false)
    {
        // save
        if (!Player.SceneData!.GroupPropertyData.TryGetValue(FloorId, out var groupData))
        {
            groupData = [];
            Player.SceneData.GroupPropertyData[FloorId] = groupData;
        }

        var group = FloorInfo?.Groups.GetValueOrDefault(groupId);
        if (group == null) return new GroupPropertyRefreshData(groupId, name, 0, value);
        var property = group.GroupPropertyMap.Values
            .FirstOrDefault(x => x.Name == name);
        if (property == null) return new GroupPropertyRefreshData(groupId, name, 0, value);

        if (!groupData.TryGetValue(groupId, out var propertyData))
        {
            propertyData = [];
            groupData[groupId] = propertyData;
        }

        var oldValue = propertyData.GetValueOrDefault(name, property.DefaultValue);
        propertyData[name] = value;
        March7thHoney.Database.DatabaseHelper.MarkDirty(Player.Uid);
        // notify
        var res = new GroupPropertyRefreshData(groupId, name, oldValue, value);
        await Player.SendPacket(
            new PacketSceneGroupRefreshScNotify(this, [res]));

        if (callEvent && GroupPropertyUpdated != null) await GroupPropertyUpdated(res);

        if (name == "SGP_PuzzleState" && group.ControlFloorSavedValue.Count > 0)
            // set fsv
            foreach (var key in group.ControlFloorSavedValue)
                await UpdateFloorSavedValue(key, value);

        if (callEvent && !deferFollowUp) await HandleGroupPropertyFollowUp(res);

        return res;
    }

    private const int CrystalBallFloorId = 20572001;
    private const int CrystalBallGroupId = 14;

    /// <summary>
    ///     Mirrors a changed group property into the floor saved values that depend on it and re-evaluates the
    ///     sub-missions that compare group properties. This can finish a sub-mission (sync, teleport), so a request
    ///     handler runs it after its response.
    /// </summary>
    public async ValueTask HandleGroupPropertyFollowUp(GroupPropertyRefreshData data)
    {
        if (FloorInfo?.Groups.GetValueOrDefault(data.GroupId)?.GroupPropertyMap.Values
                .Any(x => x.Name == data.PropertyName) != true) return;

        // The graph that copies the crystal ball state is missing from the client export. Seen on a 4.7.0 client
        // only on 20572001 G14, where sub-mission 105470609 waits for FSV_StageState_01.
        if (FloorId == CrystalBallFloorId && data.GroupId == CrystalBallGroupId &&
            data.PropertyName == "CrystalBall_State_GP")
            await UpdateFloorSavedValue("FSV_StageState_01", data.NewValue);

        await SyncLittleGameFloorSavedValue(data.GroupId, data.PropertyName, data.NewValue);
        await Player.MissionManager!.HandleFinishType(MissionFinishTypeEnum.GroupPropertyValue);
        await Player.MissionManager!.HandleFinishType(MissionFinishTypeEnum.FiveDimFinish);
    }

    // LG_<id>_<key> is mirrored into the floor saved value named after <key> (seen on 20572001 G9:
    // LG_110001_MusicLevelFinished for sub-mission 105470618). <id> is not a group ID: 20571001 G134 and G135 both
    // declare LG_110001_* properties, and nothing shows that they share one floor value, so the value is mirrored
    // only while a single group of the floor declares that key.
    private async ValueTask SyncLittleGameFloorSavedValue(int groupId, string propertyName, int value)
    {
        if (FloorInfo == null) return;
        var target = TryExtractNormalizedLittleGameKey(propertyName);
        if (target == null) return;

        var targets = FloorInfo.FloorSavedValue
            .Where(fsv => !string.IsNullOrEmpty(fsv.Name) && NormalizeFloorSavedValueKey(fsv.Name) == target)
            .Select(fsv => fsv.Name)
            .ToList();
        if (targets.Count == 0) return;

        var sharedWithAnotherGroup = FloorInfo.Groups.Values.Any(group =>
            group.Id != groupId &&
            group.GroupPropertyMap.Values.Any(p => TryExtractNormalizedLittleGameKey(p.Name) == target));
        if (sharedWithAnotherGroup) return;

        foreach (var fsvName in targets)
            await UpdateFloorSavedValue(fsvName, value);
    }

    internal static string? TryExtractNormalizedLittleGameKey(string propertyName)
    {
        if (!propertyName.StartsWith("LG_", StringComparison.Ordinal)) return null;
        var secondUnderscore = propertyName.IndexOf('_', 3);
        if (secondUnderscore <= 3 || secondUnderscore + 1 >= propertyName.Length) return null;
        var normalized = NormalizeLittleGameKey(propertyName[(secondUnderscore + 1)..]);
        return normalized.Length > 0 ? normalized : null;
    }

    internal static string NormalizeLittleGameKey(string key) =>
        key.ToLowerInvariant().Replace("finished", "finish");

    internal static string NormalizeFloorSavedValueKey(string name) =>
        NormalizeLittleGameKey(name.StartsWith("FSV_", StringComparison.OrdinalIgnoreCase) ? name[4..] : name);

    public async ValueTask UpdateFloorSavedValue(string name, int value)
    {
        if (!Player.SceneData!.FloorSavedData.TryGetValue(FloorId, out var floorSavedData))
        {
            floorSavedData = [];
            Player.SceneData.FloorSavedData[FloorId] = floorSavedData;
        }

        if (FloorInfo?.FloorSavedValue.All(x => x.Name != name) == true) return; // not exist

        floorSavedData[name] = value;
        March7thHoney.Database.DatabaseHelper.MarkDirty(Player.Uid);

        await Player.SendPacket(new PacketUpdateFloorSavedValueNotify(name, value, Player));
        await Player.MissionManager!.HandleFinishType(MissionFinishTypeEnum.FloorSavedValue);
    }

    public int GetFloorSavedValue(string name)
    {
        return Player.SceneData!.GetFloorSavedValue(FloorId, name);
    }

    public int GetGroupProperty(int groupId, string name)
    {
        if (!Player.SceneData!.GroupPropertyData.TryGetValue(FloorId, out var groupData))
        {
            groupData = [];
            Player.SceneData.GroupPropertyData[FloorId] = groupData;
        }

        if (!groupData.TryGetValue(groupId, out var propertyData))
        {
            propertyData = [];
            groupData[groupId] = propertyData;
        }

        var property = FloorInfo?.Groups.GetValueOrDefault(groupId)?.GroupPropertyMap.Values
            .FirstOrDefault(x => x.Name == name);

        if (property == null) return 0; // default value

        var oldValue = propertyData.GetValueOrDefault(name, property.DefaultValue);
        return oldValue;
    }

    public async ValueTask SyncLineup(bool notSendPacket = false,
        IReadOnlyDictionary<(int AvatarId, AvatarType Type), int>? retainedAvatarIds = null)
    {
        var oldAvatarInfo = AvatarInfo.Values.ToList();
        AvatarInfo.Clear();
        var sendPacket = false;
        var addAvatar = new List<BaseGameEntity>();
        var removeAvatar = new List<BaseGameEntity>();
        var avatars = Player.LineupManager?.GetAvatarsFromCurTeam() ?? [];
        foreach (var sceneInfo in oldAvatarInfo)
            if (avatars.FindIndex(x => x.AvatarInfo.BaseAvatarId == sceneInfo.AvatarInfo.BaseAvatarId) !=
                -1) // avatar still in team
            {
                AvatarInfo.Add(sceneInfo.EntityId, sceneInfo);
            }
            else // avatar leave
            {
                removeAvatar.Add(sceneInfo);
                sendPacket = true;
            }

        foreach (var avatar in avatars) // check team avatar
        {
            if (AvatarInfo.Any(x => x.Value.AvatarInfo.BaseAvatarId == avatar.AvatarInfo.BaseAvatarId))
                continue; // avatar already in team
            var avatarInfo = new AvatarSceneInfo(avatar.AvatarInfo, avatar.AvatarType, Player)
            {
                EntityId = retainedAvatarIds?.GetValueOrDefault((avatar.AvatarInfo.BaseAvatarId, avatar.AvatarType)) ?? 0
            };

            if (avatarInfo.EntityId <= 0 || Entities.ContainsKey(avatarInfo.EntityId))
                avatarInfo.EntityId = ++LastEntityId;
            LastEntityId = Math.Max(LastEntityId, avatarInfo.EntityId);
            AvatarInfo.Add(avatarInfo.EntityId, avatarInfo);
            addAvatar.Add(avatarInfo);
            sendPacket = true;
        }

        foreach (var avatar in removeAvatar)
        {
            Entities.Remove(avatar.EntityId);

            if (avatar is AvatarSceneInfo info) await info.OnDestroyInstance();
        }

        foreach (var avatar in addAvatar) Entities.Add(avatar.EntityId, avatar);

        if (AvatarInfo.Count == 0) return;
        var leaderAvatarId = Player.LineupManager?.GetCurLineup()?.LeaderAvatarId;
        var leaderAvatar = AvatarInfo.Values.FirstOrDefault(x => x.AvatarInfo.BaseAvatarId == leaderAvatarId);
        if (leaderAvatar == null)
        {
            leaderAvatar = AvatarInfo.Values.First();

            Player.LineupManager!.GetCurLineup()!.LeaderAvatarId = leaderAvatar.AvatarInfo.BaseAvatarId;
        }

        LeaderEntityId = leaderAvatar.EntityId;
        if (sendPacket && !notSendPacket)
            await Player.SendPacket(new PacketSceneGroupRefreshScNotify(Player, addAvatar, removeAvatar));
    }

    public async ValueTask SyncGroupInfo()
    {
        if (EntityLoader != null) await EntityLoader.SyncEntity();
    }

    public async ValueTask OnUseSkill(SceneCastSkillCsReq req)
    {
        foreach (var entity in Entities.Values.OfType<AvatarSceneInfo>())
        {
            if (!GameData.AvatarConfigData.TryGetValue(entity.AvatarInfo.AvatarId, out var excel)) continue;
            GameData.AdventureAbilityConfigListData.TryGetValue(excel.AdventurePlayerID, out var avatarAbility);
            if (avatarAbility == null) continue;
            foreach (var modifier in entity.Modifiers.ToArray())
            {
                // get modifier info
                if (!GameData.AdventureModifierData.TryGetValue(modifier, out var config)) continue;
                if (config.OnAfterLocalPlayerUseSkill.Count > 0)
                    await Player.TaskManager!.AbilityLevelTask.TriggerTasks(avatarAbility,
                        config.OnAfterLocalPlayerUseSkill, entity, [], req, modifier);
            }
        }
    }

    public async ValueTask OnChangeLeader(int curBaseAvatarId)
    {
        foreach (var entity in Entities.Values.OfType<AvatarSceneInfo>())
        {
            if (!GameData.AvatarConfigData.TryGetValue(entity.AvatarInfo.AvatarId, out var excel)) continue;
            GameData.AdventureAbilityConfigListData.TryGetValue(excel.AdventurePlayerID, out var avatarAbility);
            if (avatarAbility == null) continue;

            // change team leader
            foreach (var modifier in entity.Modifiers.ToArray())
            {
                // get modifier info
                if (!GameData.AdventureModifierData.TryGetValue(modifier, out var config)) continue;
                if (config.OnTeamLeaderChange.Count > 0)
                    await Player.TaskManager!.AbilityLevelTask.TriggerTasks(avatarAbility,
                        config.OnTeamLeaderChange, entity, [], new SceneCastSkillCsReq
                        {
                            CastEntityId = (uint)entity.EntityId
                        }, modifier);
            }

            if (curBaseAvatarId == entity.AvatarInfo.BaseAvatarId) continue;

            // unstage modifier
            foreach (var modifier in entity.Modifiers.ToArray())
            {
                // get modifier info
                if (!GameData.AdventureModifierData.TryGetValue(modifier, out var config)) continue;
                if (config.OnUnstage.Count > 0)
                    await Player.TaskManager!.AbilityLevelTask.TriggerTasks(avatarAbility,
                        config.OnUnstage, entity, [], new SceneCastSkillCsReq
                        {
                            CastEntityId = (uint)entity.EntityId
                        }, modifier);
            }
        }
    }

    public async ValueTask OnDestroy()
    {
        foreach (var value in AvatarInfo.Values) await value.OnDestroyInstance();
    }

    #endregion
}
