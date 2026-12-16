using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using AnySilkBoss.Source.Actions;
using AnySilkBoss.Source.Tools;
using AnySilkBoss.Source.Managers;
using static AnySilkBoss.Source.Tools.FsmStateBuilder;

namespace AnySilkBoss.Source.Behaviours.Memory
{
    internal partial class MemoryAttackControlBehavior
    {
        private GuardedSendEventByName CreateGuardedWebAttackAction(SendEventByName source, float delay)
        {
            return new GuardedSendEventByName
            {
                eventTarget = source.eventTarget,
                sendEvent = source.sendEvent,
                delay = new FsmFloat(delay),
                everyFrame = source.everyFrame,
                suppressDuringBigSilkBall = new FsmBool(true)
            };
        }

        private GuardedSendEventByName CreateGuardedWebAttackAction(GuardedSendEventByName source, float delay)
        {
            return new GuardedSendEventByName
            {
                eventTarget = source.eventTarget,
                sendEvent = source.sendEvent,
                delay = new FsmFloat(delay),
                everyFrame = source.everyFrame,
                suppressDuringBigSilkBall = source.suppressDuringBigSilkBall ?? new FsmBool(true)
            };
        }

        private GuardedSendEventByName? CloneWebAttackSendAction(string sourceStateName)
        {
            if (_attackControlFsm == null)
            {
                return null;
            }

            var sourceState = _attackControlFsm.FsmStates.FirstOrDefault(s => s.Name == sourceStateName);
            if (sourceState?.Actions == null)
            {
                Log.Warn($"未找到状态{sourceStateName}，无法克隆Web攻击发送动作");
                return null;
            }

            foreach (var action in sourceState.Actions)
            {
                if (action is SendEventByName sendAction && sendAction.sendEvent?.Value == "ATTACK")
                {
                    return CreateGuardedWebAttackAction(sendAction, ATTACK_SEND_DELAY);
                }

                if (action is GuardedSendEventByName guardedAction && guardedAction.sendEvent?.Value == "ATTACK")
                {
                    return CreateGuardedWebAttackAction(guardedAction, ATTACK_SEND_DELAY);
                }
            }

            Log.Warn($"在状态{sourceStateName}中未找到Web攻击发送动作");
            return null;
        }

        #region 原版AttackControl调整
        private void PatchOriginalAttackPatterns()
        {
            if (_strandPatterns == null)
            {
                Log.Warn("_strandPatterns为null，无法调整原版攻击Pattern！");
                return;
            }
            var pattern1 = _strandPatterns.transform.Find("Pattern 1");
            if (pattern1 == null)
            {
                Log.Warn("未找到 Pattern 1，原版攻击调整跳过");
                return;
            }
            if (_strandPatterns.transform.Find("Pattern 3") != null)
            {
                Log.Info("Pattern 3 已存在，无需再次复制");
                return;
            }
            // 复制 Pattern 1 为 Pattern 3 到 Pattern 10
            int copiedCount = 0;
            for (int i = 3; i <= 10; i++)
            {
                string patternName = $"Pattern {i}";
                if (_strandPatterns.transform.Find(patternName) != null)
                {
                    Log.Info($"{patternName} 已存在，跳过复制");
                    continue;
                }
                var patternObj = GameObject.Instantiate(pattern1.gameObject, _strandPatterns.transform);
                patternObj.name = patternName;
                copiedCount++;
            }

            Log.Info($"梦境版已自动复制Pattern 1为{copiedCount}份（Pattern 3 到 Pattern 10）");

            // 调用补丁方法
            PatchSinglePathRandomCombo();
            PatchSingleAndDoubleStatesLastActionsV2();
            PatchAllPatternsWebBurstStartDelay();
        }
        private void PatchSinglePathRandomCombo()
        {
            if (_attackControlFsm == null) return;

            var singleState = _singleState;
            var webRecoverState = _webRecoverState;
            if (singleState == null || webRecoverState == null)
            {
                Log.Warn("Single或Web Recover状态不存在，无法补丁梦境版Single连击");
                return;
            }

            // === 1. 修改Single状态，添加第2次攻击动作 ===
            var atkAction1 = CloneAction<GetRandomChild>("Double");
            var sendEventAction1 = CloneWebAttackSendAction("Double");
            if (atkAction1 != null && sendEventAction1 != null)
            {
                var actions = singleState.Actions.ToList();
                actions.Add(atkAction1);
                actions.Add(sendEventAction1);
                singleState.Actions = actions.ToArray();
                Log.Info("已为Single状态添加第2次攻击动作");
            }

            // === 2. 创建事件 ===
            var singleExtraEvent = GetOrCreateEvent(_attackControlFsm, "SINGLE EXTRA");

            // === 3. 创建 Single Extra Check 状态 (随机判断) ===
            var singleExtraCheckState = CreateState(_attackControlFsm.Fsm, "Single Extra Check", "梦境版Single第3次攻击随机判断");
            singleExtraCheckState.Actions = new FsmStateAction[]
            {
                new SendRandomEventV4
                {
                    events = new FsmEvent[] { FsmEvent.Finished, singleExtraEvent },
                    weights = new FsmFloat[] { new FsmFloat(0.6f), new FsmFloat(0.4f) },
                    eventMax = new FsmInt[] { new FsmInt(2), new FsmInt(2) },
                    missedMax = new FsmInt[] { new FsmInt(99), new FsmInt(99) },
                    activeBool = new FsmBool { UseVariable = true, Value = true }
                }
            };

            // === 4. 创建 Single Extra 状态 (第3次攻击) ===
            var atkAction2 = CloneAction<GetRandomChild>("Double");
            var sendEventAction2 = CloneWebAttackSendAction("Double");
            if (atkAction2 == null || sendEventAction2 == null)
            {
                Log.Warn("Single Extra: 克隆攻击动作失败");
                return;
            }

            var singleExtraState = CreateState(_attackControlFsm.Fsm, "Single Extra", "梦境版Single第3次攻击");
            singleExtraState.Actions = new FsmStateAction[]
            {
                atkAction2,
                sendEventAction2
            };

            // === 5. 将新状态添加到FSM ===
            AddStatesToFsm(_attackControlFsm, singleExtraCheckState, singleExtraState);

            // === 6. 修改Single的跳转：原来到Web Recover改为到Single Extra Check ===
            foreach (var trans in singleState.Transitions)
            {
                if (trans.toState == "Web Recover" || trans.toFsmState == webRecoverState)
                {
                    trans.toState = singleExtraCheckState.Name;
                    trans.toFsmState = singleExtraCheckState;
                }
            }

            // === 7. 设置跳转关系 ===
            singleExtraCheckState.Transitions = new FsmTransition[]
            {
                CreateTransition(singleExtraEvent, singleExtraState),
                CreateFinishedTransition(webRecoverState)
            };
            SetFinishedTransition(singleExtraState, webRecoverState);

            Log.Info("梦境版Single路径已补丁：随机2次(0.6)或3次(0.4)攻击");
        }

        /// <summary>
        /// 遍历所有Pattern，在其silk_boss_pattern_control的Web Burst Start状态开头插入Wait延迟
        /// </summary>
        private void PatchAllPatternsWebBurstStartDelay()
        {
            if (_strandPatterns == null)
            {
                Log.Warn("_strandPatterns为null，无法Patch Web Burst Start延迟");
                return;
            }

            int patchedCount = 0;
            foreach (Transform patternTransform in _strandPatterns.transform)
            {
                var patternControlFsm = FSMUtility.LocateMyFSM(patternTransform.gameObject, "silk_boss_pattern_control");
                if (patternControlFsm == null)
                {
                    Log.Warn($"Pattern {patternTransform.name} 未找到 silk_boss_pattern_control FSM");
                    continue;
                }

                var webBurstStartState = patternControlFsm.FsmStates.FirstOrDefault(s => s.Name == "Web Burst Start");
                if (webBurstStartState == null)
                {
                    Log.Warn($"Pattern {patternTransform.name} 未找到 Web Burst Start 状态");
                    continue;
                }

                var reparentEvent = FsmEvent.GetFsmEvent("REPARENT");
                var waitAction = new Wait
                {
                    time = new FsmFloat(3.3f),
                    finishEvent = reparentEvent
                };

                var actionsList = webBurstStartState.Actions.ToList();
                actionsList.Add(waitAction);
                webBurstStartState.Actions = actionsList.ToArray();

                foreach (var trans in webBurstStartState.Transitions)
                {
                    if (trans.ToState == "Reparent" && trans.FsmEvent.Name == "FINISHED")
                    {
                        trans.FsmEvent = reparentEvent;
                    }
                }

                patternControlFsm.Fsm.InitData();
                patchedCount++;
            }

            Log.Info($"梦境版共为 {patchedCount} 个Pattern的Web Burst Start状态添加了延迟");
        }

        /// <summary>
        /// 梦境版Double路径随机连击：3次(0.5权重)或4次(0.5权重)
        /// 
        /// 状态流程：
        /// Double (第1+2次攻击) -> Triple (第3次攻击) -> Triple Extra Check (随机判断)
        ///   -> QUADRUPLE (0.5) -> Quadruple (第4次攻击) -> Web Recover
        ///   -> FINISHED (0.5) -> Web Recover
        /// </summary>
        private void PatchSingleAndDoubleStatesLastActionsV2()
        {
            if (_attackControlFsm == null) return;

            var doubleState = _doubleState;
            var webRecoverState = _webRecoverState;
            if (doubleState == null || webRecoverState == null)
            {
                Log.Warn("Double或Web Recover状态不存在，无法补丁梦境版Double连击链");
                return;
            }

            // === 0. 修改Double状态中SendEventByName的delay ===
            if (doubleState.Actions != null)
            {
                int patchedCount = 0;
                var actions = doubleState.Actions.ToArray();
                for (int i = 0; i < actions.Length; i++)
                {
                    if (actions[i] is SendEventByName sendAction && sendAction.sendEvent?.Value == "ATTACK")
                    {
                        actions[i] = CreateGuardedWebAttackAction(sendAction, ATTACK_SEND_DELAY);
                        patchedCount++;
                    }
                }
                doubleState.Actions = actions;

                if (patchedCount > 0)
                {
                    Log.Info($"已将Double状态中{patchedCount}个SendEventByName替换为大丝球Guard延迟发送");
                }
            }

            // === 1. 创建事件 ===
            var quadrupleEvent = GetOrCreateEvent(_attackControlFsm, "QUADRUPLE");

            // === 2. 创建 Triple 状态 (第3次攻击) ===
            var tripleAtkAction = CloneAction<GetRandomChild>("Double");
            var tripleSendEventAction = CloneWebAttackSendAction("Double");
            if (tripleAtkAction == null || tripleSendEventAction == null)
            {
                Log.Warn("Triple: 克隆攻击动作失败");
                return;
            }

            var tripleState = CreateState(_attackControlFsm.Fsm, "Triple", "梦境版第3次攻击");
            tripleState.Actions = new FsmStateAction[]
            {
                tripleAtkAction,
                tripleSendEventAction
            };

            // === 3. 创建 Triple Extra Check 状态 (随机判断) ===
            var tripleExtraCheckState = CreateState(_attackControlFsm.Fsm, "Triple Extra Check", "梦境版第4次攻击随机判断");
            tripleExtraCheckState.Actions = new FsmStateAction[]
            {
                new SendRandomEventV4
                {
                    events = new FsmEvent[] { FsmEvent.Finished, quadrupleEvent },
                    weights = new FsmFloat[] { new FsmFloat(0.5f), new FsmFloat(0.5f) },
                    eventMax = new FsmInt[] { new FsmInt(2), new FsmInt(2) },
                    missedMax = new FsmInt[] { new FsmInt(99), new FsmInt(99) },
                    activeBool = new FsmBool { UseVariable = true, Value = true }
                }
            };

            // === 4. 创建 Quadruple 状态 (第4次攻击) ===
            var quadrupleAtkAction = CloneAction<GetRandomChild>("Double");
            var quadrupleSendEventAction = CloneWebAttackSendAction("Double");
            if (quadrupleAtkAction == null || quadrupleSendEventAction == null)
            {
                Log.Warn("Quadruple: 克隆攻击动作失败");
                return;
            }

            var quadrupleState = CreateState(_attackControlFsm.Fsm, "Quadruple", "梦境版第4次攻击");
            quadrupleState.Actions = new FsmStateAction[]
            {
                quadrupleAtkAction,
                quadrupleSendEventAction,
                new Wait { time = new FsmFloat(1.0f), finishEvent = FsmEvent.Finished }
            };

            // === 5. 将所有新状态添加到FSM ===
            AddStatesToFsm(_attackControlFsm, tripleState, tripleExtraCheckState, quadrupleState);

            // === 6. 设置跳转关系 ===
            // Double -> Triple (把原来到 Web Recover 的跳转改成 Triple)
            foreach (var trans in doubleState.Transitions)
            {
                if (trans.toState == "Web Recover" || trans.toFsmState == webRecoverState)
                {
                    trans.toState = tripleState.Name;
                    trans.toFsmState = tripleState;
                }
            }

            // Triple -> Triple Extra Check
            SetFinishedTransition(tripleState, tripleExtraCheckState);

            // Triple Extra Check: QUADRUPLE -> Quadruple, FINISHED -> Web Recover
            tripleExtraCheckState.Transitions = new FsmTransition[]
            {
                CreateTransition(quadrupleEvent, quadrupleState),
                CreateFinishedTransition(webRecoverState)
            };

            // Quadruple -> Web Recover
            SetFinishedTransition(quadrupleState, webRecoverState);

            // === 7. 调整 Web Recover 和 Move Restart 的等待时间 ===
            PatchRecoverWaitTimes();

            Log.Info("梦境版Double路径已补丁：随机3次(0.5)或4次(0.5)攻击");
        }

        /// <summary>
        /// 调整 Web Recover 和 Move Restart 的等待时间
        /// </summary>
        private void PatchRecoverWaitTimes()
        {
            if (_attackControlFsm == null) return;

            var webRecoverState = _webRecoverState;
            if (webRecoverState?.Actions != null)
            {
                foreach (var action in webRecoverState.Actions)
                {
                    if (action is Wait waitAction)
                    {
                        var oldTime = waitAction.time.Value;
                        waitAction.time = new FsmFloat(0.5f);
                        Log.Info($"梦境版已将 Web Recover 的 Wait 时间从 {oldTime}s 调整为 0.5s");
                        break;
                    }
                }
            }

            var moveRestartState = _moveRestartState;
            if (moveRestartState?.Actions != null)
            {
                foreach (var action in moveRestartState.Actions)
                {
                    if (action is Wait waitAction)
                    {
                        waitAction.time = new FsmFloat(0.6f);
                        break;
                    }
                }
            }
            var moveRestart3State = _moveRestart3State;
            if (moveRestart3State?.Actions != null)
            {
                foreach (var action in moveRestart3State.Actions)
                {
                    if (action is Wait waitAction)
                    {
                        waitAction.time = new FsmFloat(0.6f);
                        break;
                    }
                }
            }
        }
        private void AddAttactStopAction()
        {
            var attackStopState = _attackStopState;
            if (attackStopState == null) { return; }
            var actions = attackStopState.Actions.ToList();
            actions.Insert(0, new CallMethod
            {
                behaviour = new FsmObject { Value = this },
                methodName = new FsmString("ClearSilkBallMethod") { Value = "ClearSilkBallMethod" },
                parameters = new FsmVar[0],
                everyFrame = false
            });
            actions.Insert(0, new KillDelayedEvents());
            attackStopState.Actions = actions.ToArray();
        }

        public void SuppressWebStrandAttacksForBigSilkBall()
        {
            Log.Info("[MemoryAttackControl] 大丝球阶段开始，抑制并清理 Web Strand 攻击");

            _attackControlFsm?.Fsm?.KillDelayedEvents();
            _attackControlFsm?.SendEvent("ATTACK STOP");
            EventRegister.SendEvent("ATTACK CLEAR");

            var doP6WebAttack = _attackControlFsm?.FsmVariables.FindFsmBool("Do P6 Web Attack");
            if (doP6WebAttack != null)
            {
                doP6WebAttack.Value = false;
            }

            var didWebStrandAttack = _attackControlFsm?.FsmVariables.FindFsmBool("Did Web Strand Attack");
            if (didWebStrandAttack != null)
            {
                didWebStrandAttack.Value = false;
            }

            KillStrandPatternDelayedEvents();

            var managerObj = GameObject.Find("AnySilkBossManager");
            var singleWebManager = managerObj != null ? managerObj.GetComponent<SingleWebManager>() : null;
            singleWebManager?.ClearPool();
        }

        private void KillStrandPatternDelayedEvents()
        {
            if (_strandPatterns == null)
            {
                return;
            }

            foreach (Transform pattern in _strandPatterns.transform)
            {
                foreach (var fsm in pattern.GetComponentsInChildren<PlayMakerFSM>(true))
                {
                    fsm.Fsm?.KillDelayedEvents();
                    fsm.SendEvent("ATTACK CLEAR");
                }
            }
        }

        /// <summary>
        /// 修改 Shift Hero 状态中 SetMeshRenderer 的 active 属性为 true
        /// </summary>
        private void PatchShiftHeroStateSetMeshRenderer()
        {
            if (_attackControlFsm == null) return;

            var shiftHeroState = _attackControlFsm.FsmStates.FirstOrDefault(s => s.Name == "Shift Hero");
            if (shiftHeroState == null)
            {
                Log.Warn("未找到 Shift Hero 状态，无法修改 SetMeshRenderer");
                return;
            }

            if (shiftHeroState.Actions == null)
            {
                Log.Warn("Shift Hero 状态没有 Actions");
                return;
            }

            int patchedCount = 0;
            foreach (var action in shiftHeroState.Actions)
            {
                if (action is SetMeshRenderer setMeshRenderer)
                {
                    setMeshRenderer.active = new FsmBool(true);
                    patchedCount++;
                }
            }

            if (patchedCount > 0)
            {
                Log.Info($"已将 Shift Hero 状态中 {patchedCount} 个 SetMeshRenderer 的 active 属性改为 true");
            }
            else
            {
                Log.Warn("Shift Hero 状态中未找到 SetMeshRenderer 动作");
            }
        }
        private void PatchDashOrbitForDashAttack()
        {
            if (_attackControlFsm == null) return;
            if (_dashAttackAnticState == null) return;
            if (_dashAttackState == null) return;
            if (_moveRestart3State == null) return;
            if (_waitForHandsReadyState == null) return;

            // === 1. 创建 Dash Orbit Wait Hands Dash Ready 状态 ===
            var dashOrbitWaitHandsReadyState = _attackControlFsm.FsmStates.FirstOrDefault(s => s.Name == "Dash Orbit Wait Hands Dash Ready");
            if (dashOrbitWaitHandsReadyState == null)
            {
                dashOrbitWaitHandsReadyState = CreateState(_attackControlFsm.Fsm, "Dash Orbit Wait Hands Dash Ready");
                AddStateToFsm(_attackControlFsm, dashOrbitWaitHandsReadyState);
            }

            // === 2. 创建 Dash Orbit Pre-Spin Wait 状态（等待 Finger 转起来） ===
            var dashOrbitPreSpinWaitState = _attackControlFsm.FsmStates.FirstOrDefault(s => s.Name == "Dash Orbit Pre-Spin Wait");
            if (dashOrbitPreSpinWaitState == null)
            {
                dashOrbitPreSpinWaitState = CreateState(_attackControlFsm.Fsm, "Dash Orbit Pre-Spin Wait", "等待 Finger 环绕 0.5s 后再冲刺");
                AddStateToFsm(_attackControlFsm, dashOrbitPreSpinWaitState);
            }

            var boolVars = _attackControlFsm.FsmVariables.BoolVariables.ToList();
            var dashReadyHandL = boolVars.FirstOrDefault(v => v.Name == "Dash Ready Hand L");
            if (dashReadyHandL == null)
            {
                dashReadyHandL = new FsmBool("Dash Ready Hand L") { Value = false };
                boolVars.Add(dashReadyHandL);
            }
            var dashReadyHandR = boolVars.FirstOrDefault(v => v.Name == "Dash Ready Hand R");
            if (dashReadyHandR == null)
            {
                dashReadyHandR = new FsmBool("Dash Ready Hand R") { Value = false };
                boolVars.Add(dashReadyHandR);
            }
            _attackControlFsm.FsmVariables.BoolVariables = boolVars.ToArray();

            var getHandLDashReady = new GetFsmBool
            {
                gameObject = new FsmOwnerDefault
                {
                    OwnerOption = OwnerDefaultOption.SpecifyGameObject,
                    gameObject = new FsmGameObject { Value = handL }
                },
                fsmName = new FsmString("Hand Control") { Value = "Hand Control" },
                variableName = new FsmString("Dash Ready") { Value = "Dash Ready" },
                storeValue = dashReadyHandL,
                everyFrame = true
            };

            var getHandRDashReady = new GetFsmBool
            {
                gameObject = new FsmOwnerDefault
                {
                    OwnerOption = OwnerDefaultOption.SpecifyGameObject,
                    gameObject = new FsmGameObject { Value = handR }
                },
                fsmName = new FsmString("Hand Control") { Value = "Hand Control" },
                variableName = new FsmString("Dash Ready") { Value = "Dash Ready" },
                storeValue = dashReadyHandR,
                everyFrame = true
            };

            // 使用自定义事件 DASH HANDS READY 而不是 FINISHED
            var dashHandsReadyEvent = FsmEvent.GetFsmEvent("DASH HANDS READY");
            var allHandsReady = new BoolAllTrue
            {
                boolVariables = new FsmBool[]
                {
                    dashReadyHandL,
                    dashReadyHandR
                },
                sendEvent = dashHandsReadyEvent,
                storeResult = new FsmBool { UseVariable = true },
                everyFrame = true
            };

            dashOrbitWaitHandsReadyState.Actions = new FsmStateAction[]
            {
                getHandLDashReady,
                getHandRDashReady,
                allHandsReady,
                // 手部被击晕或被其它模组禁用时，避免 Attack Control 永久等待。
                new Wait { time = new FsmFloat(4f), finishEvent = dashHandsReadyEvent }
            };

            // === 3. 设置 Dash Orbit Pre-Spin Wait 状态的动作（等待 0.3s） ===
            dashOrbitPreSpinWaitState.Actions = new FsmStateAction[]
            {
                new Wait
                {
                    time = new FsmFloat(0.3f),
                    finishEvent = FsmEvent.Finished
                }
            };

            // === 4. 设置状态跳转 ===
            // Dash Orbit Wait Hands Dash Ready -> Dash Orbit Pre-Spin Wait (通过 DASH HANDS READY 事件)
            AddTransition(dashOrbitWaitHandsReadyState, CreateTransition(dashHandsReadyEvent, dashOrbitPreSpinWaitState));
            // Dash Orbit Pre-Spin Wait -> Dash Attack (通过 FINISHED 事件)
            SetFinishedTransition(dashOrbitPreSpinWaitState, _dashAttackState);

            Log.Info("已添加 Dash Orbit Pre-Spin Wait 状态，Finger 将先环绕 0.5s 再冲刺");

            // 移除 Dash Attack Antic 中发送 STOMP DASH L/R 的 SendEventByName 动作
            var dashAttackAnticActions = _dashAttackAnticState.Actions?.ToList() ?? new List<FsmStateAction>();
            if (_dashAttackAnticState.Actions != null)
            {
                var cleanedActions = _dashAttackAnticState.Actions
                    .Where(a => !(a is SendEventByName send &&
                        (send.sendEvent.Value == "STOMP DASH L" ||
                         send.sendEvent.Value == "STOMP DASH R")))
                    .ToList();
                dashAttackAnticActions = cleanedActions;
                Log.Info($"已移除 Dash Attack Antic 中的 STOMP DASH L/R 事件发送，剩余 {cleanedActions.Count} 个动作");
            }
            // 将 StartDashOrbitHands CallMethod 添加到 Dash Attack Antic 状态
            var startDashOrbitHandsAction = new CallMethod
            {
                behaviour = new FsmObject { Value = this },
                methodName = new FsmString("StartDashOrbitHands") { Value = "StartDashOrbitHands" },
                parameters = new FsmVar[0],
                everyFrame = false
            };
            // 检查是否已存在该 CallMethod，避免重复添加
            bool hasStartDashOrbitHands = dashAttackAnticActions.OfType<CallMethod>()
                .Any(a => a.methodName != null && a.methodName.Value == "StartDashOrbitHands");
            if (!hasStartDashOrbitHands)
            {
                dashAttackAnticActions.Insert(0, startDashOrbitHandsAction);
            }
            _dashAttackAnticState.Actions = dashAttackAnticActions.ToArray();

            // 修改 Dash Attack Antic 的跳转：从 Dash Attack 改为直接跳转到 Dash Orbit Wait Hands Dash Ready
            foreach (var t in _dashAttackAnticState.Transitions)
            {
                if (t.FsmEvent == FsmEvent.Finished && (t.toState == _dashAttackState.Name || t.toFsmState == _dashAttackState))
                {
                    t.toState = dashOrbitWaitHandsReadyState.Name;
                    t.toFsmState = dashOrbitWaitHandsReadyState;
                }
            }
            var moveRestart3Actions = _moveRestart3State.Actions?.ToList() ?? new List<FsmStateAction>();
            bool hasShootCall = moveRestart3Actions.OfType<CallMethod>().Any(a => a.methodName != null && a.methodName.Value == "DashOrbitShootHands");
            if (!hasShootCall)
            {
                moveRestart3Actions.Insert(0, new CallMethod
                {
                    behaviour = new FsmObject { Value = this },
                    methodName = new FsmString("DashOrbitShootHands") { Value = "DashOrbitShootHands" },
                    parameters = new FsmVar[0],
                    everyFrame = false
                });
                _moveRestart3State.Actions = moveRestart3Actions.ToArray();
            }

            foreach (var t in _moveRestart3State.Transitions)
            {
                if (t.FsmEvent == FsmEvent.Finished && (t.toState == "Idle" || (_idleState != null && t.toFsmState == _idleState)))
                {
                    t.toState = _waitForHandsReadyState.Name;
                    t.toFsmState = _waitForHandsReadyState;
                }
            }

            _attackControlFsm.Fsm.InitData();
        }

        public void StartDashOrbitHands()
        {
            if (_handLControlFsm != null)
            {
                _handLControlFsm.SendEvent("DASH ORBIT START Hand L");
            }
            else
            {
                Log.Warn("DashOrbit: Hand L Control FSM 未缓存");
            }

            if (_handRControlFsm != null)
            {
                _handRControlFsm.SendEvent("DASH ORBIT START Hand R");
            }
            else
            {
                Log.Warn("DashOrbit: Hand R Control FSM 未缓存");
            }
        }

        public void DashOrbitShootHands()
        {
            if (_handLControlFsm != null)
            {
                _handLControlFsm.SendEvent("DASH ORBIT SHOOT Hand L");
            }
            else
            {
                Log.Warn("DashOrbitShoot: Hand L Control FSM 未缓存");
            }

            if (_handRControlFsm != null)
            {
                _handRControlFsm.SendEvent("DASH ORBIT SHOOT Hand R");
            }
            else
            {
                Log.Warn("DashOrbitShoot: Hand R Control FSM 未缓存");
            }
        }

        private void ModifySpikeLiftAimState()
        {
            var spikeLiftAimState = _spikeLiftAimState;
            var spikeLiftAimState2 = _spikeLiftAim2State;
            if (spikeLiftAimState == null || spikeLiftAimState2 == null || _bossScene == null) { return; }
            var spikeFloors = _bossScene.transform.Find("Spike Floors").gameObject;
            var spikeLiftAimactions = spikeLiftAimState.Actions.ToList();
            var spikeLiftAimactions2 = spikeLiftAimState2.Actions.ToList();
            spikeLiftAimactions.Add(new GetRandomChild
            {
                gameObject = new FsmOwnerDefault { OwnerOption = OwnerDefaultOption.SpecifyGameObject, gameObject = new FsmGameObject { Value = spikeFloors } },
                storeResult = _spikeFloorsX
            });
            spikeLiftAimactions.Add(new SendEventByName
            {
                eventTarget = new FsmEventTarget
                {
                    target = FsmEventTarget.EventTarget.GameObject,
                    gameObject = new FsmOwnerDefault
                    {
                        OwnerOption = OwnerDefaultOption.SpecifyGameObject,
                        gameObject = _spikeFloorsX
                    }
                },
                sendEvent = new FsmString { Value = "ATTACK" },
                delay = new FsmFloat { Value = 0.2f }
            });
            foreach (var action in spikeLiftAimactions)
            {
                if (action is Wait wait &&
                    wait.time?.Value != null)
                {
                    wait.time = new FsmFloat(0.3f);
                }
            }

            spikeLiftAimactions2.Add(new GetRandomChild
            {
                gameObject = new FsmOwnerDefault { OwnerOption = OwnerDefaultOption.SpecifyGameObject, gameObject = new FsmGameObject { Value = spikeFloors } },
                storeResult = _spikeFloorsX
            });
            spikeLiftAimactions2.Add(new SendEventByName
            {
                eventTarget = new FsmEventTarget
                {
                    target = FsmEventTarget.EventTarget.GameObject,
                    gameObject = new FsmOwnerDefault
                    {
                        OwnerOption = OwnerDefaultOption.SpecifyGameObject,
                        gameObject = _spikeFloorsX
                    }
                },
                sendEvent = new FsmString { Value = "ATTACK" },
                delay = new FsmFloat { Value = 0.2f }
            });
            spikeLiftAimState.Actions = spikeLiftAimactions.ToArray();
            spikeLiftAimState2.Actions = spikeLiftAimactions2.ToArray();
        }

        public void ClearSilkBallMethod()
        {
            Log.Info("Boss眩晕，开始清理丝球");
            StopGeneratingSilkBall();
            StopAllSilkBallCoroutines();
            var managerObj = GameObject.Find("AnySilkBossManager");
            if (managerObj != null)
            {
                var silkBallManager = managerObj.GetComponent<SilkBallManager>();
                if (silkBallManager != null)
                {
                    silkBallManager.RecycleAllActiveSilkBalls();
                    Log.Info("已通过SilkBallManager清理所有丝球");
                }
                else
                {
                    Log.Warn("未找到SilkBallManager组件");
                }

                var singleWebManager = managerObj.GetComponent<SingleWebManager>();
                if (singleWebManager != null)
                {
                    singleWebManager.ClearPool();
                    Log.Info("已通过SingleWebManager清理所有丝线");
                }
                else
                {
                    Log.Warn("未找到SingleWebManager组件");
                }
            }
            else
            {
                Log.Warn("未找到AnySilkBossManager GameObject");
            }
            ClearActiveSilkBalls();
        }
        #endregion
    }
}

