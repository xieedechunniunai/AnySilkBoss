using System;

namespace AnySilkBoss.Source.Tools;

// 无 Unity 依赖，可在离线回归测试中直接复用。
internal static class ArenaRules
{
    internal static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    internal static float LandingX(float startX, float startY, float currentY)
    {
        float remaining = Math.Clamp((currentY - 57f) / Math.Max(1f, startY - 57f), 0f, 1f);
        return 40f + (startX - 40f) * remaining;
    }
    internal static int Shortfall(int target, int active) => Math.Max(0, Math.Clamp(target, 1, 6) - active);
}
