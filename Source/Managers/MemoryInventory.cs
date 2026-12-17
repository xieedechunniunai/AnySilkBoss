using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace AnySilkBoss.Source.Managers;

/// <summary>
/// 原版工具有持久库存和两份可选的运行时覆盖。临时覆盖可以由其他系统建立，
/// 即使数量字典为空也会改变 SetToolData 的写入目标。入梦期间不改动任何原件。
/// </summary>
internal sealed class MemoryInventory
{
    private static readonly FieldInfo Amounts = AccessTools.Field(typeof(PlayerData), "toolAmountsOverride")
        ?? throw new MissingFieldException("PlayerData.toolAmountsOverride");
    // 1.0 只有数量覆盖，1.1 新增独立的液体储备。
    private static readonly FieldInfo? Liquids = typeof(PlayerData).GetField("ToolLiquidsOverride",
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    private readonly ToolItemsData _tools;
    private readonly ToolItemLiquidsData _liquids;
    private readonly ToolCrestsData _crests;
    private readonly FloatingCrestSlotsData _extra;
    private readonly Dictionary<string, int>? _amountsOverride;
    private readonly ToolItemLiquidsData? _liquidsOverride;
    private readonly ToolItemsData _dreamTools = new();
    private readonly ToolItemLiquidsData _dreamLiquids = new();
    private readonly ToolCrestsData _dreamCrests = new();
    private readonly FloatingCrestSlotsData _dreamExtra = new();

    internal MemoryInventory(PlayerData pd)
    {
        _tools = pd.Tools;
        _liquids = pd.ToolLiquids;
        _crests = pd.ToolEquips;
        _extra = pd.ExtraToolEquips;
        _amountsOverride = (Dictionary<string, int>?)Amounts.GetValue(pd);
        _liquidsOverride = (ToolItemLiquidsData?)Liquids?.GetValue(pd);
    }

    internal string Describe() =>
        $"toolAmountsOverride={_amountsOverride?.Count.ToString() ?? "null"}, " +
        $"ToolLiquidsOverride={(Liquids == null ? "unsupported" : _liquidsOverride == null ? "null" : "present")}";

    private void CopyTo(ToolItemsData tools, ToolItemLiquidsData liquids, ToolCrestsData crests,
        FloatingCrestSlotsData extra, bool includeOverrides)
    {
        // 按 GetToolData 和 LiquidSavedData 的优先级复制入梦时实际可用的库存。
        // 数量按工具逐项回退，液体覆盖则替换整份列表。写盘副本只取持久库存。
        foreach (var p in _tools.Enumerate())
        {
            var data = p.Value;
            if (includeOverrides && _amountsOverride != null && _amountsOverride.TryGetValue(p.Key, out int count))
                data.AmountLeft = count;
            tools.SetData(p.Key, data);
        }
        var source = includeOverrides ? _liquidsOverride ?? _liquids : _liquids;
        foreach (var p in source.Enumerate()) liquids.SetData(p.Key, p.Value);
        foreach (var p in _crests.Enumerate())
        {
            var data = p.Value;
            if (data.Slots != null) data.Slots = new List<ToolCrestsData.SlotData>(data.Slots);
            crests.SetData(p.Key, data);
        }
        foreach (var p in _extra.Enumerate()) extra.SetData(p.Key, p.Value);
    }

    internal void Begin(PlayerData pd)
    {
        CopyTo(_dreamTools, _dreamLiquids, _dreamCrests, _dreamExtra, includeOverrides: true);
        pd.Tools = _dreamTools;
        pd.ToolLiquids = _dreamLiquids;
        pd.ToolEquips = _dreamCrests;
        pd.ExtraToolEquips = _dreamExtra;
        // 先解除原引用，避免原版复用字典或发送库存变更事件时碰到外部库存。
        Amounts.SetValue(pd, null);
        Liquids?.SetValue(pd, null);
        pd.CaptureToolAmountsOverride();
        var amounts = (Dictionary<string, int>?)Amounts.GetValue(pd);
        if (amounts == null || (Liquids != null && Liquids.GetValue(pd) == null) || !Isolated(pd))
            throw new InvalidOperationException("无法建立独立的梦境工具覆盖");
        // 覆盖表可能还含有未写入持久列表的工具。
        if (_amountsOverride != null)
            foreach (var p in _amountsOverride) amounts[p.Key] = p.Value;
    }

    internal bool Isolated(PlayerData pd)
    {
        var active = ActiveLiquids(pd);
        return ReferenceEquals(pd.Tools, _dreamTools) && ReferenceEquals(pd.ToolLiquids, _dreamLiquids) &&
               ReferenceEquals(pd.ToolEquips, _dreamCrests) && ReferenceEquals(pd.ExtraToolEquips, _dreamExtra) &&
               (_amountsOverride == null || !ReferenceEquals(Amounts.GetValue(pd), _amountsOverride)) &&
               !ReferenceEquals(active, _liquids) && !ReferenceEquals(active, _liquidsOverride);
    }

    internal ToolItemLiquidsData ActiveLiquids(PlayerData pd) =>
        (ToolItemLiquidsData?)Liquids?.GetValue(pd) ?? _dreamLiquids;

    internal void Restore(PlayerData pd, bool live)
    {
        pd.Tools = live ? _tools : new();
        pd.ToolLiquids = live ? _liquids : new();
        pd.ToolEquips = live ? _crests : new();
        pd.ExtraToolEquips = live ? _extra : new();
        if (!live)
            CopyTo(pd.Tools, pd.ToolLiquids, pd.ToolEquips, pd.ExtraToolEquips, includeOverrides: false);
        // 两个覆盖字段均为 NonSerialized。只给原会话还原引用，绝不把临时数量合并进存档。
        Amounts.SetValue(pd, live ? _amountsOverride : null);
        Liquids?.SetValue(pd, live ? _liquidsOverride : null);
    }
}
