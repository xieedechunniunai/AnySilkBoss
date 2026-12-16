using System.Collections;
using GlobalEnums;
using UnityEngine;
using AnySilkBoss.Source.Tools;

namespace AnySilkBoss.Source.Managers;

/// <summary>战吼、缠绕、下落和起身共用一个锁，退出时只撤回本次加上的锁。</summary>
[DefaultExecutionOrder(9000)]
internal sealed class ClimbLock : MonoBehaviour
{
    private static ClimbLock? _current;
    internal static bool Active => _current != null;
    private MonoBehaviour? _owner;
    private HeroController? _hero;
    private GameObject? _actor;
    private Rigidbody2D? _body;
    private tk2dSpriteAnimator? _sprite;
    private MeshRenderer? _mesh;
    private GameObject? _catch;
    private Vector3 _effectScale;
    private HeroLockStates _owned;
    private CutsceneGuard _guard;
    private bool _visible, _falling, _settled;
    private Vector3 _start, _held;
    private int _layer;
    private float _since;
    private string? _clip;

    internal static void Begin(MonoBehaviour owner)
    {
        if (_current != null && _current._owner == owner) return;
        CancelActive();
        var hero = HeroController.instance;
        var actor = MemoryManager.GetCurrentHeroGameObject();
        if (hero == null || actor == null || !Plugin.IsInBossRoom || MemoryManager.Exiting ||
            DeathManager.Retrying || hero.cState.dead || !owner.isActiveAndEnabled) return;
        var gate = owner.gameObject.AddComponent<ClimbLock>();
        _current = gate;
        gate._owner = owner;
        gate._hero = hero;
        gate._actor = actor;
        gate._body = actor.GetComponent<Rigidbody2D>();
        gate._mesh = actor.GetComponent<MeshRenderer>();
        // 蓝血针会暂时隐藏本体。战吼取消技能后，应恢复当前可见角色，不能显示 KIS 的隐藏代理。
        gate._visible = gate._mesh != null && (gate._mesh.enabled || actor != hero.gameObject ||
            MemoryManager.IsCurrentPlayerHornet());
        gate._sprite = actor.GetComponent<tk2dSpriteAnimator>();
        gate._layer = actor.layer;
        gate._start = gate._held = actor.transform.position;
        gate._since = Time.time;
        // 过场保护交给原版按对象管理，不改玩家持久字段，不覆盖其他组件持有的保护。
        gate._guard.Begin(gate, hero);
        hero.AddInputBlocker(gate);
        // 原版 Roar Lock Start 已广播技能取消。补清排队输入，避免松开后补投工具。
        hero.ResetInputQueues();
        hero.CancelAttack();
        gate.AcquireMissingLocks();
        hero.RelinquishControl();
        hero.StopAnimationControl();
        hero.AffectedByGravity(false);
        gate.Hold();
        gate.Play("Roar Lock");
        Log.Info($"[Climb] 已锁定 {actor.name} from={gate._start}");
    }

    private void Play(string name)
    {
        if (_sprite == null || _sprite.Library == null || _sprite.Library.GetClipByName(name) == null)
        {
            _clip = null; // KIS 可以缺少大黄蜂专用动画，仍保留下落和操作锁。
            return;
        }
        _clip = name;
        if (_hero != null && _actor == _hero.gameObject) _hero.AnimCtrl.PlayClipForced(name);
        else _sprite.Play(name);
    }

    private void AcquireMissingLocks()
    {
        if (_hero == null) return;
        const HeroLockStates required = HeroLockStates.ControlLocked |
            HeroLockStates.AnimationLocked | HeroLockStates.GravityLocked;
        // 技能有同步取消和等下一帧取消两种路径，只补缺少的位。
        var missing = required & ~_hero.HeroLockState;
        if (missing == HeroLockStates.None) return;
        _owned |= missing;
        _hero.AddLockStates(missing);
    }

    private void Hold()
    {
        if (_actor == null) return;
        if (_body != null)
        {
            _body.linearVelocity = Vector2.zero;
            _body.position = _held;
        }
        _actor.transform.position = _held;
        if (_hero != null)
        {
            AcquireMissingLocks();
            if (_hero.IsGravityApplied || (_body != null && _body.gravityScale > 0f))
                _hero.AffectedByGravity(false);
            if (_hero.acceptingInput) _hero.RelinquishControl();
            if (_hero.HasAnimationControl) _hero.StopAnimationControl();
        }
        if (_clip != null && _sprite != null && _sprite.CurrentClip?.name != _clip)
            _sprite.Play(_clip);
        if (_catch != null)
        {
            UpdateCatch();
            if (_mesh != null) _mesh.enabled = false;
        }
    }

    // Catch 的音效动作可能异步追加，位置和显隐直接绑定当前过场对象，不序列化临时 FSM 变量。
    internal static void ShowCatch(MonoBehaviour owner, GameObject? effect)
    {
        var gate = _current;
        if (gate == null || gate._owner != owner || gate._actor == null || gate._mesh == null ||
            effect == null || effect.scene != owner.gameObject.scene) return;
        gate.HideCatch();
        effect.SetActive(false);
        gate._effectScale = effect.transform.localScale;
        gate._catch = effect;
        gate.UpdateCatch();
        effect.SetActive(true);
        if (!effect.activeInHierarchy)
        {
            gate.HideCatch();
            return;
        }
        gate._mesh.enabled = false;
    }

    private void UpdateCatch()
    {
        if (_catch == null || _actor == null) return;
        var t = _catch.transform;
        var sign = Mathf.Sign(_actor.transform.lossyScale.x);
        var scale = _effectScale;
        scale.x = Mathf.Abs(scale.x) * sign * (t.parent == null ? 1f : Mathf.Sign(t.parent.lossyScale.x));
        t.localScale = scale;
        t.position = new Vector3(_held.x, _held.y, 0.006f);
    }

    private void HideCatch()
    {
        if (_catch == null) return;
        _catch.SetActive(false);
        _catch.transform.localScale = _effectScale;
        _catch = null;
    }

    internal static void PrepareFall(MonoBehaviour owner)
    {
        var gate = _current;
        if (gate == null || gate._owner != owner) return;
        // 解缚后的 0.2 秒是坠落起势。先切动作再显身，避免短暂露出战吼站姿。
        gate.Play("Weak Fall");
        gate.HideCatch();
        if (gate._mesh != null) gate._mesh.enabled = gate._visible;
    }

    private void LateUpdate()
    {
        if (_current != this) return;
        if (_owner == null || _actor == null || _hero == null || !Plugin.IsInBossRoom ||
            MemoryManager.Exiting || DeathManager.Retrying)
        {
            CancelActive();
            return;
        }
        if (Time.time - _since > 20f || !_actor.activeInHierarchy)
        {
            Log.Warn("[Climb] 过场超时或角色被替换，取消锁定");
            CancelActive();
            if (MemoryManager.InArena) DeathManager.Instance?.RequestRetry();
            return;
        }
        if (!_falling && !_settled)
        {
            float t = Mathf.Clamp01((Time.time - _since) / 0.3f);
            _held.y = Mathf.Lerp(_start.y, 133.5677f, 1f - Mathf.Pow(1f - t, 3f));
        }
        Hold();
    }

    internal static void Align(MonoBehaviour owner)
    {
        Begin(owner);
        if (_current == null) return;
        _current._settled = true;
        _current._held.y = 133.5677f;
        _current.Hold();
    }

    internal static IEnumerator Fall(MonoBehaviour owner)
    {
        var gate = _current;
        if (gate == null || gate._owner != owner || gate._actor == null || gate._falling) yield break;
        gate._falling = true;
        int passThrough = LayerMask.NameToLayer("Ignore Raycast");
        if (passThrough >= 0) gate._actor.layer = passThrough;
        if (gate._clip != "Weak Fall") gate.Play("Weak Fall");
        Vector3 start = gate._held;
        float elapsed = 0;
        float duration = MemoryManager.InArena ? 2.15f : 2.3f;
        while (elapsed < duration)
        {
            if (_current != gate || gate._actor == null) yield break;
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            // 先加速再匀速，按高度计算横向位移，最后一段垂直进入落点。
            float progress = (t < 0.3f ? t * t / 0.6f : t - 0.15f) / 0.85f;
            gate._held.y = Mathf.Lerp(start.y, 53.5677f, progress);
            gate._held.x = ArenaRules.LandingX(start.x, start.y, gate._held.y);
            gate.Hold();
            yield return null;
        }
        if (_current != gate || gate._actor == null) yield break;
        gate._actor.layer = gate._layer;
        Log.Info($"[Climb] 落点 {gate._held}");
        foreach (var step in new[] { ("FallToProstrate", 1f), ("ProstrateRiseToKneel", 1f), ("GetUpToIdle", 0.3f) })
        {
            if (_current != gate) yield break;
            gate.Play(step.Item1);
            if (gate._clip != null) yield return new WaitForSeconds(step.Item2);
        }
        Release(owner);
    }

    internal static void Release(MonoBehaviour owner)
    {
        if (_current != null && _current._owner == owner) CancelActive();
    }

    private void OnDisable()
    {
        if (_current == this) CancelActive();
    }

    internal static void CancelActive()
    {
        var gate = _current;
        _current = null;
        if (gate == null) return;
        gate.HideCatch();
        if (gate._actor != null) gate._actor.layer = gate._layer;
        if (gate._mesh != null) gate._mesh.enabled = gate._visible;
        gate._guard.End();
        var hero = gate._hero;
        if (hero != null)
        {
            hero.ResetInputQueues();
            hero.RemoveInputBlocker(gate);
            hero.RemoveLockStates(gate._owned);
            if (!hero.IsBlocked(HeroLockStates.GravityLocked)) hero.AffectedByGravity(true);
            if (!hero.IsBlocked(HeroLockStates.ControlLocked)) hero.RegainControl();
            if (!hero.IsBlocked(HeroLockStates.AnimationLocked)) hero.StartAnimationControl();
        }
        Destroy(gate);
        Log.Info("[Climb] 已释放过场控制");
    }
}
