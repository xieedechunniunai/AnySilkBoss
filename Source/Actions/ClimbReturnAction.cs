using AnySilkBoss.Source.Behaviours.Memory;
using AnySilkBoss.Source.Behaviours.Normal;
using AnySilkBoss.Source.Managers;
using CombatLog = AnySilkBoss.Source.Tools.Log;
using HutongGames.PlayMaker;
using UnityEngine;

namespace AnySilkBoss.Source.Actions;

// 用归位动作自身的进度切换阶段，旧冷却事件和其他 FINISHED 都不能提前启动 P4。
internal sealed class ClimbReturnAction : FsmStateAction
{
    internal const string Arrived = "ASB CLIMB ARRIVED";
    private Vector3 _start;
    private float _elapsed;
    private PlayMakerFSM? _control;
    private PlayMakerFSM? _attack;

    public override void OnEnter()
    {
        _elapsed = 0;
        _start = Owner.transform.position;
        _control = Pause("Control", "MOVE STOP");
        _attack = Pause("Attack Control", "ATTACK STOP");
        var pending = _control?.FsmVariables.FindFsmBool("Climb Cast Pending");
        if (pending != null) pending.Value = false;
        CombatLog.Info($"[Climb] 停止爬升出招，开始归位 {_start}");
    }

    private PlayMakerFSM? Pause(string name, string stop)
    {
        var controller = PlayMakerFSM.FindFsmOnGameObject(Owner, name);
        if (controller != null)
        {
            controller.Fsm.KillDelayedEvents();
            controller.SendEvent(stop);
        }
        return controller;
    }

    public override void OnUpdate()
    {
        if (DeathManager.Retrying || MemoryManager.Exiting || Owner == null) return;
        _elapsed += Time.deltaTime;
        // 保持原定 1.5 秒回场和 1 秒缓冲，此时移动与出招都由过场暂停。
        var target = new Vector3(_start.x, 136f, _start.z);
        Owner.transform.position = Vector3.Lerp(_start, target, Mathf.SmoothStep(0f, 1f, _elapsed / 1.5f));
        if (_elapsed < 2.5f) return;

        Owner.GetComponent<MemoryBossBehavior>()?.EnableBossCollider();
        Owner.GetComponent<BossBehavior>()?.EnableBossCollider();
        Owner.GetComponent<MemoryPhaseControlBehavior>()?.ResetClimbPhaseFlags();
        Owner.GetComponent<PhaseControlBehavior>()?.ResetClimbPhaseFlags();
        if (_control != null) _control.SendEvent("CLIMB PHASE END");
        if (_attack != null) _attack.SendEvent("CLIMB PHASE END");
        CombatLog.Info($"[Climb] 已归位 {Owner.transform.position}，恢复移动与出招");
        Fsm.Event(Arrived);
        Finish();
    }
}
