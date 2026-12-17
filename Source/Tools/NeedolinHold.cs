namespace AnySilkBoss.Source.Tools;

/// <summary>首次进房可以从正在播放的挽歌开始计时。只有用过一次或正在梦境切场时才等待松键。</summary>
internal struct NeedolinHold
{
    private float _elapsed;
    private bool _waitForRelease;
    private string? _lastBlock;

    internal void Reset(bool waitForRelease)
    {
        _elapsed = 0f;
        _waitForRelease = waitForRelease;
        _lastBlock = null;
    }

    internal void Interrupt(string reason)
    {
        if (_elapsed <= 0f) return;
        Log.Info($"[Needolin] 计时中断 {_elapsed:F2}s，{reason}");
        _elapsed = 0f;
    }

    internal bool Tick(bool playing, bool pressed, bool leaving, string? blocked, float deltaTime)
    {
        if (!playing)
        {
            Interrupt("演奏停止");
            // 原版 FSM CANCEL 会主动停音。按键仍按住时不能把这次停音当成松键。
            if (!pressed) _waitForRelease = false;
            _lastBlock = null;
            return false;
        }
        if (_waitForRelease) blocked = "等待松开弹琴键再演奏";
        if (blocked != null)
        {
            if (_lastBlock != blocked) Log.Info($"[Needolin] 暂停计时 {_elapsed:F2}s，{blocked}");
            _lastBlock = blocked;
            _elapsed = 0f;
            return false;
        }

        _lastBlock = null;
        if (_elapsed == 0f) Log.Info($"[Needolin] 开始计时，{(leaving ? "离梦" : "入梦")}");
        _elapsed += deltaTime;
        if (_elapsed < 3f) return false;
        Reset(waitForRelease: true);
        Log.Info($"[Needolin] 连续演奏满 3 秒，申请{(leaving ? "离梦" : "入梦")}");
        return true;
    }
}
