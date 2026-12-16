using System.Collections;
using HutongGames.PlayMaker;
using UnityEngine;
using AnySilkBoss.Source.Managers;

namespace AnySilkBoss.Source.Tools;

internal static class BladeMotion
{
    // Stagger Finish 和 Rise 各要一次 RETURN。不能把第二次的计时器放在已结束的 Roar Done 上。
    internal static IEnumerator ReturnAfterClimbRoar(MonoBehaviour phase, GameObject[] blades)
    {
        yield return new WaitForSeconds(3.5f);
        if (!Alive(phase)) yield break;
        Send(blades, "BLADES RETURN", "Stagger Finish");
        yield return new WaitForSeconds(1f);
        if (!Alive(phase)) yield break;
        Send(blades, "BLADES RETURN", "Rise");
        // 低帧率或暂停时第一轮可能有针仍在 Stagger Drop，只重发给仍在等待的针。
        for (int i = 0; i < 8 && Alive(phase); i++)
        {
            yield return new WaitForSeconds(0.1f);
            if (!Alive(phase)) yield break;
            bool waiting = false;
            foreach (var blade in blades)
            {
                if (blade == null) continue;
                var control = PlayMakerFSM.FindFsmOnGameObject(blade, "Control");
                if (control == null) continue;
                if (control.ActiveStateName is "Stagger Finish" or "Rise")
                    control.SendEvent("BLADES RETURN");
                waiting |= control.ActiveStateName is "Stagger Drop" or "Stagger Finish" or "Rerise Follow" or "Rise";
            }
            if (!waiting) break;
        }
    }

    private static bool Alive(MonoBehaviour phase) => phase != null && phase.isActiveAndEnabled &&
        Plugin.IsInBossRoom && !MemoryManager.Exiting && !DeathManager.Retrying;

    internal static void Send(GameObject[] blades, string name, string? requiredState = null)
    {
        foreach (var blade in blades)
        {
            if (blade == null) continue;
            var control = PlayMakerFSM.FindFsmOnGameObject(blade, "Control");
            if (control != null && (requiredState == null || control.ActiveStateName == requiredState))
                control.SendEvent(name);
        }
    }

    // 攻击可以从任意全局转换抢入。手的负缩放不能继续影响已离手的针。
    internal static void Detach(Transform blade)
    {
        var parent = blade.parent;
        if (parent == null || (parent.name != "Hand L" && parent.name != "Hand R")) return;
        blade.SetParent(null, true);
        var scale = blade.localScale;
        scale.x = Mathf.Abs(scale.x);
        blade.localScale = scale;
    }

    // 角色可在状态机 Update 之后越过针身。只校正反向预警，不改冲刺护身针的角度和攻击轨迹。
    internal static void CheckOrbitFacing(PlayMakerFSM? control)
    {
        if (control == null || !control.isActiveAndEnabled || control.ActiveStateName != "Orbit Start" ||
            Time.timeScale <= 0f) return;
        var target = MemoryManager.GetCurrentHeroGameObject();
        if (target == null) return;
        var blade = control.transform;
        Vector2 inward = target.transform.position - blade.position;
        if (inward.sqrMagnitude > 0.0001f && Vector2.Dot(blade.TransformVector(Vector3.left), inward) < 0f)
            FaceShot(blade, Mathf.Atan2(inward.y, inward.x) * Mathf.Rad2Deg);
    }

    internal static void BindShot(PlayMakerFSM? control)
    {
        if (control == null) return;
        var shoot = System.Array.Find(control.FsmStates, state => state.Name == "Shoot");
        var angle = control.FsmVariables.FindFsmFloat("Attack Angle");
        if (shoot == null || angle == null) return;
        var actions = new FsmStateAction[shoot.Actions.Length + 1];
        actions[0] = new AimBlade { Angle = angle };
        shoot.Actions.CopyTo(actions, 1);
        shoot.Actions = actions;
    }

    private sealed class AimBlade : FsmStateAction
    {
        public FsmFloat Angle = null!;
        public override void OnEnter()
        {
            Detach(Owner.transform);
            FaceShot(Owner.transform, Angle.Value);
            Finish();
        }
    }

    // 原生 Finger Blade 的尖端在局部 -X。FW Pin 的尖端在 +X，不能套用该校正。
    internal static void FaceShot(Transform blade, float degrees)
    {
        var axis = blade.TransformVector(Vector3.left);
        if (axis.sqrMagnitude < 0.0001f) return;
        float current = Mathf.Atan2(axis.y, axis.x) * Mathf.Rad2Deg;
        float delta = Mathf.DeltaAngle(current, degrees);
        if (Mathf.Abs(delta) > 0.01f)
            blade.rotation = Quaternion.AngleAxis(delta, Vector3.forward) * blade.rotation;
    }
}
