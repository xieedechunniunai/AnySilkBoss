using System;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using AnySilkBoss.Source.Tools;

namespace AnySilkBoss.Source.Managers;

/// <summary>
/// 玩家数据仍由游戏持有。可变工具列表进入时换成深拷贝，原件在退出时原样归还。
/// 原版的记忆副本在同房重载时可能继续存在，不能用它充当每次复活的初始库存。
/// </summary>
internal sealed class MemorySnapshot
{
    private readonly PlayerData _player;
    private readonly GameManager _game;
    private readonly bool _storedBeforeEntry;
    private readonly List<(FieldInfo field, object? value)> _saved = new();
    private readonly MemoryInventory _inventory;
    private readonly PermadeathModes _steel;
    private readonly SceneData _scene = SceneData.instance;
    private readonly List<PersistentItemData<bool>> _arenaFlags = new();
    private readonly List<PersistentItemData<int>> _arenaInts = new();
    private readonly bool _visited;
    private readonly int _entryBlue, _queuedBlue;
    private readonly object? _entryBottle;
    private static readonly FieldInfo? PendingBottle = typeof(ToolItemStatesLiquid)
        .GetField("_waitingForBottleBreak", BindingFlags.NonPublic | BindingFlags.Static);
    private readonly int _slot;
    private readonly Dictionary<FieldInfo, object?> _knightValues = new();
    private readonly object? _knightPlayer;

    // SetLoadedGameData 先设置 GameManager.profileID，GetSaveGameData 才会同步 PlayerData.profileID。
    // 导入别的槽位的存档或即时状态后，两者可以暂时不同。
    public bool Owns(PlayerData? pd) => ReferenceEquals(pd, _player) &&
        ReferenceEquals(GameManager.UnsafeInstance, _game) && ReferenceEquals(_game.playerData, pd) &&
        _game.profileID == _slot;
    public bool Isolated => Owns(PlayerData.instance) && _inventory.Isolated(_player);

    public MemorySnapshot(PlayerData pd, GameManager gm)
    {
        _player = pd;
        _game = gm;
        _slot = gm.profileID;
        _steel = pd.permadeathMode;
        if (!Owns(PlayerData.instance))
            throw new InvalidOperationException($"玩家数据已切换，取消入梦 slot={_slot}");
        if (_steel == PermadeathModes.Dead)
            throw new InvalidOperationException($"钢魂存档已死亡 slot={_slot}, steel={_steel}");

        _inventory = new MemoryInventory(pd);
        var zone = gm.GetCurrentMapZoneEnum();
        bool memory = gm.IsMemoryScene();
        _storedBeforeEntry = pd.HasStoredMemoryState;
        Log.Info($"[Guard] 入梦检查 slot={_slot}, playerSlot={pd.profileID}, steel={_steel}, zone={zone}, " +
                 $"memory={memory}, HasStoredMemoryState={_storedBeforeEntry}, {_inventory.Describe()}");
        // 入口已限定在被毁的摇篮。以当前场景为准，存过记忆或存在临时库存都不能单独证明仍在梦中。
        if (memory || GameManager.IsMemoryScene(zone))
            throw new InvalidOperationException($"当前场景仍属于记忆，禁止嵌套入梦 zone={zone}, memory={memory}");
        if (_storedBeforeEntry && zone == MapZone.NONE)
            throw new InvalidOperationException("已有记忆标记且无法确定当前区域，取消入梦");
        if (_storedBeforeEntry)
            Log.Warn("[Guard] 非记忆场景保留了 HasStoredMemoryState，暂存原记忆状态，离梦后原样归还");

        _entryBlue = pd.healthBlue;
        _entryBottle = PendingBottle?.GetValue(null);
        _queuedBlue = gm.QueuedBlueHealth;
        _visited = pd.scenesVisited?.Contains(MemoryManager.Arena) == true;
        _scene.PersistentBools.Mutate(item => CopyArenaValue(item, _arenaFlags));
        _scene.PersistentInts.Mutate(item => CopyArenaValue(item, _arenaInts));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var lastMarker = typeof(PlayerData).GetField("lastMarker", flags);
        if (lastMarker != null) _saved.Add((lastMarker, lastMarker.GetValue(pd)));
        foreach (string name in new[]
        {
            "prevHealth", "damagedBlue", "damagedPurple", "maxHealth", "health", "geo", "ShellShards", "silk", "silkParts", "IsSilkSpoolBroken",
            "HeroCorpseScene", "HeroDeathScenePos", "HeroDeathSceneSize", "HeroCorpseMarkerGuid",
            "HeroCorpseType", "HeroCorpseMoneyPool", "atBench", "respawnScene", "respawnMarkerName",
            "respawnType", "tempRespawnScene", "tempRespawnMarker", "tempRespawnType",
            "nonLethalRespawnScene", "nonLethalRespawnMarker", "nonLethalRespawnType",
            "hazardRespawnLocation", "hazardRespawnFacing", "disablePause",
            "isInvincible", "CurrentCrestID", "PreviousCrestID", "IsCurrentCrestTemp",
            "PreMemoryState", "HasStoredMemoryState",
            "ToolPaneHasNew", "mapZone", "extraRestZone", "silkRegenMax", "TempShellShardStore"
        })
        {
            var field = AccessTools.Field(typeof(PlayerData), name)
                ?? throw new MissingFieldException("PlayerData", name);
            var value = field.GetValue(pd);
            _saved.Add((field, value is byte[] bytes ? bytes.Clone() : value));
        }

        var knight = GameBindings.FindLoaded("Knight.PlayerData");
        if (knight != null && GameBindings.FindLoaded("KIS.KnightInSilksong") != null)
        {
            _knightPlayer = AccessTools.Property(knight, "instance")?.GetValue(null)
                ?? AccessTools.Field(knight, "instance")?.GetValue(null);
            if (_knightPlayer == null && !MemoryManager.IsCurrentPlayerHornet())
                throw new InvalidOperationException("无法保护小骑士数据");
            if (_knightPlayer != null)
            {
                foreach (string name in new[] { "health", "healthBlue", "MPCharge", "MPReserve", "geo",
                                              "geoPool", "permadeathMode", "shadeScene", "shadePositionX", "shadePositionY" })
                {
                    var field = AccessTools.Field(knight, name);
                    if (field != null) _knightValues.Add(field, field.GetValue(_knightPlayer));
                    else if (name == "permadeathMode") throw new MissingFieldException(knight.FullName, name);
                }
            }
        }
    }

    private static void CopyArenaValue<T>(PersistentItemData<T> item, List<PersistentItemData<T>> output)
    {
        if (item.SceneName == MemoryManager.Arena) output.Add(CloneItem(item));
    }

    private static PersistentItemData<T> CloneItem<T>(PersistentItemData<T> item) => new()
    {
        SceneName = item.SceneName, ID = item.ID, IsSemiPersistent = item.IsSemiPersistent,
        Mutator = item.Mutator, Value = item.Value
    };

    // 使用运行时字典。serializedList 只是存档时生成的列表，直接修改不会复位场景。
    public void ResetArena() => ClearArena(_scene);

    private static void ClearArena(SceneData scene)
    {
        var ids = new List<string>();
        scene.PersistentBools.Mutate(item => { if (item.SceneName == MemoryManager.Arena) ids.Add(item.ID); });
        foreach (var id in ids) scene.PersistentBools.Remove(MemoryManager.Arena, id);
        ids.Clear();
        scene.PersistentInts.Mutate(item => { if (item.SceneName == MemoryManager.Arena) ids.Add(item.ID); });
        foreach (var id in ids) scene.PersistentInts.Remove(MemoryManager.Arena, id);
    }

    public void Begin()
    {
        PendingBottle?.SetValue(null, null);
        // 两个 Cradle 场景原本属于同一区，不能依赖原版一定检测到换区。
        _player.PreMemoryState = HeroItemsState.Record(HeroController.instance);
        _player.HasStoredMemoryState = true;
        _inventory.Begin(_player);
        ResetArena();
        ClearTemporarySpawn();
        Log.Info($"[Guard] 梦境副本已创建 slot={_slot}, steel={_steel}, isolated={Isolated}");
    }

    public void ClearTemporarySpawn()
    {
        if (!Owns(PlayerData.instance)) return;
        _player.ResetTempRespawn();
        _player.nonLethalRespawnScene = null;
        _player.nonLethalRespawnMarker = null;
        _player.nonLethalRespawnType = 0;
    }

    // 只在独立的梦境库存中复位延迟破瓶和空瓶附加动作，不赠送储备。
    public void PrepareLiquids()
    {
        if (!Isolated) throw new InvalidOperationException("液体库存未隔离");
        PendingBottle?.SetValue(null, null);
        var target = _inventory.ActiveLiquids(_player);
        foreach (var tool in ToolItemManager.GetUnlockedTools())
        {
            if (tool is not ToolItemStatesLiquid liquid || !liquid.IsUnlocked ||
                !liquid.IsAutoReplenished() || !ToolItemManager.IsToolEquipped(liquid.name)) continue;
            var state = target.GetData(liquid.name);
            if (!state.UsedExtra) continue;
            state.UsedExtra = false;
            target.SetData(liquid.name, state);
        }
    }

    // 离梦传入当前存档，保存退出传入独立副本。只改参数指向的数据，不能在这里访问全局单例写值。
    private void RestoreFields(PlayerData player, SceneData scene, int blue)
    {
        player.permadeathMode = _steel;
        bool live = ReferenceEquals(player, _player);
        _inventory.Restore(player, live);
        foreach (var (field, value) in _saved)
        {
            if (!live && field.IsNotSerialized) continue;
            field.SetValue(player, !live && value is byte[] bytes ? bytes.Clone() : value);
        }
        player.healthBlue = blue;
        if (!_visited) player.scenesVisited?.Remove(MemoryManager.Arena);
        ClearArena(scene);
        // SetValue 直接保留条目引用。异步存档必须和之后可能还原的场景互相独立。
        foreach (var item in _arenaFlags) scene.PersistentBools.SetValue(live ? item : CloneItem(item));
        foreach (var item in _arenaInts) scene.PersistentInts.SetValue(live ? item : CloneItem(item));
    }

    // 仅给原版“保存并退出”使用。绝不把当前战斗的 PlayerData 直接交给异步写盘。
    public void PrepareMenuSave(SaveGameData copy, int slot)
    {
        if (slot != _slot || !Owns(PlayerData.instance) || copy?.playerData == null ||
            copy.sceneData == null || copy.playerData.profileID != slot ||
            ReferenceEquals(copy.playerData, _player) || ReferenceEquals(copy.sceneData, _scene))
            throw new InvalidOperationException("退出保存缺少同槽位的独立副本");
        RestoreFields(copy.playerData, copy.sceneData, 0);
        // 原版 LoadedFromMenu 会自动应用带标记的 PreMemoryState。只在写盘副本上消除
        // 入梦前已确认过的残留标记，防止下次读档回滚血量、丝和货币。原会话仍保留原值。
        if (_storedBeforeEntry)
        {
            copy.playerData.HasStoredMemoryState = false;
            copy.playerData.PreMemoryState = default;
            Log.Info("[Guard] 退出保存副本已排除非记忆场景的残留记忆标记");
        }
        if (copy.playerData.HasStoredMemoryState || copy.playerData.health <= 0 ||
            copy.playerData.permadeathMode == PermadeathModes.Dead)
            throw new InvalidOperationException("退出保存状态无效");
    }

    public void Restore(bool leftMemory = true)
    {
        if (!Owns(PlayerData.instance))
        {
            Log.Warn($"[Guard] 存档已切换，跳过旧快照还原 slot={_slot}");
            return;
        }
        // 进场失败时还没经历换区，保留当前蓝血。离开记忆时遵循原版的清零规则。
        RestoreFields(_player, _scene, leftMemory ? 0 : _entryBlue);
        PendingBottle?.SetValue(null, _entryBottle);
        var gm = GameManager.UnsafeInstance;
        if (gm != null) gm.QueuedBlueHealth = leftMemory ? 0 : _queuedBlue;
        foreach (var p in _knightValues)
        {
            try { p.Key.SetValue(_knightPlayer, p.Value); }
            catch (Exception error) { Log.Warn($"[KIS] 还原 {p.Key.Name} 失败: {error.Message}"); }
        }
        Log.Info($"[Guard] 已还原梦境前状态 slot={_slot}, steel={_player.permadeathMode}, hp={_player.health}+{_player.healthBlue}, " +
                 $"shards={_player.ShellShards}, HasStoredMemoryState={_player.HasStoredMemoryState}, {_inventory.Describe()}");
    }
}
