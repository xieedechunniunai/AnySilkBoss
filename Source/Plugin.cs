using AnySilkBoss.Source.Behaviours.Normal;
using System.Collections;
using BepInEx;
using HarmonyLib;
using AnySilkBoss.Source.Patches;
using AnySilkBoss.Source.Behaviours;
using UnityEngine;
using UnityEngine.SceneManagement;
using AnySilkBoss.Source.Tools;
using AnySilkBoss.Source.Managers;
using AnySilkBoss.Source.Handlers;
using System.Linq;
namespace AnySilkBoss.Source;

/// <summary>
/// The main plugin class.
/// </summary>
[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    private static Harmony _harmony = null!;
    private GameObject AnySilkBossManager = null!;

    // 全局状态
    public static Plugin Instance { get; private set; } = null!;
    public static bool IsBossSaveLoaded { get; set; } = false;
    public static string? OriginalSaveBackupPath { get; set; } = null;
    public static bool IsInBossRoom { get; set; } = false;
    public static string? CurrentSaveFileName { get; set; } = null;

    private void Awake()
    {
        Log.Init(Logger);
        Plugin.Instance = this;

        SceneManager.activeSceneChanged += OnSceneChange;

        // 延迟应用Harmony补丁，等待游戏完全初始化
        StartCoroutine(DelayedPatchApplication());

        Log.Info("AnySilkBoss plugin loaded!");
    }

    private IEnumerator DelayedPatchApplication()
    {
        // 等待几帧，确保游戏完全初始化
        yield return new WaitForSecondsRealtime(1f);

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        // 安全链必须独立安装。任一关键入口失败时，其他功能可以运行，但不开放记忆入口。
        bool guard = Install("死亡与保存", () => DeathPatches.Install(_harmony));
        guard &= Install("梦境场景", () => _harmony.PatchAll(typeof(MemoryCustomSceneManagerPatch)));
        guard &= Install("梦境切换", () => _harmony.PatchAll(typeof(MemorySceneTransitionPatch)));
        guard &= Install("梦境平台", () => _harmony.PatchAll(typeof(MemoryPlatformPatches)));
        guard &= Install("Boss", () => _harmony.PatchAll(typeof(BossPatches)));
        _guardInstalled = guard;
        Install("标题", () => _harmony.PatchAll(typeof(I18nPatches)));
        Install("减伤", () => _harmony.PatchAll(typeof(DamageReductionPatches)));
        Install("拼刀", () => _harmony.PatchAll(typeof(MemoryClashTinkPatch)));
        Install("下劈", () => _harmony.PatchAll(typeof(MemoryParryDownspikePatch)));
        Install("重叠伤害", () => _harmony.PatchAll(typeof(HeroDamageStackPatch)));
        Install("纹章", () => _harmony.PatchAll(typeof(ToolItemPatches)));
        Install("附加场景", () => AssetManager.InstallPreviewGuard(_harmony));
        Install("音乐", () => AudioHandler.ApplyPatches(_harmony));
        StartCoroutine(AudioHandler.Preload());
        Log.Info($"[Guard] dreamReady={CanEnterMemory()}");
    }

    private static bool _guardInstalled;

    internal static bool CanEnterMemory() => _guardInstalled && DeathPatches.VerifyForEntry(_harmony);

    private static bool Install(string label, System.Action install)
    {
        try
        {
            install();
            Log.Info($"[Patch OK] {label}");
            return true;
        }
        catch (System.Exception error)
        {
            Log.Error($"[Patch FAILED] {label}: {error}");
            return false;
        }
    }

    private void OnSceneChange(Scene oldScene, Scene newScene)
    {
        // 更新是否在Boss房间的状态
        Plugin.IsInBossRoom = newScene.name == "Cradle_03";
        if (!IsInBossRoom)
        {
            AudioHandler.Restore();
            RubbleRockBehavior.ReleaseTextures();
        }

        // 当切换到主菜单时，清空所有丝球池和缓存
        if (newScene.name == "Menu_Title")
        {
            Log.Info("[Plugin] 切换到主菜单，清空丝球池和缓存...");
            var silkBallManager = AnySilkBossManager?.GetComponent<SilkBallManager>();
            if (silkBallManager != null)
            {
                silkBallManager.ResetOnReturnToMenu();
            }
            return;
        }

        if (newScene.name == "Cradle_03" && MemoryManager.IsInMemoryMode)
        {
            // 重置所有平台状态
            StartCoroutine(ResetBossPlatformsDelay(newScene));
            DamageStackManager.Reset();
        }

        // 当从主菜单加载存档时创建管理器
        if (oldScene.name == "Menu_Title")
        {
            CreateManager();
            
            // 初始化协程自行等待资源就绪，并在创建对象池前重新查询玩家。
            AnySilkBossManager?.GetComponent<SilkBallManager>()?.ReinitializeOnEnterGame();
        }
    }

    private void CreateManager()
    {
        // 查找是否已存在持久化管理器
        AnySilkBossManager = GameObject.Find("AnySilkBossManager");
        if (AnySilkBossManager == null)
        {
            AnySilkBossManager = new GameObject("AnySilkBossManager");
            UnityEngine.Object.DontDestroyOnLoad(AnySilkBossManager);

            // 添加资源管理器组件
            var assetManager = AnySilkBossManager.AddComponent<AssetManager>();

            // 添加 DamageHero 事件管理器组件
            AnySilkBossManager.AddComponent<DamageHeroEventManager>();

            // 添加丝球管理器组件
            AnySilkBossManager.AddComponent<SilkBallManager>();

            // 添加大丝球管理器组件
            AnySilkBossManager.AddComponent<BigSilkBallManager>();

            // 添加 Memory 模式管理器组件
            AnySilkBossManager.AddComponent<MemoryManager>();
            // 添加死亡管理器组件
            AnySilkBossManager.AddComponent<DeathManager>();

            // 添加单根丝线管理器组件
            AnySilkBossManager.AddComponent<SingleWebManager>();

            // 添加 First Weaver Pin 管理器组件
            AnySilkBossManager.AddComponent<FWPinManager>();

            // 添加 First Weaver Blast 管理器组件
            AnySilkBossManager.AddComponent<FWBlastManager>();

            // 添加 LaceCircleSlash 管理器组件
            AnySilkBossManager.AddComponent<LaceCircleSlashManager>();

            Log.Info("创建持久化管理器和所有组件");

            // 启动预加载所有外部资源的协程
            StartCoroutine(assetManager.PreloadAllExternalAssets());
            // 从菜单直接读入 Cradle_03 时，新组件可能错过了 sceneLoaded。
            var current = SceneManager.GetActiveScene();
            if (current.name == MemoryManager.Arena)
            {
                AnySilkBossManager.GetComponent<BigSilkBallManager>().OnSceneLoaded(current, LoadSceneMode.Single);
                AnySilkBossManager.GetComponent<SingleWebManager>().OnSceneLoaded(current, LoadSceneMode.Single);
                AnySilkBossManager.GetComponent<FWPinManager>().OnSceneLoaded(current, LoadSceneMode.Single);
                AnySilkBossManager.GetComponent<FWBlastManager>().OnSceneLoaded(current, LoadSceneMode.Single);
                AnySilkBossManager.GetComponent<LaceCircleSlashManager>().OnSceneLoaded(current, LoadSceneMode.Single);
            }
        }
        else
        {
            Log.Info("找到已存在的持久化管理器");
        }
    }

    private IEnumerator ResetBossPlatformsDelay(Scene scene)
    {
        yield return new WaitForSeconds(2.5f);
        if (MemoryManager.InArena && scene == SceneManager.GetActiveScene()) ResetBossPlatforms();
    }
    /// <summary>
    /// 重置 Boss 房间的所有平台状态（将倒塌的平台恢复）
    /// </summary>
    private void ResetBossPlatforms()
    {
        try
        {
            if (IsInBossRoom)
            {
                // 查找所有包含 cradle_plat 的物品
                var scene = SceneManager.GetActiveScene();
                var allObjects = scene.GetRootGameObjects().SelectMany(root =>
                    root.GetComponentsInChildren<Transform>(true)).Select(t => t.gameObject).ToList();
                var cradlePlats = allObjects.Where(x => x.name.Contains("cradle_plat") && !x.name.Contains("spike")).ToList();
                var cradleSpikePlats = allObjects.Where(x => x.name.Contains("cradle_spike_plat")).ToList();
                // 处理 cradle_plat：禁用子物品 crank_hit 并重置位置
                foreach (var plat in cradlePlats)
                {
                    Transform crankHit = plat.transform.Find("crank_hit");
                    if (crankHit != null)
                    {
                        crankHit.gameObject.SetActive(false);
                    }
                    // 重置特定平台的位置
                    switch (plat.name)
                    {
                        case "cradle_plat (6)":
                            plat.transform.position = new Vector3(39.81f, 58.35f, -0.2602f);
                            Log.Info($"重置 {plat.name} 的位置");
                            break;
                        case "cradle_plat (1)":
                            plat.transform.position = new Vector3(49.01f, 64.94f, -0.2602f);
                            Log.Info($"重置 {plat.name} 的位置");
                            break;
                        case "cradle_plat (7)":
                            plat.transform.position = new Vector3(31.81f, 80.87f, -0.2602f);
                            Log.Info($"重置 {plat.name} 的位置");
                            break;
                        case "cradle_plat (8)":
                            plat.transform.position = new Vector3(48.9f, 93.74f, -0.2602f);
                            Log.Info($"重置 {plat.name} 的位置");
                            break;
                        case "cradle_plat":
                            plat.transform.position = new Vector3(31.27f, 108.25f, -0.2602f);
                            Log.Info($"重置 {plat.name} 的位置");
                            break;
                    }
                }

                // 处理 cradle_spike_plat：修改 spikes hit 的 DamageHero 组件
                foreach (var spikePlat in cradleSpikePlats)
                {
                    foreach (var hit in spikePlat.GetComponentsInChildren<DamageHero>(true))
                    {
                        if (!hit.name.StartsWith("spikes hit", System.StringComparison.OrdinalIgnoreCase)) continue;
                        hit.damageDealt = 2;
                        hit.hazardType = GlobalEnums.HazardType.NON_HAZARD;
                    }
                }
            }
        }
        catch (System.Exception ex)
        {
            Log.Error($"重置平台失败: {ex.Message}");
            Log.Error($"堆栈跟踪: {ex.StackTrace}");
        }
    }

    private void OnDestroy()
    {
        SceneManager.activeSceneChanged -= OnSceneChange;
        _guardInstalled = false;
        if (AnySilkBossManager != null) Destroy(AnySilkBossManager);
        RubbleRockBehavior.ReleaseTextures();
        AudioHandler.Restore(true);
        _harmony?.UnpatchSelf();
    }
}
