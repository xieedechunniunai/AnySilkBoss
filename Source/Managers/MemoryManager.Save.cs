using System;
using System.Reflection;
using AnySilkBoss.Source.Patches;
using AnySilkBoss.Source.Tools;

namespace AnySilkBoss.Source.Managers;

internal sealed partial class MemoryManager
{
    // 原版 SaveGame 把活的 PlayerData 交给后台序列化。已有写入未结束时不可交换库存。
    private static readonly FieldInfo? SaveCounter = typeof(GameManager).GetField("saveIconShowCounter",
        BindingFlags.Instance | BindingFlags.NonPublic);

    private bool _savingToMenu;

    private bool SaveInProgress => _savingToMenu ||
        (_gm != null && SaveCounter?.GetValue(_gm) is int count && count > 0);

    internal void SaveForMenu(GameManager gm, int slot, Action<bool>? callback)
    {
        var entry = _snapshot;
        if (entry == null || _savingToMenu || !CanSave() ||
            !Platform.IsSaveSlotIndexValid(slot) || gm.gameConfig.disableSaveGame ||
            !CheatManager.AllowSaving || DemoHelper.IsDemoMode)
        {
            Log.Error("[Guard] 槽位无效、角色未就绪或当前不可写入，取消本次退出保存");
            callback?.Invoke(false);
            return;
        }

        bool CanSave() => this != null && gm != null && gm == _gm && gm.profileID == slot &&
            _snapshot == entry && entry != null && entry.Owns(PlayerData.instance) &&
            ReferenceEquals(gm.playerData, PlayerData.instance);

        bool complete = false;
        void Done(bool success)
        {
            if (complete) return;
            complete = true;
            _savingToMenu = false;
            Log.Info($"[Guard] 原版退出保存完成 slot={slot}, success={success}");
            callback?.Invoke(success);
        }

        _savingToMenu = true;
        try
        {
            // 由原版处理 TimePasses、计时、版本和存档格式。复用其串行队列，
            // 在独立副本中撤销本次挑战的房间和玩家改动，失败时允许继续挑战。
            var live = gm.GetSaveGameData(slot);
            SaveDataUtility.SerializeToJsonAsync(live, (ok, json) =>
            {
                try
                {
                    if (!ok || !CanSave()) throw new InvalidOperationException("序列化失败或存档已切换");
                    var copy = SaveDataUtility.DeserializeSaveData<SaveGameData>(json);
                    entry.PrepareMenuSave(copy, slot);
                    DeathPatches.WriteMenuCopy(gm, slot, copy, Done);
                }
                catch (Exception error)
                {
                    Log.Error($"[Guard] 未写入退出存档: {error}");
                    Done(false);
                }
            });
        }
        catch (Exception error)
        {
            Log.Error($"[Guard] 退出保存准备失败: {error}");
            Done(false);
        }
    }
}
