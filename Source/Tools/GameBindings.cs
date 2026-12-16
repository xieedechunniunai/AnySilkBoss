using System;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using UnityEngine;

namespace AnySilkBoss.Source.Tools;

/// <summary>只有原参数不变且追加参数有默认值时，才允许旧调用继续工作。</summary>
internal static class GameBindings
{
    internal static Type? FindLoaded(string name)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic) continue;
            var type = assembly.GetType(name, false);
            if (type != null) return type;
        }
        return null;
    }

    internal static MethodInfo Resolve(Type owner, string name, Type result, params Type[] prefix)
    {
        var compatible = owner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                           BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.Name == name && m.ReturnType == result && !m.ContainsGenericParameters)
            .Where(m => Matches(m.GetParameters(), prefix))
            .OrderBy(m => m.GetParameters().Length).ToArray();

        if (compatible.Length == 0)
            throw new MissingMethodException(owner.FullName, name);
        if (compatible.Length > 1 &&
            compatible[0].GetParameters().Length == compatible[1].GetParameters().Length)
            throw new AmbiguousMatchException($"{owner.FullName}.{name}");
        return compatible[0];
    }

    internal static bool Matches(ParameterInfo[] actual, Type[] expected)
    {
        if (actual.Length < expected.Length) return false;
        for (int i = 0; i < actual.Length; i++)
        {
            if (i < expected.Length)
            {
                if (actual[i].ParameterType != expected[i]) return false;
            }
            else if (!actual[i].HasDefaultValue || actual[i].ParameterType.IsByRef)
                return false;
        }
        return true;
    }

    private static readonly Lazy<MethodInfo> Damage = new(() =>
        Resolve(typeof(HeroController), "TakeDamage", typeof(void),
            typeof(GameObject), typeof(CollisionSide), typeof(int),
            typeof(HazardType), typeof(DamagePropertyFlags)));

    public static MethodInfo DamageMethod => Damage.Value;

    private static bool _damageFailureLogged;

    // 领域每秒至多一次。不要使用旧引用程序集把五参调用固化进 IL。
    public static void ApplyDomainDamage(HeroController hero, int amount)
    {
        try
        {
            MethodInfo method = DamageMethod;
            var parameters = method.GetParameters();
            object?[] args = new object?[parameters.Length];
            args[1] = CollisionSide.other;
            args[2] = amount;
            args[3] = HazardType.NON_HAZARD;
            args[4] = DamagePropertyFlags.None;
            for (int i = 5; i < args.Length; i++) args[i] = parameters[i].DefaultValue;
            method.Invoke(hero, args);
        }
        catch (Exception ex)
        {
            if (!_damageFailureLogged) Log.Error($"[Domain] TakeDamage 调用失败: {ex}");
            _damageFailureLogged = true;
        }
    }
}
