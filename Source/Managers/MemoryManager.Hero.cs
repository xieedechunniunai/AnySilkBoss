using System;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using UnityEngine;
using AnySilkBoss.Source.Tools;

namespace AnySilkBoss.Source.Managers;

internal sealed partial class MemoryManager
{
    private static readonly FieldInfo? MemoryField = AccessTools.Field(typeof(GameManager), "forceCurrentSceneMemory");
    private static PropertyInfo? _isKnight;

    public static GameObject? GetCurrentHeroGameObject()
    {
        var hero = FsmVariables.GlobalVariables.GetFsmGameObject("Hero")?.Value;
        if (hero != null && hero.activeInHierarchy) return hero;
        return HeroController.instance?.gameObject;
    }

    public static bool IsCurrentPlayerHornet()
    {
        try
        {
            _isKnight ??= GameBindings.FindLoaded("KIS.KnightInSilksong")?.GetProperty(
                "IsKnight", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (_isKnight?.GetValue(null) is bool isKnight) return !isKnight;
        }
        catch (Exception e) { Log.Warn($"[Memory] KIS 状态读取失败: {e.Message}"); }
        var current = GetCurrentHeroGameObject();
        if (current == null || current.name.StartsWith("Knight", StringComparison.OrdinalIgnoreCase)) return false;
        return HeroController.instance != null && HeroController.instance.enabled;
    }

    internal static void SetForceCurrentSceneMemoryFlag(bool value)
    {
        var gm = GameManager.UnsafeInstance;
        if (gm == null) return;
        // ForceCurrentSceneIsMemory(false) 在现有版本仍会把标志设为真。
        if (MemoryField?.FieldType == typeof(bool)) MemoryField.SetValue(gm, value);
    }

    private void ReportStatus()
    {
        var hero = HeroController.instance;
        var pd = PlayerData.instance;
        Log.Info($"[Status] {UnityEngine.SceneManagement.SceneManager.GetActiveScene().name} " +
            $"protected={Protected} memory={_gm?.IsMemoryScene()} isolated={HasIsolatedTools} retry={DeathManager.Retrying} " +
            $"busy={_busy} climbLock={ClimbLock.Active} hero={GetCurrentHeroGameObject()?.transform.position} " +
            $"input={hero?.acceptingInput} locks={hero?.HeroLockState} steel={pd.permadeathMode} " +
            $"hp={pd.health}+{pd.healthBlue} silk={pd.silk} shards={pd.ShellShards} geo={pd.geo}");
        var boss = GameObject.Find("Silk Boss");
        if (boss != null)
            foreach (var fsm in boss.GetComponents<PlayMakerFSM>())
                Log.Info($"[Status] {fsm.FsmName} = {fsm.ActiveStateName} ({fsm.FsmStates.Length})");
        var floors = GameObject.Find("Boss Scene/Spike Floors");
        if (floors != null)
            foreach (var fsm in floors.GetComponentsInChildren<PlayMakerFSM>(true))
                if (fsm.FsmName == "Control") Log.Info($"[Status] {fsm.name} = {fsm.ActiveStateName}");
        foreach (var tool in ToolItemManager.GetUnlockedTools())
            if (tool != null && tool.IsAutoReplenished() && ToolItemManager.IsToolEquipped(tool.name))
                Log.Info($"[Status] {tool.name} {tool.SavedData.AmountLeft}/{ToolItemManager.GetToolStorageAmount(tool)}");
        GetComponent<SilkBallManager>()?.LogPoolStatus();
    }

    private void LateUpdate()
    {
        if (!InArena || _busy || DeathManager.Retrying || ClimbLock.Active ||
            _gm == null || _gm.IsInSceneTransition || Time.timeScale <= 0f) return;
        var current = GetCurrentHeroGameObject();
        if (current == null) return;
        Vector3 p = current.transform.position;
        if (!ArenaRules.Finite(p.x) || !ArenaRules.Finite(p.y) ||
            p.y < 42f || p.y > 180f || p.x < -8f || p.x > 88f)
        {
            Log.Warn($"[Boundary] 越出战斗区域 {p}，返回梦境起点");
            DeathManager.Instance?.RequestRetry();
            return;
        }
        var body = current.GetComponent<Rigidbody2D>();
        float x = Mathf.Clamp(p.x, 2f, 78f);
        if (x != p.x)
        {
            current.transform.position = new Vector3(x, p.y, p.z);
            if (body != null && (p.x - x) * body.linearVelocity.x > 0f)
                body.linearVelocity = new Vector2(0, body.linearVelocity.y);
        }
    }
}
