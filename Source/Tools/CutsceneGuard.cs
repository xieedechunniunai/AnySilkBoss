using System;
using System.Reflection;
using GlobalEnums;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AnySilkBoss.Source.Tools;

/// <summary>仅在模组接管操作的过场使用。1.1 由游戏按对象配对，旧版还原角色原来的受击模式。</summary>
internal struct CutsceneGuard
{
    private static readonly Type? Source = typeof(HeroController).Assembly.GetType("HeroInvincibilitySource");
    private static readonly Action<Object>? Add = Bind<Action<Object>>("Add", typeof(void));
    private static readonly Func<Object, bool>? Remove = Bind<Func<Object, bool>>("Remove", typeof(bool));
    private Object? _owner;
    private HeroController? _legacyHero;
    private DamageMode _previous;

    private static T? Bind<T>(string name, Type result) where T : Delegate
    {
        if (Source == null) return null;
        foreach (var method in Source.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (method.Name != name || method.IsGenericMethod || method.ReturnType != result) continue;
            var args = method.GetParameters();
            if (args.Length == 1 && args[0].ParameterType == typeof(Object))
                return Delegate.CreateDelegate(typeof(T), method, false) as T;
        }
        return null;
    }

    public void Begin(Object owner, HeroController hero)
    {
        if (_owner != null || _legacyHero != null || hero.cState.dead) return;
        if (Add != null && Remove != null)
        {
            Add(owner);
            _owner = owner;
            return;
        }
        _legacyHero = hero;
        _previous = hero.damageMode;
        hero.damageMode = DamageMode.NO_DAMAGE;
    }

    public void End()
    {
        if (!ReferenceEquals(_owner, null)) Remove?.Invoke(_owner);
        if (_legacyHero != null && _legacyHero.damageMode == DamageMode.NO_DAMAGE)
            _legacyHero.damageMode = _previous;
        this = default;
    }
}
