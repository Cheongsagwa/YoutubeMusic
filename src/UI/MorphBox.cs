namespace OneMusic.UI;

/// <summary>내용을 바꿔 끼우면 높이가 감속하며 따라가고, 앞뒤 내용은 겹쳐서 바뀐다 (업데이트 창)</summary>
internal sealed class MorphBox : Grid
{
    internal const int Ms = 420;
    private readonly RectangleGeometry _clip = new();
    private FrameworkElement? _shown;
    private int _gen;

    internal FrameworkElement? Shown => _shown;

    internal void Swap(FrameworkElement next)
    {
        var gen = ++_gen;
        // 도중에 또 바뀌면 지금 높이에서 이어 간다. 먼저 나가던 것은 바로 치운다
        var from = ActualHeight;
        var width = ActualWidth;
        foreach (var old in Children.Where(c => c != _shown).ToList()) Children.Remove(old);
        var last = _shown;
        _shown = next;
        next.VerticalAlignment = VerticalAlignment.Top;
        Children.Add(next);
        if (last == null || !Anim.Enabled || !IsLoaded || from < 1 || width < 1) { Settle(); return; }
        last.IsHitTestVisible = false;
        Height = from;
        next.Measure(new Size(width, double.PositiveInfinity));
        var to = next.DesiredSize.Height;
        Clip = _clip;
        Anim.V(next).Opacity = 0;
        Anim.Opacity(last, 0, 160);
        Anim.Opacity(next, 1, 260, 90);
        Tween.Run(this, Ms, Tween.Out, k =>
        {
            if (gen != _gen) return;
            Height = from + (to - from) * k;
            _clip.Rect = new Rect(-60, 0, width + 120, Height);
            if (k >= 1) Settle();
        });
    }

    private void Settle()
    {
        foreach (var old in Children.Where(c => c != _shown).ToList()) Children.Remove(old);
        Height = double.NaN;
        Clip = null;
    }
}
