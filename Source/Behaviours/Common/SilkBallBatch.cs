using System.Collections.Generic;
using AnySilkBoss.Source.Tools;

namespace AnySilkBoss.Source.Behaviours.Common;

// 仅在本次借出的生命周期内允许释放，防止旧协程释放已经被其他招式复用的球。
internal sealed class SilkBallBatch
{
    private readonly List<(SilkBallBehavior Ball, int Generation)> _items = new();
    internal int Count => _items.Count;

    internal void Add(SilkBallBehavior? ball)
    {
        if (ball != null) _items.Add((ball, ball.Generation));
    }

    internal void Clear()
    {
        // 取消施法只撤回尚未发射的球。已发射的球由命中、消散或整场清理负责回收。
        foreach (var (ball, generation) in _items)
            if (ball != null && ball.IsCurrent(generation) && ball.isPrepared)
                ball.RecycleToPool();
        _items.Clear();
    }

    internal void ReleaseAll(string attack, int expected)
    {
        int released = 0;
        foreach (var (ball, generation) in _items)
        {
            if (ball == null || !ball.IsCurrent(generation)) continue;
            if (ball.Release(generation)) released++;
            else if (ball.isPrepared) ball.RecycleToPool();
        }
        var summary = $"[SilkBall] {attack} released={released}/{expected} spawned={Count}";
        if (released != expected) Log.Warn(summary);
        else Log.Info(summary);
        _items.Clear();
    }
}
