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
    private readonly List<(FieldInfo field, object? value)> _saved = new();
    private readonly ToolItemsData _tools = new();
    private readonly ToolItemLiquidsData _liquids = new();
    private readonly ToolCrestsData _crests = new();
    private readonly FloatingCrestSlotsData _extra = new();
    private readonly FieldInfo _amounts;
    private readonly FieldInfo? _liquidOverride;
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

    public bool Owns(PlayerData? pd) => ReferenceEquals(_player, pd) && pd?.profileID == _slot;
    public bool Isolated => Owns(PlayerData.instance) && ReferenceEquals(_player.Tools, _tools)
        && ReferenceEquals(_player.ToolLiquids, _liquids);

    public MemorySnapshot(PlayerData pd)
    {
        _player = pd;
        _slot = pd.profileID;
        _steel = pd.permadeathMode;
        _entryBlue = pd.healthBlue;
        _entryBottle = PendingBottle?.GetValue(null);
        _queuedBlue = GameManager.UnsafeInstance != null ? GameManager.UnsafeInstance.QueuedBlueHealth : 0;
        _visited = pd.scenesVisited?.Contains(MemoryManager.Arena) == true;
        _scene.PersistentBools.Mutate(item => CopyArenaValue(item, _arenaFlags));
        _scene.PersistentInts.Mutate(item => CopyArenaValue(item, _arenaInts));
        _amounts = AccessTools.Field(typeof(PlayerData), "toolAmountsOverride")
            ?? throw new MissingFieldException("PlayerData.toolAmountsOverride");
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        _liquidOverride = typeof(PlayerData).GetField("ToolLiquidsOverride", flags);
        var lastMarker = typeof(PlayerData).GetField("lastMarker", flags);
        if (lastMarker != null) _saved.Add((lastMarker, lastMarker.GetValue(pd)));
        if (_steel == PermadeathModes.Dead || pd.HasStoredMemoryState ||
            _amounts.GetValue(pd) != null || _liquidOverride?.GetValue(pd) != null)
            throw new InvalidOperationException("已有其他记忆副本或不处于有效存档");
        foreach (string name in new[]
        {
            "prevHealth", "damagedBlue", "damagedPurple", "maxHealth", "health", "geo", "ShellShards", "silk", "silkParts", "IsSilkSpoolBroken",
            "HeroCorpseScene", "HeroDeathScenePos", "HeroDeathSceneSize", "HeroCorpseMarkerGuid",
            "HeroCorpseType", "HeroCorpseMoneyPool", "atBench", "respawnScene", "respawnMarkerName",
            "respawnType", "tempRespawnScene", "tempRespawnMarker", "tempRespawnType",
            "nonLethalRespawnScene", "nonLethalRespawnMarker", "nonLethalRespawnType",
            "hazardRespawnLocation", "hazardRespawnFacing", "disablePause",
            "isInvincible", "CurrentCrestID", "PreviousCrestID", "IsCurrentCrestTemp", "ToolEquips",
            "ExtraToolEquips", "Tools", "ToolLiquids", "PreMemoryState", "HasStoredMemoryState",
            "ToolPaneHasNew", "mapZone", "extraRestZone", "silkRegenMax", "TempShellShardStore"
        })
        {
            var field = AccessTools.Field(typeof(PlayerData), name)
                ?? throw new MissingFieldException("PlayerData", name);
            _saved.Add((field, field.GetValue(pd)));
        }

        foreach (var p in pd.Tools.Enumerate()) _tools.SetData(p.Key, p.Value);
        foreach (var p in pd.ToolLiquids.Enumerate()) _liquids.SetData(p.Key, p.Value);
        foreach (var p in pd.ToolEquips.Enumerate())
        {
            var data = p.Value;
            if (data.Slots != null) data.Slots = new List<ToolCrestsData.SlotData>(data.Slots);
            _crests.SetData(p.Key, data);
        }
        foreach (var p in pd.ExtraToolEquips.Enumerate()) _extra.SetData(p.Key, p.Value);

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
        if (item.SceneName != MemoryManager.Arena) return;
        output.Add(new PersistentItemData<T>
        {
            SceneName = item.SceneName, ID = item.ID, IsSemiPersistent = item.IsSemiPersistent,
            Mutator = item.Mutator, Value = item.Value
        });
    }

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
        _player.Tools = _tools;
        _player.ToolLiquids = _liquids;
        _player.ToolEquips = _crests;
        _player.ExtraToolEquips = _extra;
        // 两个 Cradle 场景原本属于同一区，不能依赖原版一定检测到换区。
        _player.PreMemoryState = HeroItemsState.Record(HeroController.instance);
        _player.HasStoredMemoryState = true;
        _player.CaptureToolAmountsOverride();
        ResetArena();
        ClearTemporarySpawn();
        Log.Info($"[Guard] 梦境副本已创建 slot={_slot}, steel={_steel}, liquidOverlay={_liquidOverride != null}");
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
        var target = _liquidOverride?.GetValue(_player) as ToolItemLiquidsData ?? _liquids;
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
        _amounts.SetValue(player, null);
        _liquidOverride?.SetValue(player, null);
        foreach (var entry in _saved) entry.field.SetValue(player, entry.value);
        player.healthBlue = blue;
        if (!_visited) player.scenesVisited?.Remove(MemoryManager.Arena);
        ClearArena(scene);
        foreach (var item in _arenaFlags) scene.PersistentBools.SetValue(item);
        foreach (var item in _arenaInts) scene.PersistentInts.SetValue(item);
    }

    // 仅给原版“保存并退出”使用。绝不把当前战斗的 PlayerData 直接交给异步写盘。
    public void PrepareMenuSave(SaveGameData copy, int slot)
    {
        if (slot != _slot || !Owns(PlayerData.instance) || copy?.playerData == null ||
            copy.sceneData == null || copy.playerData.profileID != slot ||
            ReferenceEquals(copy.playerData, _player) || ReferenceEquals(copy.sceneData, _scene))
            throw new InvalidOperationException("退出保存缺少同槽位的独立副本");
        RestoreFields(copy.playerData, copy.sceneData, 0);
        if (copy.playerData.HasStoredMemoryState || copy.playerData.health <= 0 ||
            copy.playerData.permadeathMode == PermadeathModes.Dead)
            throw new InvalidOperationException("退出保存状态无效");
    }

    public void Restore(bool leftMemory = true)
    {
        // 进场失败时还没经历换区，保留当前蓝血。离开记忆时遵循原版的清零规则。
        RestoreFields(_player, _scene, leftMemory ? 0 : _entryBlue);
        if (Owns(PlayerData.instance))
        {
            PendingBottle?.SetValue(null, _entryBottle);
            var gm = GameManager.UnsafeInstance;
            if (gm != null) gm.QueuedBlueHealth = leftMemory ? 0 : _queuedBlue;
        }
        foreach (var p in _knightValues)
        {
            try { p.Key.SetValue(_knightPlayer, p.Value); }
            catch (Exception error) { Log.Warn($"[KIS] 还原 {p.Key.Name} 失败: {error.Message}"); }
        }
        Log.Info($"[Guard] 已还原梦境前状态 slot={_slot}, steel={_player.permadeathMode}, hp={_player.health}+{_player.healthBlue}, shards={_player.ShellShards}");
    }
}
