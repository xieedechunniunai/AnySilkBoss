using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using AnySilkBoss.Source.Managers;
using AnySilkBoss.Source.Tools;

namespace AnySilkBoss.Source.Patches;

/// <summary>
/// 死亡协程在第一次 MoveNext 时就可能写入永久死亡。只在本模组持有的梦境内
/// 用受控重载替换整个协程，不执行死亡、掉钱、生成茧、TimePasses 或写盘。
/// </summary>
internal static class DeathPatches
{
    private static readonly List<MethodBase> Required = new();
    private static Type? _knight;
    internal static bool Ready { get; private set; }

    internal static void Install(Harmony harmony)
    {
        Ready = false;
        Required.Clear();
        var hero = typeof(HeroController);
        var gm = typeof(GameManager);
        var byRef = typeof(string).MakeByRefType();
        void Guard(MethodInfo target, string method)
        {
            var prefix = new HarmonyMethod(typeof(DeathPatches), method) { priority = Priority.First };
            harmony.Patch(target, prefix: prefix);
            Required.Add(target);
            Log.Info($"[Guard] {target.DeclaringType?.FullName}.{target}");
        }

        Guard(DeathMethod(hero), nameof(ReplaceDeath));
        Guard(GameBindings.Resolve(gm, "PlayerDead", typeof(IEnumerator), typeof(float)), nameof(ReplaceDeath));
        Guard(GameBindings.Resolve(gm, "GetRespawnInfo", typeof(void), byRef, byRef), nameof(RespawnPoint));
        Guard(GameBindings.Resolve(hero, "LocateSpawnPoint", typeof(Transform)), nameof(FindMarker));
        Guard(GameBindings.Resolve(gm, "IsMemoryScene", typeof(bool)), nameof(IsMemory));
        _returnMenu = GameBindings.Resolve(gm, "ReturnToMainMenu", typeof(IEnumerator), typeof(bool));
        harmony.Patch(_returnMenu, postfix: new HarmonyMethod(typeof(DeathPatches), nameof(MenuRequest)));
        // 其他自动保存和恢复点不可写入战斗数据。
        foreach (var name in new[] { "SaveGame", "CreateRestorePoint", "SaveGameData" })
        {
            var methods = AccessTools.GetDeclaredMethods(gm)
                .Where(m => m.Name == name && m.ReturnType == typeof(void) &&
                    m.GetParameters().FirstOrDefault()?.ParameterType == typeof(int) &&
                    m.GetParameters().Any(p => p.ParameterType == typeof(Action<bool>))).ToArray();
            if (methods.Length == 0) throw new MissingMethodException(gm.FullName, name);
            foreach (var target in methods)
            {
                int callback = Array.FindIndex(target.GetParameters(), p => p.ParameterType == typeof(Action<bool>));
                Guard(target, callback switch
                {
                    1 => nameof(SkipSave),
                    2 => nameof(SkipRestorePoint),
                    3 => nameof(SkipSaveData),
                    _ => throw new MissingMethodException($"无法识别保存回调 {target}")
                });
            }
        }
        Ready = Verify(harmony.Id);
        Log.Info($"[Guard] 核心保护 {Required.Count} 项，ready={Ready}");
    }

    private static MethodInfo DeathMethod(Type type) =>
        AccessTools.GetDeclaredMethods(type).Single(m => m.Name == "Die" &&
            !m.IsStatic && m.ReturnType == typeof(IEnumerator));

    private static MethodInfo? _returnMenu;

    internal static bool Verify(string owner) => Required.Count >= 8 && _returnMenu != null &&
        Harmony.GetPatchInfo(_returnMenu)?.Postfixes.Any(p => p.owner == owner &&
            p.PatchMethod.DeclaringType == typeof(DeathPatches)) == true &&
        Required.All(m => Harmony.GetPatchInfo(m)?.Prefixes.Any(p => p.owner == owner &&
            p.PatchMethod.DeclaringType == typeof(DeathPatches)) == true);

    // KIS 可在战斗中切换角色，不能只在进入时检查 IsKnight。
    internal static bool VerifyForEntry(Harmony harmony)
    {
        if (!Ready || harmony == null) return false;
        try
        {
            if (GameBindings.FindLoaded("KIS.KnightInSilksong") == null) return Verify(harmony.Id);
            Type? knight = GameBindings.FindLoaded("Knight.HeroController");
            if (knight != null && _knight != knight)
            {
                var method = DeathMethod(knight);
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(DeathPatches), nameof(ReplaceDeath))
                {
                    priority = Priority.First
                });
                Required.Add(method);
                _knight = knight;
                Log.Info("[Guard] 小骑士死亡入口已保护");
            }
            if (knight == null) return false;
            return Verify(harmony.Id);
        }
        catch (Exception ex)
        {
            Log.Error($"[Guard] 无法验证死亡入口，禁止入场: {ex}");
            return false;
        }
    }

    private static IEnumerator Suppressed() { yield break; }

    private static bool ReplaceDeath(ref IEnumerator __result)
    {
        if (!MemoryManager.Protected) return true;
        __result = Suppressed();
        // 延迟一帧重试，由持久化管理器持有，角色切换不会让重载中断。
        try { DeathManager.Instance?.RequestRetry(); }
        catch (Exception ex) { Log.Error($"[Guard] 重试请求异常，仍禁止致命死亡: {ex}"); }
        return false;
    }

    private static bool IsMemory(ref bool __result)
    {
        if (!MemoryManager.InArena) return true;
        __result = true;
        return false;
    }

    private static bool RespawnPoint(ref string __0, ref string __1)
    {
        if (!MemoryManager.InArena || MemoryManager.Exiting) return true;
        __0 = MemoryManager.Arena;
        __1 = MemoryManager.MarkerName;
        return false;
    }

    private static bool FindMarker(ref Transform __result)
    {
        var memory = MemoryManager.Instance;
        if (memory == null || !memory.OwnsSpawn) return true;
        __result = memory.SpawnPoint();
        return false;
    }

    // 只在原版退出协程实际调用 SaveGame 的同步栈内放行一次。等待写盘时继续拦截其他保存。
    [ThreadStatic] private static GameManager? _menuCaller;
    [ThreadStatic] private static SaveGameData? _permittedCopy;

    private static void MenuRequest(GameManager __instance, bool __0, ref IEnumerator __result)
    {
        if (__0 && MemoryManager.Protected) __result = MonitorMenu(__instance, __result);
    }

    private static IEnumerator MonitorMenu(GameManager gm, IEnumerator original)
    {
        using var disposable = original as IDisposable;
        while (true)
        {
            try
            {
                _menuCaller = gm;
                if (!original.MoveNext()) yield break;
            }
            finally { _menuCaller = null; }
            yield return original.Current;
        }
    }

    private static bool SkipSave(GameManager __instance, int __0, Action<bool>? __1)
    {
        if (_menuCaller == null || !MemoryManager.Protected || !ReferenceEquals(_menuCaller, __instance))
            return SkipMemorySave(__1);
        _menuCaller = null;
        MemoryManager.Instance!.SaveForMenu(__instance, __0, __1);
        return false;
    }

    internal static void WriteMenuCopy(GameManager gm, int slot, SaveGameData copy, Action<bool> done)
    {
        try
        {
            _permittedCopy = copy;
            gm.SaveGameData(slot, copy, true, done);
        }
        finally { _permittedCopy = null; }
    }

    private static bool SkipRestorePoint(Action<bool>? __2) => SkipMemorySave(__2);

    private static bool SkipSaveData(SaveGameData __1, Action<bool>? __3) =>
        (_permittedCopy != null && ReferenceEquals(__1, _permittedCopy)) || SkipMemorySave(__3);

    private static bool SkipMemorySave(Action<bool>? callback)
    {
        if (!MemoryManager.Protected) return true;
        Log.Info("[Guard] 跳过梦境临时状态写盘");
        callback?.Invoke(true);
        return false;
    }
}
