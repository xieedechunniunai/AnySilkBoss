using System;
using UnityEngine;
using HutongGames.PlayMaker;
using static AnySilkBoss.Source.Tools.FsmStateBuilder;

namespace AnySilkBoss.Source.Tools;

/// <summary>大丝球根据实际蓄力、发射、爆发事件推进。失效和切场均可单独中止。</summary>
internal sealed class BigBallSequence
{
    private const string Volley = "BIG SILK BALL VOLLEY";
    private const string Burst = "BIG SILK BALL BURST";
    private const string Complete = "BIG SILK BALL COMPLETE";
    private const string Unlock = "BIG SILK BALL UNLOCK";
    private GameObject? _ball;
    private int _completed;
    private int _version;

    internal void Begin(GameObject? ball)
    {
        _version++;
        _ball = ball;
        _completed = 0;
    }

    internal void Notify(GameObject sender, string signal)
    {
        if (sender == null || sender != _ball) return;
        int stage = signal switch
        {
            "ChargeComplete" => 1,
            "ShootComplete" => 2,
            "BurstComplete" => 3,
            _ => 0
        };
        // 多个回调可能在 Observe 下一次运行前到达，迟到的蓄力通知不能把阶段倒退到齐射之前。
        _completed = Math.Max(_completed, stage);
    }

    internal void Link(PlayMakerFSM phase, FsmState charge, FsmState end)
    {
        var shoot = CreateAndAddState(phase, "Big Silk Ball Volley", "等待定向弹幕结束");
        var burst = CreateAndAddState(phase, "Big Silk Ball Burst", "等待最后一轮爆发");
        LinkStages(charge, shoot, burst, end, Complete);
    }

    internal static void LinkControl(PlayMakerFSM control, FsmState charge, FsmState idle)
    {
        var shoot = CreateAndAddState(control, "Big Silk Ball Volley Lock", "发射期间暂停漫游");
        var burst = CreateAndAddState(control, "Big Silk Ball Burst Lock", "爆发结束后恢复移动");
        shoot.Actions = burst.Actions = Array.Empty<FsmStateAction>();
        LinkStages(charge, shoot, burst, idle, Unlock);
    }

    private static void LinkStages(FsmState charge, FsmState shoot, FsmState burst, FsmState end, string finished)
    {
        FsmTransition Finish() => CreateTransition(FsmEvent.GetFsmEvent(finished), end);
        charge.Transitions = new[] { CreateTransition(FsmEvent.GetFsmEvent(Volley), shoot), Finish() };
        shoot.Transitions = new[] { CreateTransition(FsmEvent.GetFsmEvent(Burst), burst), Finish() };
        burst.Transitions = new[] { Finish() };
    }

    // 协程从 Wait 内启动，避免在 Spawn 尚未退出时丢掉事件。控制器和阶段使用同一条进度。
    internal System.Collections.IEnumerator Observe(PlayMakerFSM phase, PlayMakerFSM? control)
    {
        int version = _version;
        string expected = "Big Silk Ball Wait";
        yield return null;
        for (int step = 1; step <= 3; step++)
        {
            float deadline = Time.time + (step == 1 ? 11.5f : 12f);
            while (_completed < step && _ball != null && Time.time < deadline)
            {
                if (!Current()) yield break;
                yield return null;
            }
            if (!Current()) yield break;
            if (_completed < step)
            {
                Log.Warn($"大丝球在 {expected} 丢失或超时，结束本次大招");
                if (_ball != null) UnityEngine.Object.Destroy(_ball);
                break;
            }
            if (step == 3 || _completed >= 3) break;
            string signal = step == 1 ? Volley : Burst;
            expected = step == 1 ? "Big Silk Ball Volley" : "Big Silk Ball Burst";
            control?.SendEvent(signal);
            phase.SendEvent(signal);
            yield return null;
        }
        if (Current()) phase.SendEvent(Complete);
        bool Current() => version == _version && phase != null && phase.isActiveAndEnabled &&
            phase.ActiveStateName == expected;
    }
}
