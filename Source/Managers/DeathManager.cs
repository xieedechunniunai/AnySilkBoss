using System;
using System.Collections;
using GlobalEnums;
using UnityEngine;
using UnityEngine.SceneManagement;
using AnySilkBoss.Source.Tools;

namespace AnySilkBoss.Source.Managers;

/// <summary>一次死亡只建立一次重试。重载后由原版 Respawn 和 KIS 自己的钩子处理起身。</summary>
internal sealed class DeathManager : MonoBehaviour
{
    internal static DeathManager? Instance { get; private set; }
    internal static bool Retrying => Instance != null && Instance._pending;
    private bool _pending;
    private int _previousScene;
    private int _attempt;
    private Coroutine? _sequence;
    private GameObject? _deathVisual;
    private MeshRenderer? _hiddenActor;

    private void Awake() => Instance = this;
    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    internal void Cancel()
    {
        _pending = false;
        if (_sequence != null) StopCoroutine(_sequence);
        _sequence = null;
        EndPresentation();
    }

    // 只生成游戏的记忆死亡演出。不能执行 Die 或 PlayerDead 的首帧，它们还会写入死亡与存档状态。
    private float BeginPresentation(HeroController hero)
    {
        var actor = MemoryManager.GetCurrentHeroGameObject();
        var prefab = hero.heroDeathMemoryPrefab;
        if (actor == null || prefab == null) return 0f;
        try
        {
            var t = actor.transform;
            var fx = Instantiate(prefab, t.position, Quaternion.identity);
            _deathVisual = fx;
            fx.transform.localScale = Vector3.Scale(t.localScale, prefab.transform.localScale);
            var sprite = fx.GetComponent<tk2dSpriteAnimator>();
            if (sprite != null) sprite.Library = hero.GetComponent<tk2dSpriteAnimator>().Library;
            fx.SetActive(true);
            _hiddenActor = actor.GetComponent<MeshRenderer>();
            if (_hiddenActor != null) _hiddenActor.enabled = false;
            float delay = fx.GetComponent<HeroDeathSequence>()?.DeathWait ?? 2.75f;
            Log.Info($"[Retry] 记忆死亡演出 {fx.name} pos={t.position} wait={delay}");
            return Mathf.Clamp(delay, 0.4f, 5f);
        }
        catch (Exception e)
        {
            EndPresentation();
            Log.Warn($"[Retry] 记忆演出缺失，使用淡出重试: {e.Message}");
            return 0f;
        }
    }

    private void EndPresentation()
    {
        if (_hiddenActor != null) _hiddenActor.enabled = true;
        _hiddenActor = null;
        if (_deathVisual != null) Destroy(_deathVisual);
        _deathVisual = null;
    }

    internal void RequestRetry()
    {
        if (_pending || MemoryManager.Exiting || !MemoryManager.Protected) return;
        _pending = true;
        _previousScene = SceneManager.GetActiveScene().handle;
        _sequence = StartCoroutine(Retry(++_attempt));
    }

    private IEnumerator Retry(int attempt)
    {
        var manager = MemoryManager.Instance;
        if (manager == null) { _pending = false; yield break; }
        Log.Info($"[Retry {attempt}] 已截断死亡，steel={PlayerData.instance?.permadeathMode}");
        manager.FreezeForRetry();
        yield return null;

        // 不让上一局的场景完成事件或连续伤害误发补给。
        float deadline = Time.realtimeSinceStartup + 12f;
        while (GameManager.instance != null && GameManager.instance.IsInSceneTransition &&
               Time.realtimeSinceStartup < deadline)
            yield return null;
        var gm = GameManager.instance;
        if (!MemoryManager.InArena || gm == null || gm.IsInSceneTransition)
        {
            _pending = false;
            manager.TriggerExitMemory();
            yield break;
        }
        _previousScene = SceneManager.GetActiveScene().handle;
        var hero = HeroController.instance;
        if (hero != null) hero.cState.dead = true; // 令原版起身协程按死亡重置状态
        var duration = hero != null ? BeginPresentation(hero) : 0f;
        if (duration > 0f)
        {
            // 原版预制体自带粒子、震屏和黑幕。只在缺少预制体时手动淡黑。
            float remaining = duration;
            while (remaining > 0f && _pending && MemoryManager.InArena)
            {
                if (_hiddenActor != null) _hiddenActor.enabled = false;
                remaining -= Time.deltaTime;
                yield return null;
            }
        }
        else
        {
            gm.screenFader_fsm?.SendEvent("SCENE FADE OUT");
            yield return new WaitForSecondsRealtime(0.45f);
        }
        if (!_pending || !MemoryManager.InArena) yield break;

        try
        {
            manager.PrepareReload();
            gm.ReadyForRespawn(false);
        }
        catch (Exception ex)
        {
            Log.Error($"[Retry] 场景重载失败: {ex}");
            EndPresentation();
            gm.RespawningHero = false;
            _pending = false;
            manager.TriggerExitMemory();
        }
        deadline = Time.realtimeSinceStartup + 30f;
        while (_pending && Time.realtimeSinceStartup < deadline) yield return null;
        if (_pending)
        {
            Log.Error("[Retry] 等待梦境复起超时，退出挑战");
            _pending = false;
            manager.TriggerExitMemory();
        }
    }

    internal bool InReloadedScene => _pending && SceneManager.GetActiveScene().handle != _previousScene;

    internal void FinishRetry()
    {
        if (!InReloadedScene || !MemoryManager.InArena) return;
        EndPresentation();
        _pending = false;
        _sequence = null;
        Log.Info($"[Retry {_attempt}] 新场景复起完成，steel={PlayerData.instance.permadeathMode}");
    }

    internal static void RefillTools()
    {
        if (!MemoryManager.InArena || MemoryManager.Instance?.HasIsolatedTools != true)
        {
            Log.Error("[Tools] 当前没有独立工具副本，拒绝写入");
            return;
        }
        try
        {
            var pd = PlayerData.instance;
            int shards = pd.ShellShards, geo = pd.geo;
            int changed = 0;
            foreach (var tool in ToolItemManager.GetUnlockedTools())
            {
                if (tool == null || !tool.IsUnlocked || !tool.IsAutoReplenished() ||
                    !ToolItemManager.IsToolEquipped(tool.name)) continue;
                int capacity = ToolItemManager.GetToolStorageAmount(tool);
                int before = tool.SavedData.AmountLeft;
                if (before >= capacity || capacity <= 0) continue;
                tool.CollectFree(capacity - before);
                changed++;
                Log.Info($"[Tools] {tool.name}: {before} -> {tool.SavedData.AmountLeft}/{capacity}");
            }
            ToolItemManager.ReportAllBoundAttackToolsUpdated();
            Log.Info($"[Tools] 免费补给 {changed} 项；碎片 {shards}->{pd.ShellShards}，念珠 {geo}->{pd.geo}");
        }
        catch (Exception e) { Log.Error($"[Tools] 补给异常: {e}"); }
    }
}
