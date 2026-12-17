using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using GlobalEnums;
using AnySilkBoss.Source.Tools;
using AnySilkBoss.Source.Behaviours.Memory;

namespace AnySilkBoss.Source.Managers;

/// <summary>
/// 从入梦前建立快照到返场起身后还原，跨房间保管同一份玩家状态。
/// 剧情战和梦境共用 Cradle_03，只有持有快照的会话才能接管死亡和存档。
/// </summary>
internal sealed partial class MemoryManager : MonoBehaviour
{
    internal const string Entrance = "Cradle_03_Destroyed";
    internal const string Arena = "Cradle_03";
    internal const string MarkerName = "MemoryRespawnMarker";
    private static readonly Vector3 Spawn = new(40.13f, 133.5677f, 0);
    private static readonly Vector3 Return = new(49.7f, 133.5677f, 0);
    internal static MemoryManager? Instance { get; private set; }
    // 返场时先退出战斗规则，再撤销写盘保护。两者之间仍有原版起身和物品还原步骤。
    internal static bool Protected => Instance != null && Instance._snapshot != null;
    internal static bool IsInMemoryMode => Protected && !Instance!._returned;
    internal static bool InArena => IsInMemoryMode && SceneManager.GetActiveScene().name == Arena;
    internal static bool Exiting => Protected && Instance!._exiting;
    internal bool HasIsolatedTools => _snapshot?.Isolated == true;
    internal bool OwnsSpawn => Protected && (InArena || (_returned && _exiting));
    private MemorySnapshot? _snapshot;
    private bool _exiting, _returned, _busy, _enteredArena, _waitingForBind;
    // 重试会重新加载同名房间。跨帧操作必须比较代次，避免上一局的回调释放新一局的锁。
    private int _generation;
    private GameManager? _gm;
    private GameObject? _marker;
    private float _nextProbe, _started;
    private NeedolinHold _song;
    private bool _reportedMissingAudio;
    private bool _atEntrance;
    private AudioSource? _needolin;
    private bool _inputOwned;
    private CutsceneGuard _guard;
    private HeroController? _blockedHero;
    private MeshRenderer? _victoryMesh;
    private Rigidbody2D? _victoryBody;

    private void Awake()
    {
        Instance = this;
        SceneManager.activeSceneChanged += SceneChanged;
        Subscribe();
        _atEntrance = SceneManager.GetActiveScene().name == Entrance;
    }

    private void Subscribe()
    {
        if (_gm != null && _gm == GameManager.UnsafeInstance) return;
        if (_gm != null) _gm.OnFinishedEnteringScene -= FinishedEntering;
        _gm = GameManager.UnsafeInstance;
        if (_gm != null) _gm.OnFinishedEnteringScene += FinishedEntering;
    }

    private void OnDestroy()
    {
        SceneManager.activeSceneChanged -= SceneChanged;
        if (_gm != null) _gm.OnFinishedEnteringScene -= FinishedEntering;
        if (Instance != this) return;
        Close("manager destroyed");
        Instance = null;
    }

    private void SceneChanged(Scene from, Scene to)
    {
        Subscribe();
        _generation++;
        _needolin = null;
        _nextProbe = 0;
        _reportedMissingAudio = false;
        _song.Reset(waitForRelease: Protected);
        _atEntrance = to.name == Entrance;
        CleanupMarker();
        if (from.name == Arena || to.name == Arena)
        {
            MemorySpikeFloorBehavior.ResetSystem();
            DamageStackManager.Reset();
        }
        if (to.name == "Menu_Title" || to.name == "Quit_To_Menu" || to.name == "PermaDeath")
        {
            Close("menu");
            GetComponent<FWPinManager>()?.CleanupPool();
            GetComponent<FWBlastManager>()?.CleanupPool();
            GetComponent<LaceCircleSlashManager>()?.Cleanup();
            GetComponent<SingleWebManager>()?.CleanupPool();
            GetComponent<BigSilkBallManager>()?.CleanupPrefab();
            return;
        }
        if (!Protected) return;
        if (!_snapshot!.Owns(PlayerData.instance))
        {
            Close("changed player data");
            return;
        }
        _started = Time.realtimeSinceStartup;
        _busy = true;
        if (to.name == Arena)
        {
            _enteredArena = true;
            _returned = false;
            SetForceCurrentSceneMemoryFlag(true);
            SpawnPoint();
            StartCoroutine(EnsureMap(_generation));
            Log.Info($"[Memory] 进入战斗场景 {to.handle}，retry={DeathManager.Retrying}");
        }
        else if (to.name == Entrance)
        {
            _returned = _exiting = true;
            SetForceCurrentSceneMemoryFlag(false);
            SpawnPoint();
        }
        else
        {
            // 外部模组可能绕开 BeginSceneTransition，及时释放保护，不污染其他房间。
            Close($"unexpected scene {to.name}");
        }
    }

    private IEnumerator EnsureMap(int generation)
    {
        for (int i = 0; generation == _generation && InArena && i < 180; i++)
        {
            var sm = _gm?.sm;
            if (sm != null && sm.gameObject.scene == SceneManager.GetActiveScene())
            {
                sm.mapZone = MapZone.MEMORY;
                CustomSceneManager.IncrementVersion();
                SetForceCurrentSceneMemoryFlag(true);
                yield break;
            }
            yield return null;
        }
        if (generation == _generation && InArena) TriggerExitMemory();
    }

    internal Transform SpawnPoint()
    {
        if (_marker != null && _marker.scene == SceneManager.GetActiveScene())
            return _marker.transform;
        CleanupMarker();
        _marker = new GameObject(MarkerName);
        _marker.transform.position = _returned ? Return : Spawn;
        var marker = _marker.AddComponent<RespawnMarker>();
        marker.respawnFacingRight = true;
        marker.customWakeUp = false;
        // AddComponent 不会像场景反序列化一样创建这两个可选覆盖对象。
        marker.customFadeDuration ??= new();
        marker.overrideMapZone ??= new();
        return marker.transform;
    }

    private void CleanupMarker()
    {
        if (_marker != null)
        {
            _marker.SetActive(false);
            Destroy(_marker);
        }
        _marker = null;
    }

    private void FinishedEntering()
    {
        if (!Protected || !_busy || _gm == null) return;
        if (_returned)
        {
            StartCoroutine(FinishAfterWake(_generation));
            return;
        }
        if (!InArena || _exiting || (DeathManager.Retrying && !DeathManager.Instance!.InReloadedScene)) return;
        StartCoroutine(FinishAfterWake(_generation));
    }

    private IEnumerator FinishAfterWake(int generation)
    {
        // 让原版 / KIS 完成最后的 ResetTempRespawn、输入和动画恢复。
        yield return null;
        if (generation != _generation || !_busy || !Protected) yield break;
        if (_returned)
        {
            Close("returned");
            yield break;
        }
        if (!InArena || _exiting || _gm == null) yield break;
        bool isolated = HasIsolatedTools;
        bool memory = _gm.IsMemoryScene();
        bool guarded = Plugin.CanEnterMemory();
        if (!isolated || !memory || !guarded)
        {
            Log.Error($"[Guard] 入场复核失败，终止挑战 isolated={isolated}, memory={memory}, protected={guarded}");
            TriggerExitMemory();
            yield break;
        }
        if (DeathManager.Retrying) DeathManager.Instance!.FinishRetry();
        else
        {
            // 与原版 EnteredNewMapZone 一样，首次进入不移除已有的蓝血。
            HeroController.instance?.SuppressRefillSound(2);
            EventRegister.SendEvent("END FOLLOWERS INSTANT");
            HeroController.instance?.MaxHealthKeepBlue();
        }
        if (IsCurrentPlayerHornet())
        {
            try { _snapshot!.PrepareLiquids(); }
            catch (Exception ex) { Log.Warn($"[Tools] 复位空瓶状态失败: {ex.Message}"); }
            DeathManager.RefillTools();
        }
        _busy = false;
        PlayerData.instance.disablePause = false;
        ReleaseInput();
        Log.Info($"[Memory] 就绪 scene={_gm.GetSceneNameString()}, map={_gm.GetCurrentMapZoneEnum()}, hero={GetCurrentHeroGameObject()?.transform.position}");
        Cleanup("入梦状态日志", ReportStatus);
    }

    private void Update()
    {
        Subscribe();
        if (_gm == null) return;
        if (Protected && !_snapshot!.Owns(PlayerData.instance))
        {
            Close("profile switched");
            return;
        }
        // 等待玩家按聚集时还没请求切场，不能让切场超时把玩家送走。
        if (_busy && !_waitingForBind && Time.realtimeSinceStartup - _started > 25f && !_gm.IsInSceneTransition)
        {
            Log.Error("[Memory] 场景进入超时，启动恢复");
            if (InArena && !_exiting) TriggerExitMemory();
            else if (InArena) RecoverFailedExit();
            else Close("transition timeout");
            return;
        }
        if (!_atEntrance && !InArena) return;
        var hero = HeroController.instance;
        if (_busy || _gm.IsInSceneTransition || hero == null || hero.cState.dead || DeathManager.Retrying)
        {
            _song.Interrupt("切场、过场或重生中");
            return;
        }

        if (_needolin == null && Time.unscaledTime >= _nextProbe)
        {
            _nextProbe = Time.unscaledTime + 0.5f;
            _needolin = hero.gameObject.transform.Find("Sounds/Needolin Memory")?.GetComponent<AudioSource>();
            if (_needolin == null && !_reportedMissingAudio)
            {
                _reportedMissingAudio = true;
                Log.Warn("[Needolin] 暂未找到 Sounds/Needolin Memory，继续检测");
            }
            else if (_needolin != null)
                Log.Info($"[Needolin] 已找到挽歌音源 scene={SceneManager.GetActiveScene().name}, playing={_needolin.isPlaying}");
        }
        if (_needolin == null)
        {
            _song.Interrupt("音源已释放");
            return;
        }

        bool playing = _needolin.isPlaying;
        bool pressed = _gm.inputHandler?.inputActions?.DreamNail?.IsPressed == true;
        string? blocked = !playing ? null :
            _gm.isPaused || Time.timeScale <= 0f ? "游戏暂停" :
            ClimbLock.Active ? "攀升演出中" :
            SaveInProgress ? "正在保存" :
            _atEntrance && Vector3.Distance(hero.gameObject.transform.position, Return) > 15f ? "超出残骸范围" : null;
        bool leaving = InArena;
        if (!_song.Tick(playing, pressed, leaving, blocked, Time.deltaTime)) return;
        if (leaving) TriggerExitMemory(true);
        else Enter();
    }

    // SaveStats.IsAct3 就是 blackThreadWorld。GetSaveGameData 还有刷新成就及更新计时的副作用。
    private static bool CheckIsAct3() => PlayerData.instance?.blackThreadWorld == true;

    internal void Enter()
    {
        if (Protected || !_atEntrance || SceneManager.GetActiveScene().name != Entrance || _gm == null ||
            _gm.IsInSceneTransition || SaveInProgress)
        {
            Log.Warn($"[Memory] 入口不可用 scene={SceneManager.GetActiveScene().name}, protected={Protected}, " +
                     $"transition={_gm?.IsInSceneTransition}, saving={SaveInProgress}");
            return;
        }
        var pd = PlayerData.instance;
        if (pd == null || !CheckIsAct3() || pd.health <= 0)
        {
            Log.Warn($"[Memory] 不满足入梦条件 act3={pd?.blackThreadWorld}, hp={pd?.health}");
            return;
        }
        bool guarded = Plugin.CanEnterMemory();
        if (!guarded || DeathManager.Instance == null)
        {
            Log.Error($"[Guard] 死亡保护不完整，拒绝开启梦境 patches={guarded}, manager={DeathManager.Instance != null}");
            return;
        }
        try
        {
            _enteredArena = false;
            _snapshot = new MemorySnapshot(pd, _gm);
            _snapshot.Begin();
            _busy = true;
            _started = Time.realtimeSinceStartup;
            Freeze(fadeNeedolin: true);
            StartCoroutine(Travel(false, true));
        }
        catch (Exception e) { Log.Error($"[Memory] 入场取消: {e}"); Close("entry failed"); }
    }

    internal const string VictoryComplete = "Dream First Bind Complete";

    internal void TriggerExitMemory(bool music = false) => BeginExit(music, false, null);

    internal void BeginVictory(PlayMakerFSM? sequence) => BeginExit(false, true, sequence);

    private void BeginExit(bool music, bool victory, PlayMakerFSM? sequence)
    {
        if (!InArena || _exiting) return;
        _exiting = _busy = true;
        _waitingForBind = victory;
        _started = Time.realtimeSinceStartup;
        DeathManager.Instance?.Cancel();
        ClearFight();
        Freeze(fadeNeedolin: music);
        if (victory) StartCoroutine(VictoryReturn(_generation, sequence));
        else StartCoroutine(Travel(true, music));
    }

    private IEnumerator VictoryReturn(int generation, PlayMakerFSM? sequence)
    {
        // 原版终局用替身演出，直到返场 Respawn 才恢复本体。等待按键期间继续保护存档。
        Log.Info("[Memory] 击破，开始聚集演出");
        var actor = GetCurrentHeroGameObject();
        if (actor != null)
        {
            if (actor.TryGetComponent<MeshRenderer>(out var mesh) && mesh.enabled) _victoryMesh = mesh;
            if (actor.TryGetComponent<Rigidbody2D>(out var body) && body.bodyType == RigidbodyType2D.Dynamic)
                _victoryBody = body;
        }
        bool Current() => generation == _generation && InArena && _exiting && _waitingForBind;
        string? previous = null;
        float stalled = 0f;
        bool pressed = false;
        while (Current() && sequence != null && sequence.isActiveAndEnabled)
        {
            var state = sequence.ActiveStateName;
            if (state != previous)
            {
                previous = state;
                stalled = 0f;
                if (state == "Ready 1") Log.Info("[Memory] 等待首次聚集");
                // 每帧可能经过多个短状态，三者均只能由 Ready 1 收到 BIND 后抵达。
                if (!pressed && state is "Bind 1" or "Bind Burst 1" or VictoryComplete)
                {
                    pressed = true;
                    Log.Info("[Memory] 已按下聚集");
                }
            }
            if (state == VictoryComplete) break;
            // Ready 1 可以无限等待。只有其他动画失去结束事件时，才切换到按键后备路径。
            if (state != "Ready 1" && (stalled += Time.deltaTime) > 12f) break;
            yield return null;
        }
        if (!Current()) yield break;
        if (previous != VictoryComplete)
            Log.Warn($"[Memory] 终局演出中断 state={previous ?? "未加载"}, bind={pressed}");
        if (!pressed)
        {
            // 资源或 FSM 不兼容时也必须等一次新按下，不能因超时或一直按住而自动离梦。
            Cleanup("聚集提示", () => ControlReminder.AddReminder(new ControlReminder.SingleConfig
            {
                Text = new TeamCherry.Localization.LocalisedString("Prompts", "PROMPT_BIND"),
                Button = HeroActionButton.CAST, DisappearEvent = "BOSS BIND DOWN", FadeInTime = 0.2f
            }, true));
            yield return null;
            while (Current() && (_gm == null || _gm.isPaused || _gm.inputHandler?.inputActions?.Cast.WasPressed != true))
                yield return null;
            if (!Current()) yield break;
            EventRegister.SendEvent("BOSS BIND DOWN");
        }
        _waitingForBind = false;
        _started = Time.realtimeSinceStartup;
        Log.Info("[Memory] 首次聚集结束，返回入场点");
        yield return Travel(true, false);
    }

    private IEnumerator Travel(bool leaving, bool animation)
    {
        int generation = _generation;
        if (animation)
        {
            var animator = GetCurrentHeroGameObject()?.GetComponent<tk2dSpriteAnimator>();
            if (animator != null && animator.Library != null)
            {
                if (animator.Library.GetClipByName("Abyss Kneel") != null) animator.Play("Abyss Kneel");
                yield return new WaitForSecondsRealtime(0.8f);
                if (generation != _generation || !Protected) yield break;
                if (animator != null && animator.Library.GetClipByName("Kneel To Prostrate") != null)
                    animator.Play("Kneel To Prostrate");
                yield return new WaitForSecondsRealtime(1f);
            }
        }
        yield return null; // 不在 Harmony 拦截栈中递归发起切场
        while (_gm != null && _gm.IsInSceneTransition && Protected && generation == _generation)
            yield return null;
        if (!Protected || generation != _generation || _gm == null) yield break;
        try
        {
            _snapshot!.ClearTemporarySpawn();
            _gm.RespawningHero = true;
            _gm.BeginSceneTransition(new GameManager.SceneLoadInfo
            {
                SceneName = leaving ? Entrance : Arena,
                EntryGateName = MarkerName,
                HeroLeaveDirection = GatePosition.unknown,
                WaitForSceneTransitionCameraFade = true,
                Visualization = GameManager.SceneLoadVisualizations.Default
            });
            Log.Info($"[Memory] 请求切场，退出={leaving}");
        }
        catch (Exception ex)
        {
            Log.Error($"[Memory] 切场异常: {ex}");
            _gm.RespawningHero = false;
            if (leaving) RecoverFailedExit();
            else Close("load failed");
        }
    }

    private void RecoverFailedExit()
    {
        // 仍留在挑战房间时不可撤销死亡保护。
        _exiting = _busy = false;
        _song.Reset(waitForRelease: true);
        SetForceCurrentSceneMemoryFlag(true);
        if (_gm != null) _gm.RespawningHero = false;
        var hero = HeroController.instance;
        if (hero != null)
        {
            hero.cState.dead = false;
            hero.MaxHealth();
            hero.transform.position = Spawn;
        }
        PlayerData.instance.disablePause = false;
        _gm?.screenFader_fsm?.SendEvent("SCENE FADE IN");
        ReleaseInput();
    }

    internal void ResetArenaForRetry() => _snapshot?.ResetArena();

    internal void PrepareReload()
    {
        _snapshot?.ResetArena();
        _snapshot?.ClearTemporarySpawn();
        _busy = true;
        _started = Time.realtimeSinceStartup;
    }

    internal void FreezeForRetry()
    {
        _busy = true;
        _started = Time.realtimeSinceStartup;
        ClearFight();
        Freeze();
    }

    private void Freeze(bool fadeNeedolin = false)
    {
        var hero = HeroController.instance;
        if (hero == null) return;
        PlayerData.instance.disablePause = true;
        if (!_inputOwned)
        {
            _guard.Begin(this, hero);
            _inputOwned = true;
            _blockedHero = hero;
            hero.AddInputBlocker(this);
        }
        if (fadeNeedolin && _needolin != null && _needolin.isPlaying && _needolin.clip != null)
            StartCoroutine(NeedolinTail(_needolin));
        EventRegister.SendEvent("FSM CANCEL");
        hero.ResetInputQueues();
        hero.CancelAttack();
        hero.RelinquishControl();
        hero.StopAnimationControl();
        hero.AffectedByGravity(false);
        var body = hero.GetComponent<Rigidbody2D>();
        if (body != null) body.linearVelocity = Vector2.zero;
    }

    // 全局技能取消会立即 Stop 原音源。取当前播放帧延续原版 End Needolin 的短淡出。
    private IEnumerator NeedolinTail(AudioSource original)
    {
        var tail = new GameObject("Needolin tail").AddComponent<AudioSource>();
        try
        {
            tail.playOnAwake = false;
            tail.clip = original.clip;
            tail.outputAudioMixerGroup = original.outputAudioMixerGroup;
            float volume = original.volume;
            tail.volume = volume;
            tail.pitch = original.pitch;
            tail.loop = original.loop;
            tail.timeSamples = original.timeSamples;
            tail.Play();
            const float fade = 0.2f;
            float start = Time.unscaledTime;
            while (tail != null && Time.unscaledTime - start < fade)
            {
                tail.volume = volume * (1f - (Time.unscaledTime - start) / fade);
                yield return null;
            }
        }
        finally
        {
            if (tail != null) Destroy(tail.gameObject);
        }
    }

    private void ReleaseInput()
    {
        // 切场失败时原版 Respawn 不会运行。只恢复本次演出前确实可见、可受物理驱动的本体。
        if (_victoryMesh != null) _victoryMesh.enabled = true;
        if (_victoryBody != null && _victoryBody.bodyType == RigidbodyType2D.Kinematic)
            _victoryBody.bodyType = RigidbodyType2D.Dynamic;
        _victoryMesh = null;
        _victoryBody = null;
        if (!_inputOwned) return;
        _guard.End();
        _inputOwned = false;
        if (_blockedHero != null) _blockedHero.RemoveInputBlocker(this);
        _blockedHero = null;
        var hero = HeroController.instance;
        if (hero == null) return;
        hero.AffectedByGravity(true);
        hero.RegainControl();
        hero.StartAnimationControl();
    }

    private static void Cleanup(string label, Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Warn($"[Memory] 清理 {label}: {ex.Message}"); }
    }

    internal void ClearFight()
    {
        Cleanup("攀升", ClimbLock.CancelActive);
        if (InArena && (Exiting || DeathManager.Retrying))
            Cleanup("停招", () => GameObject.Find("Silk Boss")?.GetComponent<MemoryPhaseControlBehavior>()?.StopForDeparture());
        MemorySpikeFloorBehavior.ResetSystem();
        if (Exiting || DeathManager.Retrying) MemorySpikeFloorBehavior.PauseSpikeSystem();
        DamageStackManager.Reset();
        Cleanup("大丝球", () => GetComponent<BigSilkBallManager>()?.ResetBigSilkBallPhaseEffects("memory boundary"));
        Cleanup("丝球", () => GetComponent<SilkBallManager>()?.RecycleAllActiveSilkBalls());
        Cleanup("丝网", () => GetComponent<SingleWebManager>()?.ClearPool());
        Cleanup("飞针", () => GetComponent<FWPinManager>()?.RecycleAllPinProjectiles());
        Cleanup("爆破", () => GetComponent<FWBlastManager>()?.RecycleAllBombBlasts());
        Cleanup("环斩", () => GetComponent<LaceCircleSlashManager>()?.DeactivateAll());
        Cleanup("领域", () => GetComponentInChildren<DomainBehavior>(true)?.ResetDomain());
    }

    private void Close(string reason)
    {
        if (_snapshot == null) return;
        _generation++;
        DeathManager.Instance?.Cancel();
        ClearFight();
        _busy = _exiting = _returned = _waitingForBind = false;
        _song.Reset(waitForRelease: true);
        CleanupMarker();
        SetForceCurrentSceneMemoryFlag(false);
        var snapshot = _snapshot;
        Cleanup("输入", ReleaseInput);
        // 正常离场由 GameManager.EnteredNewMapZone 完成。未走原版换区事件时才补齐。
        if (_enteredArena && snapshot.Owns(PlayerData.instance) && PlayerData.instance.HasStoredMemoryState &&
            HeroController.instance != null && reason != "menu")
        {
            Cleanup("原版记忆状态", () =>
            {
                var hero = HeroController.instance;
                hero.SuppressRefillSound(2);
                GameBindings.Resolve(typeof(HeroController), "ClearEffectsInstant", typeof(void))
                    .Invoke(hero, null);
                PlayerData.instance.PreMemoryState.Apply(hero);
                PlayerData.instance.HasStoredMemoryState = false;
                hero.UpdateBlueHealth();
                EventRegister.SendEvent("HEALTH UPDATE");
                PlayerData.instance.ClearToolAmountsOverride();
                EventRegister.SendEvent("END FOLLOWERS INSTANT");
            });
        }
        snapshot.Restore(_enteredArena);
        _snapshot = null;
        _enteredArena = false;
        MemorySpikeFloorBehavior.ResetSystem();

        if (reason == "menu" || !snapshot.Owns(PlayerData.instance))
        {
            Log.Info($"[Memory] 会话结束 {reason}");
            return;
        }
        try
        {
            ToolItemManager.SendEquippedChangedEvent(true);
            ToolItemManager.ReportAllBoundAttackToolsUpdated();
            GameCameras.instance?.silkSpool?.RefreshSilk();
            EventRegister.SendEvent("HEALTH UPDATE");
        }
        catch (Exception ex) { Log.Warn($"[Memory] 界面刷新: {ex.Message}"); }
        Log.Info($"[Memory] 会话结束 {reason}");
        if (reason == "returned") Cleanup("离梦状态日志", ReportStatus);
    }
}
