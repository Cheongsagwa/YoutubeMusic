namespace OneMusic.UI;

internal static class RenderLoop
{
    internal static readonly FrameClock Main = new();
    internal static readonly FrameClock Tray = new(true);
    internal static void SetTrayVisible(bool visible) => Tray.Pause(!visible);

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    /// <summary>
    /// 최소화 · 트레이로 안 보일 때만 멈춘다. 다른 앱이 전체 화면이면 멈추지 않고 느리게 그린다
    /// (다른 모니터에서 시간 · 가사를 볼 수 있게, 게임에 부담은 덜 주게)
    /// </summary>
    public static void Check(bool hidden, bool active)
    {
        bool full = !hidden && !active && SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;
        Apply(hidden, full);
    }

    internal static void Apply(bool hidden, bool full)
    {
        Main.Slow(full);
        Main.Pause(hidden);
        // 미리 받기는 전체 화면 앱이 있으면 쉰다
        OneMusic.Core.ImageCache.Paused = hidden || full;
    }
}

internal sealed class FrameClock
{
    public FrameClock(bool paused = false) { if (paused) Pause(true); }
    private event EventHandler<object>? Frames;
    private bool _attached;
    private readonly HashSet<DispatcherQueueTimer> IdleTimers = new();

    internal void Watch(DispatcherQueueTimer timer)
    {
        IdleTimers.Add(timer);
        if (_resume == null) timer.Start();
    }

    internal void Unwatch(DispatcherQueueTimer? timer)
    {
        if (timer == null) return;
        IdleTimers.Remove(timer);
        timer.Stop();
    }
    private TaskCompletionSource? _resume;
    internal bool IsPaused => _resume != null;
    /// <summary>멈추거나 다시 돌 때 — 컴포지션에서 스스로 도는 움직임용</summary>
    internal event Action<bool>? Paused;
    public Task Visible => _resume?.Task ?? Task.CompletedTask;

    public event EventHandler<object> Rendering
    {
        add { Frames += value; Refresh(); }
        remove { Frames -= value; Refresh(); }
    }

    public void Pause(bool pause)
    {
        if (pause == (_resume != null)) return;
        foreach (var timer in IdleTimers)
        {
            if (pause) timer.Stop();
            else timer.Start();
        }
        if (pause) _resume ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        else { var pending = _resume; _resume = null; pending?.TrySetResult(); }
        Refresh();
        Paused?.Invoke(pause);
    }

    private bool _slow;
    internal bool IsSlow => _slow;
    private DispatcherQueueTimer? _slowTimer;
    /// <summary>모니터 주사율 대신 초당 30번만</summary>
    internal void Slow(bool slow)
    {
        if (_slow == slow) return;
        Detach();
        _slow = slow;
        Refresh();
    }

    private void Refresh()
    {
        bool needed = _resume == null && Frames != null;
        if (needed == _attached) return;
        if (!needed) { Detach(); return; }
        _attached = true;
        if (!_slow) { CompositionTarget.Rendering += Frame; return; }
        if (_slowTimer == null)
        {
            _slowTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _slowTimer.Interval = TimeSpan.FromMilliseconds(33);
            _slowTimer.Tick += (s, _) => { if (_attached && _slow) Frame(s, s); };
        }
        _slowTimer.Start();
    }

    private void Detach()
    {
        if (!_attached) return;
        _attached = false;
        if (_slow) _slowTimer?.Stop();
        else CompositionTarget.Rendering -= Frame;
    }
    private void Frame(object? sender, object args) => Frames?.Invoke(sender, args);
}
