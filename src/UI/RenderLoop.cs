namespace OneMusic.UI;

internal static class RenderLoop
{
    private static event EventHandler<object>? Frames;
    private static bool _attached;
    private static TaskCompletionSource? _resume;
    public static Task Visible => _resume?.Task ?? Task.CompletedTask;

    public static event EventHandler<object> Rendering
    {
        add { Frames += value; Refresh(); }
        remove { Frames -= value; Refresh(); }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    public static void Check(bool hidden, bool active)
    {
        bool pause = hidden || (!active && SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4);
        if (pause) _resume ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        else { var pending = _resume; _resume = null; pending?.TrySetResult(); }
        OneMusic.Core.ImageCache.Paused = pause;
        Refresh();
    }

    private static void Refresh()
    {
        bool needed = _resume == null && Frames != null;
        if (needed == _attached) return;
        _attached = needed;
        if (needed) CompositionTarget.Rendering += Frame;
        else CompositionTarget.Rendering -= Frame;
    }
    private static void Frame(object? sender, object args) => Frames?.Invoke(sender, args);
}
