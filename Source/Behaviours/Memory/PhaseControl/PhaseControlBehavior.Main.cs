using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using TMProOld;
using AnySilkBoss.Source.Managers;
using AnySilkBoss.Source.Tools;
using static AnySilkBoss.Source.Tools.FsmStateBuilder;
namespace AnySilkBoss.Source.Behaviours.Memory
{
    /// <summary>
    /// 阶段控制器行为
    /// 负责管理Boss的各个阶段和血量
    /// </summary>
    internal partial class MemoryPhaseControlBehavior : MonoBehaviour
    {
        // FSM引用
        private PlayMakerFSM _phaseControl = null!;

        // 阶段状态变量
        private FsmInt _currentPhase = 1;
        private bool[] _phaseFlags = new bool[9]; // P1-P6 + 硬直 + 背景破坏 + 初始状态

        // 血量修改标志
        private bool _hpModified = false;
        // 大招相关
        private Managers.BigSilkBallManager? _bigSilkBallManager;
        private GameObject? _currentBigSilkBall;
        private bool _bigSilkBallTriggered = false;  // 确保只触发一次
        private int _originalLayer = 11;             // 保存Boss原始图层（默认Enemies）

        // 大招事件标记
        private readonly BigBallSequence _ballSequence = new();

        // BOSS原始状态（用于大招期间调整和恢复）
        private float _originalBossZ = 0f;           // BOSS原始Z轴
        private Vector3 _originalBossScale;          // BOSS原始Scale
        private GameObject? _bossHaze;

        private GameObject? _bossHaze2;
        // Hair原始状态（Hair是BOSS的兄弟物体，需要同步调整）
        private Transform? _hairTransform;           // Hair Transform引用
        private float _originalHairZ = 0f;           // Hair原始Z轴
        private Vector3 _originalHairScale;          // Hair原始Scale

        // 新增缓存对象
        private GameObject? _handLObj;
        private GameObject? _handRObj;
        private GameObject[] _allFingerBlades = new GameObject[6];

        // 攻击控制器引用
        private PlayMakerFSM? _attackControl;
        private MemoryAttackControlBehavior? _attackControlBehavior;

        // 爬升阶段相关标志
        private bool _climbCompleteEventSent = false;
        private bool _climbAttackEventSent = false;  // 标记CLIMB PHASE ATTACK是否已发送

        // Boss Control FSM引用
        private PlayMakerFSM? _bossControl;

        // Boss Scene 引用
        private GameObject? _bossScene;

        // Web Strand Catch Effect 替身引用
        private GameObject? _webStrandCatchEffect;

        // 丝线缠绕动画相关
        private GameObject? _silkYankPrefab;  // Silk_yank原始物体引用
        private GameObject[] _silkYankClones = new GameObject[5];  // 五个克隆体（上、左上、右上、左下、右下）
        private bool _silkYankInitialized = false;  // 是否已初始化

        // FSM变量引用（用于丝线动画的FSM Action）
        private FsmGameObject[] _fsmSilkYankClones = new FsmGameObject[5];
        private FsmGameObject? _fsmHero;
        private FsmFloat? _fsmHeroX;
        private FsmFloat? _fsmHeroY;

        private void Start() => StartCoroutine(DelayedSetup());

        internal void StopForDeparture()
        {
            StopAllCoroutines();
            _ballSequence.Begin(null);
            if (_currentBigSilkBall != null) _currentBigSilkBall.SetActive(false);
            var attacks = _attackControlBehavior ?? GetComponent<MemoryAttackControlBehavior>();
            if (attacks != null) attacks.StopForDeparture();
            if (_bossControl != null && _bossControl.isActiveAndEnabled)
            {
                _bossControl.Fsm.KillDelayedEvents();
                if (_bossControl.ActiveStateName != "Move Stop" && _phaseControl?.ActiveStateName != "Death Hit")
                    _bossControl.SendEvent("MOVE STOP");
            }
            EventRegister.SendEvent("ATTACK CLEAR");
        }

        private void OnDisable()
        {
            ClimbLock.Release(this);
            _attackControlBehavior?.StopClimbAttacks();
            foreach (var strand in _silkYankClones)
                if (strand != null) strand.SetActive(false);
            if (_webStrandCatchEffect != null) _webStrandCatchEffect.SetActive(false);
            (_bigSilkBallManager ?? BigSilkBallManager.Instance)
                ?.ResetBigSilkBallPhaseEffects("memory phase control disabled");
        }

        private void OnDestroy()
        {
            ClimbLock.Release(this);
            foreach (var strand in _silkYankClones)
                if (strand != null) Destroy(strand);
            (_bigSilkBallManager ?? BigSilkBallManager.Instance)
                ?.ResetBigSilkBallPhaseEffects("memory phase control destroyed");
        }

        /// <summary>
        /// 延迟初始化
        /// </summary>
        private IEnumerator DelayedSetup()
        {
            yield return null; // 等待一帧
            StartCoroutine(SetupPhaseControl());
        }

        /// <summary>
        /// 设置阶段控制器
        /// </summary>
        private IEnumerator SetupPhaseControl()
        {
            GetComponents();
            GetBigSilkBallManager();
            GetBossControlFSM();
            RouteDreamVictory();
            ModifyPhaseBehavior();
            AddBigSilkBallStates();
            AddClimbPhaseStates();
            AddPinArraySpecialStates();
            Log.Info("阶段控制器行为初始化完成");
            _phaseControl.Fsm.InitData();
            _phaseControl.FsmVariables.Init();
            yield return null;
        }

        /// <summary>
        /// 只改梦境这一个房间的 FSM。保留原版击破、镜头和第一段聚集，跳过图鉴、配送损失和剧情结局。
        /// </summary>
        private void RouteDreamVictory()
        {
            var hit = FindState(_phaseControl, "Death Hit");
            if (hit == null)
            {
                Log.Error("[Guard] 无法识别梦境胜利入口，结束本场");
                MemoryManager.Instance?.TriggerExitMemory();
                return;
            }
            var safe = hit.Actions.Where(a =>
                a is FaceObjectV2 or SetVelocity2d or Tk2dPlayAnimation or PlayAudioEvent or SetInvincible or Wait ||
                a is CreateObject fx && fx.gameObject?.Value != null && fx.gameObject.Value.name == "Boss Death FinalHit" ||
                a is SendEventToRegister clear && clear.eventName?.Value is "ATTACK CLEAR" or "SILK STAGGERED" ||
                a is SendEventByName send && (send.sendEvent.Value == "MOVE STOP" ||
                    send.sendEvent.Value == "ATTACK STOP" || send.sendEvent.Value == "BigShake" ||
                    send.sendEvent.Value == "DEATH PT1")).ToList();
            safe.Add(new CallMethod
            {
                behaviour = new FsmObject { Value = this },
                methodName = new FsmString { Value = nameof(BeginDreamVictory) },
                parameters = new FsmVar[0]
            });
            // 先断开原版 Death Type。即使 DLC 再改结构，也不能误进普通或诅咒结局。
            hit.Transitions = System.Array.Empty<FsmTransition>();
            hit.Actions = safe.ToArray();
            try
            {
                var root = _bossScene?.transform.Find("Death Sequence");
                var sequence = root == null ? null : FSMUtility.LocateMyFSM(root.gameObject, "Control");
                var start = FindState(_phaseControl, "Start Death Sequence");
                if (sequence == null || start == null || !PrepareFirstBind(sequence))
                {
                    Log.Warn("[Memory] 终局结构不完整，击破后仅等待聚集按键");
                    return;
                }
                _deathSequence = sequence;
                SetFinishedTransition(hit, start);
                Log.Info("[Memory] 已接入原版首次聚集演出");
            }
            catch (System.Exception ex) { Log.Warn($"[Memory] 终局适配失败，改为等待聚集按键: {ex.Message}"); }
        }

        private PlayMakerFSM? _deathSequence;

        private static bool PrepareFirstBind(PlayMakerFSM sequence)
        {
            var idle = FindState(sequence, "Idle");
            var slash = FindState(sequence, "Death Slashes Up");
            var pre = FindState(sequence, "Pre Bindable");
            var prompt = FindState(sequence, "Snare Prompt");
            var ready = FindState(sequence, "Ready 1");
            var bind = FindState(sequence, "Bind 1");
            var burst = FindState(sequence, "Bind Burst 1");
            if (idle == null || slash == null || pre == null || prompt == null ||
                ready == null || bind == null || burst == null) return false;

            var start = idle.Transitions.FirstOrDefault(t => t.EventName == "DEATH START");
            var reminder = prompt.Actions.OfType<ShowControlReminderSingleGroup>().FirstOrDefault();
            var cast = reminder?.Groups?.FirstOrDefault(g => g.Button?.Value is GlobalEnums.HeroActionButton.CAST);
            var listen = ready.Actions.OfType<ListenForCast>().FirstOrDefault(a => a.Enabled);
            if (start == null || reminder == null || !reminder.Enabled || cast == null ||
                listen?.wasPressed?.Name != "BIND" || listen.stateEntryOnly) return false;

            // 跳过 Path Check 对玩家无敌字段的写入，保护和锁控统一由 MemoryManager 配对释放。
            sequence.Fsm.GlobalTransitions = sequence.Fsm.GlobalTransitions.Where(t => t.EventName != "TEST NEXT SCENE").ToArray();
            idle.Transitions = new[] { CreateTransition(start.FsmEvent, slash) };
            slash.Actions = slash.Actions.Where(a => a is not HutongGames.PlayMaker.Actions.SetPlayerDataBool).ToArray();

            // 原版双提示还包含弹琴结局。只显示当前设备绑定的聚集键，按下沿由原版 ListenForCast 读取。
            pre.Actions = pre.Actions.Where(a => a is not SendEventToRegister).ToArray();
            SetFinishedTransition(pre, prompt);
            reminder.Groups = new[] { cast };
            reminder.FadeInDelay.Value = 0f;
            SetFinishedTransition(prompt, ready);
            ready.Actions = ready.Actions.Where(a => a is not SendEventToRegister).ToArray();
            ready.Transitions = new[] { CreateTransition(listen.wasPressed, bind) };

            // 第一次吸收动画完成后保留闪光和停顿，不加丝、不回血、不再循环，也不解锁后续结局。
            bind.Actions = bind.Actions.Where(a => a is not (IntAdd or IntCompare)).ToArray();
            SetFinishedTransition(bind, burst);
            burst.Actions = burst.Actions.Where(a => a is not (BoolTest or AddSilk or CallMethodProper or SetBoolValue)).ToArray();
            var done = CreateAndAddState(sequence, MemoryManager.VictoryComplete);
            done.Actions = System.Array.Empty<FsmStateAction>();
            SetFinishedTransition(burst, done);
            return true;
        }

        public void BeginDreamVictory()
        {
            if (DeathManager.Retrying || MemoryManager.Exiting || !MemoryManager.InArena)
            {
                // 同帧互杀时优先让已有的重试流程完成，不再播放隐藏本体的终局动作。
                var hit = FindState(_phaseControl, "Death Hit");
                if (hit != null) hit.Transitions = System.Array.Empty<FsmTransition>();
                return;
            }
            MemoryManager.Instance?.BeginVictory(_deathSequence);
        }

        /// <summary>
        /// 获取必要的组件
        /// </summary>
        private void GetComponents()
        {
            _phaseControl = FSMUtility.LocateMyFSM(gameObject, "Phase Control");

            if (_phaseControl == null)
            {
                Log.Error("未找到Phase Control FSM");
                return;
            }

            Log.Info("成功获取Phase Control FSM");

            // 获取或创建BossPhaseIndex变量
            _currentPhase = _phaseControl.FsmVariables.GetFsmInt("CurrentPhase");
            if (_currentPhase == null)
            {
                // 创建新的FsmInt变量
                _currentPhase = new FsmInt("CurrentPhase");
                _currentPhase.Value = 1;

                // 添加到FSM变量列表
                var intVars = _phaseControl.FsmVariables.IntVariables.ToList();
                intVars.Add(_currentPhase);
                _phaseControl.FsmVariables.IntVariables = intVars.ToArray();

                Log.Info("创建了新的FSM变量: CurrentPhase");
            }
            // 从Boss子物品中查找haze对象（不使用全局查找）
            var haze1Transform = gameObject.transform.Find("haze2 (7)");
            if (haze1Transform != null)
            {
                _bossHaze = haze1Transform.gameObject;
            }
            else
            {
                Log.Warn("未找到子物品 haze2 (7)");
            }

            var haze2Transform = gameObject.transform.Find("haze2 (8)");
            if (haze2Transform != null)
            {
                _bossHaze2 = haze2Transform.gameObject;
            }
            else
            {
                Log.Warn("未找到子物品 haze2 (8)");
            }
            _handLObj = GameObject.Find("Hand L");
            _handRObj = GameObject.Find("Hand R");
            if (_handLObj != null)
            {
                int idx = 0;
                foreach (string bladeName in new[] { "Finger Blade L", "Finger Blade M", "Finger Blade R" })
                {
                    var bladeTf = _handLObj.transform.Find(bladeName);
                    if (bladeTf != null && idx < 3) _allFingerBlades[idx++] = bladeTf.gameObject;
                }
            }
            if (_handRObj != null)
            {
                int idx = 3;
                foreach (string bladeName in new[] { "Finger Blade L", "Finger Blade M", "Finger Blade R" })
                {
                    var bladeTf = _handRObj.transform.Find(bladeName);
                    if (bladeTf != null && idx < 6) _allFingerBlades[idx++] = bladeTf.gameObject;
                }
            }
            Log.Info($"PhaseControlBehavior已收集FingerBlades: {_allFingerBlades.Count(o => o != null)}");

            // 获取 AttackControl FSM 引用（延迟获取 AttackControlBehavior，避免初始化顺序问题）
            _attackControl = FSMUtility.LocateMyFSM(gameObject, "Attack Control");
            if (_attackControl == null)
            {
                Log.Error("未找到 AttackControl FSM");
            }
            else
            {
                Log.Info("成功获取 AttackControl FSM");
            }

            // 获取 Boss Scene 引用
            _bossScene = GameObject.Find("Boss Scene");
            if (_bossScene == null)
            {
                Log.Error("未找到 Boss Scene");
            }
            else
            {
                Log.Info("成功获取 Boss Scene");
                var BossTitle = _bossScene.transform.Find("Boss Title");
                if (BossTitle != null)
                {
                    var TitleText = BossTitle.transform.Find("Title Text");
                    if (TitleText != null)
                    {
                        var Silk_Title_Image = TitleText.transform.Find("Silk_Title_Image");
                        var Silk_Title_Text = TitleText.transform.Find("Silk_Title_Text");
                        if (Silk_Title_Image != null && Silk_Title_Text != null)
                        {
                            Silk_Title_Image.gameObject.SetActive(false);
                            Silk_Title_Text.gameObject.SetActive(true);

                            // 设置标题颜色为星空蓝
                            var titleSmallSuper = Silk_Title_Text.Find("Title Small Super");
                            if (titleSmallSuper != null)
                            {
                                var tmp = titleSmallSuper.GetComponent<TextMeshPro>();
                                if (tmp != null)
                                {
                                    // 星河蓝：明亮的蓝色带点紫调
                                    tmp.color = new Color(0.45f, 0.45f, 1f, 1f);
                                }
                            }
                            var titleSmallMain = Silk_Title_Text.Find("Title Small Main");
                            if (titleSmallMain != null)
                            {
                                var tmp = titleSmallMain.GetComponent<TextMeshPro>();
                                if (tmp != null)
                                {
                                    // 淡金色
                                    tmp.color = new Color(1f, 0.94f, 0.7f, 1f);
                                }
                            }
                        }
                    }
                }
                else
                {
                    Log.Warn("未找到 Boss Title");
                }
                // 获取 Web Strand Catch Effect（替身）
                var catchEffectTf = _bossScene.transform.Find("Web Strand Catch Effect");
                if (catchEffectTf != null)
                {
                    _webStrandCatchEffect = catchEffectTf.gameObject;
                    Log.Info("成功获取 Web Strand Catch Effect");
                }
                else
                {
                    Log.Warn("未找到 Web Strand Catch Effect");
                }
            }

            // 初始化丝线缠绕克隆体
            InitializeSilkYankInGetComponents();
        }

        /// <summary>
        /// 在GetComponents中初始化丝线缠绕克隆体
        /// 路径: Boss Scene/Spike Floors/Spike Floor 1/Silk_yank
        /// </summary>
        private void InitializeSilkYankInGetComponents()
        {
            if (_bossScene == null)
            {
                Log.Error("Boss Scene未获取，无法初始化丝线缠绕");
                return;
            }

            try
            {
                // 查找路径: Boss Scene/Spike Floors/Spike Floor 1/Silk_yank
                var spikeFloors = _bossScene.transform.Find("Spike Floors");
                if (spikeFloors == null)
                {
                    Log.Error("未找到 Spike Floors");
                    return;
                }

                var spikeFloor1 = spikeFloors.Find("Spike Floor 1");
                if (spikeFloor1 == null)
                {
                    Log.Error("未找到 Spike Floor 1");
                    return;
                }

                var silkYankTransform = spikeFloor1.Find("Silk_yank");
                if (silkYankTransform == null)
                {
                    Log.Error("未找到 Silk_yank");
                    return;
                }

                _silkYankPrefab = silkYankTransform.gameObject;
                Log.Info($"成功找到 Silk_yank: {_silkYankPrefab.name}");

                // 创建5个克隆体
                for (int i = 0; i < 5; i++)
                {
                    var clone = GameObject.Instantiate(_silkYankPrefab);
                    clone.name = $"Silk_yank_Clone_{i}";
                    clone.transform.SetParent(null);  // 不设父物体

                    // 删除除了 thread 开头的子物品
                    var childrenToDestroy = new List<GameObject>();
                    for (int j = 0; j < clone.transform.childCount; j++)
                    {
                        var child = clone.transform.GetChild(j);

                        if (!child.name.Equals("thread"))
                        {
                            childrenToDestroy.Add(child.gameObject);
                        }
                        else
                        {
                            child.transform.localPosition = new Vector3(0, 0, child.transform.localPosition.z);
                        }
                    }
                    foreach (var child in childrenToDestroy)
                    {
                        GameObject.Destroy(child);
                    }

                    clone.SetActive(false);  // 初始禁用
                    _silkYankClones[i] = clone;
                    Log.Info($"创建丝线克隆体 {i}: {clone.name}");
                }

                _silkYankInitialized = true;
                Log.Info("丝线缠绕动画初始化完成（5个克隆体）");

                // 注册FSM变量
                RegisterSilkYankFsmVariables();
            }
            catch (System.Exception ex)
            {
                Log.Error($"初始化丝线缠绕失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 注册丝线缠绕相关的FSM变量
        /// </summary>
        private void RegisterSilkYankFsmVariables()
        {
            if (_phaseControl == null) return;

            var gameObjectVars = _phaseControl.FsmVariables.GameObjectVariables.ToList();
            var floatVars = _phaseControl.FsmVariables.FloatVariables.ToList();

            // 创建5个丝线克隆体的FSM变量
            string[] silkYankNames = { "SilkYank_Top", "SilkYank_TopLeft", "SilkYank_TopRight", "SilkYank_BottomLeft", "SilkYank_BottomRight" };
            for (int i = 0; i < 5; i++)
            {
                _fsmSilkYankClones[i] = new FsmGameObject(silkYankNames[i]);
                _fsmSilkYankClones[i].Value = _silkYankClones[i];
                gameObjectVars.Add(_fsmSilkYankClones[i]);
            }

            // 创建Hero引用变量
            _fsmHero = new FsmGameObject("SilkYank_Hero");
            _fsmHero.Value = HeroController.instance?.gameObject;
            gameObjectVars.Add(_fsmHero);

            // 创建Hero位置变量
            _fsmHeroX = new FsmFloat("SilkYank_HeroX");
            _fsmHeroY = new FsmFloat("SilkYank_HeroY");
            floatVars.Add(_fsmHeroX);
            floatVars.Add(_fsmHeroY);

            _phaseControl.FsmVariables.GameObjectVariables = gameObjectVars.ToArray();
            _phaseControl.FsmVariables.FloatVariables = floatVars.ToArray();

            Log.Info("丝线缠绕FSM变量注册完成");
        }

        /// <summary>
        /// 修改阶段行为
        /// </summary>
        private void ModifyPhaseBehavior()
        {
            if (_phaseControl == null) return;

            // 修改各阶段血量
            ModifyPhaseHP();

            // ⚠️ 修改Set P4状态，添加Special Attack设置
            ModifySetP4State();

            // ⚠️ 修改Set P6状态，添加P6 Web Attack触发标记
            ModifySetP6State();

            // ⚠️ 修改所有 Set P1-P6 状态，添加地刺触发逻辑,更改阶段变量的值
            ModifyAllSetPStatesForSpike();

            Log.Info("阶段行为修改完成");
        }

        /// <summary>
        /// 修改所有 Set P1-P6 状态，添加地刺触发逻辑并移除原版地刺控制
        /// 使用 FSM 变量传递模式：PhaseControl 设置 AttackControl 的变量
        /// </summary>
        private void ModifyAllSetPStatesForSpike()
        {
            if (_phaseControl == null) return;

            for (int phase = 1; phase <= 6; phase++)
            {
                string stateName = $"Set P{phase}";
                var setState = _phaseControl.FsmStates.FirstOrDefault(s => s.Name == stateName);

                if (setState == null)
                {
                    Log.Warn($"未找到 {stateName} 状态，跳过地刺触发设置");
                    continue;
                }

                // 1. 先移除原版地刺相关 Actions（如 Can Spike Pull 设置）
                var filteredActions = RemoveOriginalSpikeActions(setState.Actions.ToList());

                // 2. 设置 AttackControl FSM 的 CurrentPhase 变量
                filteredActions.Add(new SetFsmInt
                {
                    gameObject = new FsmOwnerDefault { OwnerOption = OwnerDefaultOption.UseOwner },
                    fsmName = new FsmString("Attack Control") { Value = "Attack Control" },
                    variableName = new FsmString("CurrentPhase") { Value = "CurrentPhase" },
                    setValue = new FsmInt(phase),
                    everyFrame = false
                });

                // 3. 设置 AttackControl FSM 的 SpikeAttackPending = true
                filteredActions.Add(new SetFsmBool
                {
                    gameObject = new FsmOwnerDefault { OwnerOption = OwnerDefaultOption.UseOwner },
                    fsmName = new FsmString("Attack Control") { Value = "Attack Control" },
                    variableName = new FsmString("SpikeAttackPending") { Value = "SpikeAttackPending" },
                    setValue = new FsmBool(true),
                    everyFrame = false
                });
                filteredActions.Add(new SetFsmInt
                {
                    gameObject = new FsmOwnerDefault { OwnerOption = OwnerDefaultOption.UseOwner },
                    fsmName = new FsmString("Phase Control") { Value = "Phase Control" },
                    variableName = new FsmString("CurrentPhase") { Value = "CurrentPhase" },
                    setValue = new FsmInt(phase),
                    everyFrame = false
                });
                if (phase == 4)
                    filteredActions.Add(new CallMethod
                    {
                        behaviour = new FsmObject { Value = this },
                        methodName = new FsmString { Value = nameof(ResumeAfterClimb) },
                        parameters = new FsmVar[0]
                    });
                setState.Actions = filteredActions.ToArray();
                Log.Info($"{stateName} 状态已添加地刺触发逻辑（SetFsmBool）");
            }
        }

        /// <summary>
        /// 移除原版地刺相关 Actions（如设置 Can Spike Pull 的 SetFsmBool）
        /// 同时移除原版落石攻击触发（Can Rubble Attack）
        /// </summary>
        private List<FsmStateAction> RemoveOriginalSpikeActions(List<FsmStateAction> actions)
        {
            var result = new List<FsmStateAction>();
            int removedCount = 0;

            foreach (var action in actions)
            {
                bool shouldRemove = false;

                // 移除设置 Can Spike Pull 的 SetFsmBool
                // 移除设置 Can Rubble Attack 的 SetFsmBool（原版落石攻击）
                if (action is SetFsmBool setFsmBool)
                {
                    if (setFsmBool.variableName?.Value == "Can Spike Pull")
                    {
                        shouldRemove = true;
                        Log.Debug($"[PhaseControl] 移除 SetFsmBool (Can Spike Pull)");
                    }
                    else if (setFsmBool.variableName?.Value == "Can Rubble Attack")
                    {
                        shouldRemove = true;
                        Log.Debug($"[PhaseControl] 移除 SetFsmBool (Can Rubble Attack)");
                    }
                }

                if (shouldRemove)
                {
                    removedCount++;
                }
                else
                {
                    result.Add(action);
                }
            }

            if (removedCount > 0)
            {
                Log.Info($"[PhaseControl] 移除了 {removedCount} 个原版 Actions");
            }

            return result;
        }


        /// <summary>
        /// 修改Set P4状态，在进入P4时启用Special Attack
        /// </summary>
        private void ModifySetP4State()
        {
            var setP4State = _phaseControl.FsmStates.FirstOrDefault(s => s.Name == "Set P4");
            if (setP4State == null)
            {
                Log.Warn("未找到Set P4状态，跳过Special Attack设置");
                return;
            }

            var actions = setP4State.Actions.ToList();

            // 在状态开头添加设置Special Attack = true的action
            actions.Insert(0, new SetFsmBool
            {
                gameObject = new FsmOwnerDefault { OwnerOption = OwnerDefaultOption.UseOwner },
                fsmName = new FsmString("Phase Control") { Value = "Phase Control" },
                variableName = new FsmString("Special Attack") { Value = "Special Attack" },
                setValue = new FsmBool(true),
                everyFrame = false
            });

            // 同时需要设置到Attack Control FSM和Control FSM
            actions.Insert(1, new SetFsmBool
            {
                gameObject = new FsmOwnerDefault { OwnerOption = OwnerDefaultOption.UseOwner },
                fsmName = new FsmString("Attack Control") { Value = "Attack Control" },
                variableName = new FsmString("Special Attack") { Value = "Special Attack" },
                setValue = new FsmBool(true),
                everyFrame = false
            });

            actions.Insert(2, new SetFsmBool
            {
                gameObject = new FsmOwnerDefault { OwnerOption = OwnerDefaultOption.UseOwner },
                fsmName = new FsmString("Control") { Value = "Control" },
                variableName = new FsmString("Special Attack") { Value = "Special Attack" },
                setValue = new FsmBool(true),
                everyFrame = false
            });

            setP4State.Actions = actions.ToArray();
            Log.Info("Set P4状态已修改：添加Special Attack设置（Phase Control、Attack Control、Control FSM）");
        }

        /// <summary>
        /// 修改Set P6状态，在进入P6时启用P6 Web Attack
        /// </summary>
        private void ModifySetP6State()
        {
            var setP6State = _phaseControl.FsmStates.FirstOrDefault(s => s.Name == "Set P6");
            if (setP6State == null)
            {
                Log.Warn("未找到Set P6状态，跳过P6 Web Attack设置");
                return;
            }

            var actions = setP6State.Actions.ToList();

            // 在状态末尾添加设置Do P6 Web Attack = true的action
            actions.Add(new SetFsmBool
            {
                gameObject = new FsmOwnerDefault { OwnerOption = OwnerDefaultOption.UseOwner },
                fsmName = new FsmString("Attack Control") { Value = "Attack Control" },
                variableName = new FsmString("Do P6 Web Attack") { Value = "Do P6 Web Attack" },
                setValue = new FsmBool(true),
                everyFrame = false
            });

            setP6State.Actions = actions.ToArray();
            Log.Info("Set P6状态已修改：添加P6 Web Attack触发标记（Attack Control FSM）");
        }

        /// <summary>
        /// 修改各阶段血量，全部翻2倍
        /// </summary>
        private void ModifyPhaseHP()
        {
            if (_phaseControl == null || _hpModified) return;

            Log.Info("开始修改各阶段血量...");
            AddBossHealth(180);
            for (int i = 1; i <= 6; i++)
            {
                string hpVarName = $"P{i} HP";
                var hpVar = _phaseControl.FsmVariables.GetFsmInt(hpVarName);

                switch (i)
                {
                    case 1:
                        hpVar.Value = 280;
                        break;
                    case 2:
                        hpVar.Value = 430;//380;
                        break;
                    case 3:
                        hpVar.Value = 500;//500;
                        break;
                    case 4:
                        hpVar.Value = 640;//640;
                        break;
                    case 5:
                        hpVar.Value = 520;
                        break;
                    case 6:
                        hpVar.Value = 630;
                        break;
                }
            }

            _hpModified = true;
            Log.Info("所有阶段血量修改完成！");
        }
        /// <summary>
        /// 给Boss增加血量（释放大招时回血）
        /// </summary>
        /// <param name="healAmount">回血量（默认200）</param>
        public void AddBossHealth(int healAmount = 200)
        {
            // 获取 HealthManager 组件
            var healthManager = gameObject.GetComponent<HealthManager>();
            if (healthManager == null)
            {
                Log.Error("未找到 HealthManager 组件，无法回血");
                return;
            }

            healthManager.AddHP(healAmount, 1000);

            Log.Info($"Boss回血：{healAmount}");
        }
        // Set P4 的两个 CurrentPhase 都写入之后，才补足本阶段地刺。
        public void ResumeAfterClimb()
        {
            if (!MemoryManager.InArena || MemoryManager.Exiting || DeathManager.Retrying ||
                !MemorySpikeFloorBehavior.IsSpikeSystemPaused) return;
            var floors = _bossScene?.transform.Find("Spike Floors")?.gameObject;
            MemorySpikeFloorBehavior.ResumeSpikeSystem(floors, 4);
            var pending = _attackControl?.FsmVariables.FindFsmBool("SpikeAttackPending");
            if (floors != null && pending != null) pending.Value = false;
        }

        /// <summary>
        /// 暂停地刺系统（供 FSM CallMethod 调用）
        /// </summary>
        public void PauseSpike()
        {
            int phase = _attackControl?.FsmVariables.FindFsmInt("CurrentPhase")?.Value ?? 0;
            MemorySpikeFloorBehavior.PauseSpikeSystem(phase > 0 ? phase : Mathf.Max(1, _currentPhase?.Value ?? 1));
        }
    }
}
