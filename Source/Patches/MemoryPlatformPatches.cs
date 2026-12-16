using HarmonyLib;
using AnySilkBoss.Source.Managers;

namespace AnySilkBoss.Source.Patches;

[HarmonyPatch]
internal static class MemoryPlatformPatches
{
    // 含刺平台由 TinkEffect.OnTinkedDown 直接调用 DoHit，没有普通平台的 crank_hit 开关。
    // 仅阻止本房间的曲柄移动，下劈、弹跳和伤害都交给游戏处理。
    [HarmonyPrefix, HarmonyPatch(typeof(CrankPlat), nameof(CrankPlat.DoHit))]
    private static bool AllowCrank(CrankPlat __instance)
    {
        if (!MemoryManager.InArena || __instance.gameObject.scene.name != MemoryManager.Arena) return true;
        return !__instance.name.StartsWith("cradle_spike_plat", System.StringComparison.Ordinal) &&
               !__instance.name.StartsWith("cradle_plat", System.StringComparison.Ordinal);
    }

    // ReadyForRespawn 会先 SaveLevelState，旧房间此时可把刚清掉的进度再次登记。
    [HarmonyPostfix, HarmonyPatch(typeof(GameManager), nameof(GameManager.SaveLevelState))]
    private static void AfterRoomSave()
    {
        if (MemoryManager.InArena && DeathManager.Retrying)
            MemoryManager.Instance?.ResetArenaForRetry();
    }
}
