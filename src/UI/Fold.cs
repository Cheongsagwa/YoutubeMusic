namespace OneMusic.UI;

/// <summary>접으며 사라지기 — 흐려지는 동안 높이도 함께 줄어 아래 내용이 툭 튀지 않고 따라 올라온다</summary>
internal static class Fold
{
    // 닫히는 중인 것과 원래 여백 · 높이 (줄처럼 높이가 정해진 것은 다시 펼 때 그 높이로)
    private static readonly Dictionary<FrameworkElement, (Thickness Margin, double Height)> Closing = new();

    /// <summary>닫히는 중이면 이미 닫힌 것으로 친다 (그때 다시 누르면 펼친다)</summary>
    internal static bool IsOpen(FrameworkElement el) => el.Visibility == Visibility.Visible && !Closing.ContainsKey(el);

    internal static void Open(FrameworkElement el, float fromY = 8)
    {
        Reset(el);
        el.Visibility = Visibility.Visible;
        Anim.Appear(el, 0, fromY);
    }

    internal static void Close(FrameworkElement el, Action? done = null)
    {
        if (!IsOpen(el)) return;
        void End()
        {
            el.Visibility = Visibility.Collapsed;
            Reset(el);
            done?.Invoke();
        }
        var from = el.ActualHeight;
        if (!Anim.Enabled || !el.IsLoaded || from < 1) { End(); return; }
        var m = el.Margin;
        Closing[el] = (m, el.Height);
        el.IsHitTestVisible = false;
        var clip = new RectangleGeometry();
        el.Clip = clip;
        Anim.Opacity(el, 0, 260);
        Tween.Run(el, 320, Tween.Out, k =>
        {
            var h = Math.Max(0, from * (1 - k));
            el.Height = h;
            el.Margin = new Thickness(m.Left, m.Top * (1 - k), m.Right, m.Bottom * (1 - k));
            clip.Rect = new Rect(-100, 0, 20000, h);
            if (k >= 1) End();
        });
    }

    /// <summary>펼치며 나타나기 (Remove 의 짝) — 높이가 늘며 아래 내용을 밀어 내린다</summary>
    internal static void Grow(FrameworkElement el)
    {
        if (!Anim.Enabled) return;
        el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var to = el.DesiredSize.Height - el.Margin.Top - el.Margin.Bottom;
        if (to < 1) return;
        var clip = new RectangleGeometry();
        el.Clip = clip;
        el.Height = 0;
        Anim.V(el).Opacity = 0;
        Anim.Opacity(el, 1, 320);
        Tween.Run(el, 320, Tween.Out, k =>
        {
            el.Height = k >= 1 ? double.NaN : to * k;
            clip.Rect = new Rect(-100, 0, 20000, to * k);
            if (k >= 1) el.Clip = null;
        });
    }

    /// <summary>줄을 접은 뒤 목록에서 뺀다</summary>
    internal static void Remove(FrameworkElement el, Action? done = null) => Close(el, () =>
    {
        (el.Parent as Panel)?.Children.Remove(el);
        done?.Invoke();
    });

    /// <summary>움직임 없이 바로 닫는다</summary>
    internal static void Hide(FrameworkElement el)
    {
        el.Visibility = Visibility.Collapsed;
        Reset(el);
    }

    private static void Reset(FrameworkElement el)
    {
        if (!Closing.Remove(el, out var was)) return;
        Tween.Stop(el);
        el.Height = was.Height;
        el.Margin = was.Margin;
        el.Clip = null;
        el.IsHitTestVisible = true;
        var v = Anim.V(el);
        v.StopAnimation("Opacity");
        v.Opacity = 1;
    }
}
