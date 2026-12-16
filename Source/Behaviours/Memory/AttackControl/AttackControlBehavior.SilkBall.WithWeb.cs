using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using AnySilkBoss.Source.Managers;
using AnySilkBoss.Source.Behaviours.Common;
using static AnySilkBoss.Source.Tools.FsmStateBuilder;

namespace AnySilkBoss.Source.Behaviours.Memory
{
    internal partial class MemoryAttackControlBehavior
    {
        private void CreateSilkBallWithWebAttackStates()
        {
            if (_attackControlFsm == null) return;

            _silkBallWebPrepareState = CreateAndAddState(_attackControlFsm, "Silk Ball Web Prepare", "");
            _silkBallWebAttackState = CreateAndAddState(_attackControlFsm, "Silk Ball Web Attack", "");
            _silkBallWebRecoverState = CreateAndAddState(_attackControlFsm, "Silk Ball Web Recover", "");

            {
                var actions = new List<FsmStateAction>();
                actions.AddRange(CloneStateActions("Silk Ball Ring Prepare"));

                if (_silkHair != null)
                {
                    actions.Add(new SendEventByName
                    {
                        eventTarget = new FsmEventTarget
                        {
                            target = FsmEventTarget.EventTarget.GameObject,
                            gameObject = new FsmOwnerDefault
                            {
                                OwnerOption = OwnerDefaultOption.SpecifyGameObject,
                                gameObject = new FsmGameObject { Value = _silkHair }
                            }
                        },
                        sendEvent = "ROAR",
                        delay = new FsmFloat(0f),
                        everyFrame = false
                    });
                }

                if (_naChargeEffect != null)
                {
                    actions.Add(new ActivateGameObject
                    {
                        gameObject = new FsmOwnerDefault
                        {
                            OwnerOption = OwnerDefaultOption.SpecifyGameObject,
                            gameObject = new FsmGameObject { Value = _naChargeEffect }
                        },
                        activate = new FsmBool(true),
                        recursive = new FsmBool(false),
                        resetOnExit = false,
                        everyFrame = false
                    });
                }

                _silkBallWebPrepareState.Actions = actions.ToArray();
            }

            _silkBallWebAttackState.Actions = new FsmStateAction[]
            {
                new CrossWebAction()
            };

            {
                var actions = new List<FsmStateAction>();
                if (_silkHair != null)
                {
                    actions.Add(new SendEventByName
                    {
                        eventTarget = new FsmEventTarget
                        {
                            target = FsmEventTarget.EventTarget.GameObject,
                            gameObject = new FsmOwnerDefault
                            {
                                OwnerOption = OwnerDefaultOption.SpecifyGameObject,
                                gameObject = new FsmGameObject { Value = _silkHair }
                            }
                        },
                        sendEvent = "IDLE",
                        delay = new FsmFloat(0f),
                        everyFrame = false
                    });
                }
                _silkBallWebRecoverState.Actions = actions.ToArray();
            }

            SetFinishedTransition(_silkBallWebPrepareState, _silkBallWebAttackState);

            if (_silkBallWithWebAttackDoneEvent != null)
            {
                AddTransition(_silkBallWebAttackState, CreateTransition(_silkBallWithWebAttackDoneEvent, _silkBallWebRecoverState));
            }

            var moveRestartState = _moveRestartState;
            if (moveRestartState != null)
            {
                SetFinishedTransition(_silkBallWebRecoverState, moveRestartState);
            }

            var silkBallPrepareState = _silkBallPrepareState;
            if (silkBallPrepareState != null && _silkBallWithWebAttackEvent != null)
            {
                AddTransition(silkBallPrepareState, CreateTransition(_silkBallWithWebAttackEvent, _silkBallWebPrepareState));
            }
        }

        private sealed class CrossWebAction : FsmStateAction
        {
            private MemoryAttackControlBehavior? _owner;

            public override void OnEnter()
            {
                _owner = Owner.GetComponent<MemoryAttackControlBehavior>();
                _owner.ExecuteSilkBallWithWebAttack();
            }

            public override void OnExit()
            {
                // 在后继招式接管头发和蓄力光效前清理，不能到下一帧才去关闭新招式的演出。
                if (_owner != null) _owner.CancelCrossWeb();
                _owner = null;
            }
        }

        private readonly List<(SilkBallBehavior Ball, int Generation)> _crossBalls = new(2);
        private readonly List<(SingleWebBehavior Web, int Generation)> _crossWebs = new(24);
        private int _crossId;

        private void ReleaseCrossWeb(bool interrupted)
        {
            if (interrupted)
            {
                foreach (var (web, generation) in _crossWebs)
                {
                    if (web == null || web.Generation != generation || !web.IsAttacking) continue;
                    web.StopAttack();
                    web.ResetCooldown();
                }
            }
            foreach (var (ball, generation) in _crossBalls)
                if (ball != null && ball.IsCurrent(generation) && (interrupted || ball.isPrepared))
                    ball.RecycleToPool();
            _crossWebs.Clear();
            _crossBalls.Clear();
        }

        private void CancelCrossWeb()
        {
            // StopCoroutine 不保证运行 finally，先废弃旧序号，避免把完成事件发给下一轮。
            ++_crossId;
            if (_silkBallWithWebAttackCoroutine != null)
            {
                StopCoroutine(_silkBallWithWebAttackCoroutine);
                if (_naChargeEffect != null) _naChargeEffect.SetActive(false);
                if (_silkHair != null)
                    foreach (var hair in _silkHair.GetComponents<PlayMakerFSM>()) hair.SendEvent("IDLE");
            }
            _silkBallWithWebAttackCoroutine = null;
            ReleaseCrossWeb(true);
        }

        private void ExecuteSilkBallWithWebAttack()
        {
            CancelCrossWeb();
            int id = _crossId;
            var running = StartCoroutine(SilkBallWithWebAttackCoroutine(id));
            if (_crossId == id) _silkBallWithWebAttackCoroutine = running;
        }

        private IEnumerator SilkBallWithWebAttackCoroutine(int id)
        {
            float attackDuration = 6f;
            float protectionDuration = 8f;
            // 旧版两次等待就绪各耗时约 0.5 秒。显式保留原有 1.5 秒预警，避免由池状态决定难度。
            const float startDelay = 1.5f;

            try
            {
                if (_attackControlFsm == null)
                {
                    yield break;
                }

                if (_silkBallManager == null || _singleWebManager == null)
                {
                    yield break;
                }

                var hero = HeroController.instance;
                if (hero == null)
                {
                    yield break;
                }

                var heroTransform = hero.transform;
                Vector3 heroPos = heroTransform.position;

                Vector3 leftSpawn = heroPos + new Vector3(-8f, 6f, 0f);
                Vector3 rightSpawn = heroPos + new Vector3(8f, 6f, 0f);

                var silkBalls = _crossBalls;
                var webAngleOffsets = new Dictionary<SilkBallBehavior, float>();
                float? firstOffset = null;

                var leftBall = _silkBallManager.SpawnSilkBall(
                    leftSpawn,
                    acceleration: 12f,
                    maxSpeed: 8f,
                    chaseTime: attackDuration,
                    scale: 1.33f,
                    enableRotation: true,
                    customTarget: null,
                    ignoreWall: true,
                    canBeClearedByAttack:false
                );
                if (leftBall != null)
                {
                    leftBall.StartProtectionTime(protectionDuration);
                    silkBalls.Add((leftBall, leftBall.Generation));

                    float offset = Random.Range(0f, 90f);
                    webAngleOffsets[leftBall] = offset;
                    firstOffset = offset;
                }

                var rightBall = _silkBallManager.SpawnSilkBall(
                    rightSpawn,
                    acceleration: 12f,
                    maxSpeed: 8f,
                    chaseTime: attackDuration,
                    scale: 1.33f,
                    enableRotation: true,
                    customTarget: null,
                    ignoreWall: true,
                    canBeClearedByAttack:false
                );
                if (rightBall != null)
                {
                    rightBall.StartProtectionTime(protectionDuration);
                    silkBalls.Add((rightBall, rightBall.Generation));

                    float offset = Random.Range(0f, 90f);
                    if (firstOffset.HasValue)
                    {
                        offset = (firstOffset.Value + Random.Range(15f, 75f)) % 90f;
                    }
                    webAngleOffsets[rightBall] = offset;
                }

                yield return new WaitForSeconds(startDelay);
                if (_attackControlFsm == null || _attackControlFsm.ActiveStateName != "Silk Ball Web Attack")
                    yield break;
                _bossControlFsm!.Fsm.Event("MOVE START");
                foreach (var (ball, generation) in silkBalls)
                {
                    if (ball != null && ball.IsCurrent(generation) && !ball.Release(generation))
                        ball.RecycleToPool();
                }

                float elapsed = 0f;
                float waveInterval = 1.0f;
                float rotationSpeed = 45f;
                int wave = 0;

                // 持续刷波次，确保覆盖整个 attackDuration
                while (elapsed < attackDuration)
                {
                    bool isFirstBall = true;
                    foreach (var (ball, generation) in silkBalls)
                    {
                        if (ball == null || !ball.IsCurrent(generation)) continue;

                        float offset = 0f;
                        webAngleOffsets.TryGetValue(ball, out offset);
                        float baseAngle = (wave * 15f + offset) % 90f;
                        
                        // 每波只让第一个球播放音效，第二个球静音
                        SpawnCrossWeb(ball.transform, baseAngle, rotationSpeed, playAudio: isFirstBall);
                        isFirstBall = false;
                    }

                    wave++;
                    elapsed += waveInterval;
                    yield return new WaitForSeconds(waveInterval);
                }
            }
            finally
            {
                if (id == _crossId)
                {
                    ++_crossId;
                    _silkBallWithWebAttackCoroutine = null;
                    bool active = _attackControlFsm != null && _attackControlFsm.ActiveStateName == "Silk Ball Web Attack";
                    ReleaseCrossWeb(!active);
                    if (_naChargeEffect != null) _naChargeEffect.SetActive(false);
                    if (active && _silkBallWithWebAttackDoneEvent != null)
                        _attackControlFsm!.Fsm.Event(_silkBallWithWebAttackDoneEvent);
                }
            }
        }

        private void SpawnCrossWeb(Transform followTarget, float baseAngle, float rotationSpeed, bool playAudio = false)
        {
            if (_singleWebManager == null) return;

            Vector3 pos = followTarget.position;
            Vector3 scale = new Vector3(2.4f, 1.1f, 1f);

            // 第一根丝线：根据参数决定是否播放音效
            var w1 = _singleWebManager.SpawnAndAttack(pos, new Vector3(0f, 0f, baseAngle), scale, 0f, 0.75f, playAudio);
            if (w1 != null)
            {
                _crossWebs.Add((w1, w1.Generation));
                w1.ConfigureFollowTarget(followTarget);
                w1.ConfigureContinuousRotation(true, rotationSpeed);
            }

            // 第二根丝线：始终静音
            var w2 = _singleWebManager.SpawnAndAttack(pos, new Vector3(0f, 0f, baseAngle + 90f), scale, 0f, 0.75f, false);
            if (w2 != null)
            {
                _crossWebs.Add((w2, w2.Generation));
                w2.ConfigureFollowTarget(followTarget);
                w2.ConfigureContinuousRotation(true, rotationSpeed);
            }
        }
    }
}
