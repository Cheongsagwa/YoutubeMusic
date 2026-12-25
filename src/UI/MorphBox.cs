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
        if (last == null || !Anim.Enabled || !IsLoaded || width < 1) { Settle(); return; }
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

    internal void Settle()
    {
        Tween.Stop(this);
        foreach (var old in Children.Where(c => c != _shown).ToList()) Children.Remove(old);
        Height = double.NaN;
        Clip = null;
    }
}

/// <summary>업데이트 창의 한 상태 — 회색 칸 안의 것(Main)과 그 아래 것(Rest)</summary>
internal sealed record UpdatePage(string Title, bool X, FrameworkElement Main, params FrameworkElement[] Rest);

/// <summary>
/// 업데이트 창의 틀 — 제목 · X · 회색 칸은 늘 같은 것을 두고, 칸의 크기와 안의 내용만 바꾼다.
/// (화면을 통째로 갈아 끼우면 같은 제목 · 칸까지 사라졌다 나타나 새로고침처럼 보였다)
/// </summary>
internal sealed class UpdateStage : StackPanel
{
    private readonly MorphBox _title = new(), _main = new(), _rest = new();
    private readonly IconButton _x = OneDialog.CloseMark();

    internal UpdatePage? Page { get; private set; }
    internal MorphBox Main => _main;
    internal MorphBox Rest => _rest;
    internal MorphBox Title => _title;

    internal UpdateStage()
    {
        Children.Add(new Grid { Height = 40, Children = { _title, _x } });
        Children.Add(new Border { CornerRadius = new CornerRadius(18), Background = Theme.B(Theme.Chip), Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 12, 0, 0), Child = _main });
        Children.Add(_rest);
    }

    internal void Swap(UpdatePage page)
    {
        var last = Page;
        Page = page;
        if (last?.Title != page.Title)
        {
            var t = Theme.Text(page.Title, 20, FontWeights.ExtraBold, Theme.OnSurface);
            t.Height = 40;
            t.Padding = new Thickness(0, 6, 0, 0);
            _title.Swap(t);
        }
        if (last?.X != page.X)
        {
            _x.IsHitTestVisible = page.X;
            Anim.Opacity(_x, page.X ? 1 : 0, last == null ? 1 : Anim.Fast);
        }
        _main.Swap(page.Main);
        // 간격은 아래 것들이 갖고 있어서, 아래에 아무것도 없으면 창이 칸에서 끝난다
        var rest = new StackPanel();
        foreach (var r in page.Rest)
        {
            r.Margin = new Thickness(0, 12, 0, 0);
            rest.Children.Add(r);
        }
        _rest.Swap(rest);
    }
}
