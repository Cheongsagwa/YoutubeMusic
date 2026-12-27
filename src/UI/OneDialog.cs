namespace OneMusic.UI;

/// <summary>
/// One UI 대화상자 — 윈도우 기본 ContentDialog 대신 앱 맨 위 층에 직접 그린다
/// (그래야 뒤가 진하게 흐려지고, pear 처럼 스프링으로 튀어나온다: oneui-pop morph 560ms spring).
/// 뒤는 검게 덮이고(45%), 가운데 둥근(28) 유리 카드에 제목 · 내용 · [취소] [확인]. Esc = 취소, 바깥을 눌러도 취소
/// </summary>
public static class OneDialog
{
    private static Grid? _layer;
    private static TaskCompletionSource<bool>? _open;
    private static Border? _card;
    private static XRect? _smoke;

    public static bool IsOpen => _open != null;
    /// <summary>대화상자가 쓸 수 있는 높이 (창 위아래 여백을 뺀다)</summary>
    internal static double Room => Math.Max(240, (_layer?.XamlRoot?.Size.Height ?? 800) - 80);

    public static void Attach(Grid root)
    {
        _layer = new Grid { Visibility = Visibility.Collapsed };
        root.Children.Add(_layer);
    }

    /// <summary>확인을 누르면 true. ready 에 '확인 누르기' 동작을 넘겨 준다 (입력 칸 Enter 용)</summary>
    /// <summary>primary 가 "" 이면 아래 버튼 없이 오른쪽 위 X 로 닫는다 (보기만 하는 창)</summary>
    /// <summary>parts — 내용 안에서 차례로 나타날 것들 (없으면 내용이 한 덩어리)</summary>
    /// <summary>plain 이면 버튼 하나를 흰색 대신 회색으로 (진행 중 '취소' 처럼 강조할 게 아닌 버튼)</summary>
    public static Task<bool> Show(string title, FrameworkElement? content, string primary, string close = "취소", Action<Action>? ready = null, double width = 420, bool plain = false, IEnumerable<UIElement>? parts = null)
    {
        if (_layer == null) return Task.FromResult(false);
        Cancel();
        OneMenu.CloseAll();
        var tcs = _open = new TaskCompletionSource<bool>();
        _layer.Children.Clear();
        _smoke = new XRect { Fill = Theme.B(Color.FromArgb(115, 0, 0, 0)) };
        _smoke.PointerPressed += (_, e) => { if (Anim.SideButton(e)) return; e.Handled = true; Finish(false); };
        _layer.Children.Add(_smoke);

        var stack = new StackPanel { Spacing = 16 };
        var t = Theme.Text(title, 20, FontWeights.ExtraBold, Theme.OnSurface, 2);
        if (primary.Length > 0) stack.Children.Add(t);
        else if (title.Length > 0) // 제목까지 "" 이면 내용이 머리를 직접 그린다
        {
            var top = new Grid();
            t.VerticalAlignment = VerticalAlignment.Center;
            t.Margin = new Thickness(0, 0, 48, 0);
            top.Children.Add(t);
            top.Children.Add(CloseMark());
            stack.Children.Add(top);
        }
        if (content != null) stack.Children.Add(content);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        // close 가 "" 이면 확인 버튼 하나만 (알려 주기만 하는 창)
        if (close.Length > 0) buttons.Children.Add(Button(close, false, () => Finish(false)));
        if (primary.Length > 0) buttons.Children.Add(Button(primary, !plain, () => Finish(true)));
        if (primary.Length > 0) stack.Children.Add(buttons);
        _card = new Border
        {
            Width = width,
            Padding = new Thickness(28, 24, 24, 20),
            CornerRadius = new CornerRadius(Theme.RadiusFloat),
            Background = Theme.BarGlass(),
            BorderBrush = Theme.B(Color.FromArgb(24, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = stack,
        };
        _layer.Children.Add(Anim.ShadowFor(_card, 48));
        _layer.Children.Add(_card);
        _layer.Visibility = Visibility.Visible;
        Anim.V(_smoke).Opacity = 0;
        Anim.Opacity(_smoke, 1, Anim.Medium);
        _card.Measure(new Size(width, double.PositiveInfinity));
        Anim.PopSpring(_card);
        // 카드가 떠오르는 동안 제목 → 내용 → 버튼이 살짝 늦게 따라온다. 칸이 많아도 여섯 번째부터는 같이
        var step = 0;
        foreach (var part in stack.Children.SelectMany(p => p == content && parts != null ? parts : [p]).ToList())
            Anim.Appear(part, 50 + 35 * Math.Min(step++, 5), 18);
        ready?.Invoke(() => Finish(true));
        return tcs.Task;
    }

    /// <summary>오른쪽 위 X</summary>
    internal static IconButton CloseMark()
    {
        var x = new IconButton(36) { Content = Theme.Icon(Icons.Close, 20, Colors.White, stroke: true), HorizontalAlignment = HorizontalAlignment.Right };
        Tip.Set(x, "닫기");
        x.Click += () => Finish(false);
        return x;
    }

    /// <summary>그림 하나를 크게 (버튼 없이) — 아무 데나 누르거나 Esc 로 닫는다</summary>
    internal static void Peek(FrameworkElement content)
    {
        if (_layer == null) return;
        Cancel();
        OneMenu.CloseAll();
        _open = new TaskCompletionSource<bool>();
        _layer.Children.Clear();
        _smoke = new XRect { Fill = Theme.B(Color.FromArgb(170, 0, 0, 0)) };
        _smoke.PointerPressed += (_, e) => { if (Anim.SideButton(e)) return; e.Handled = true; Finish(false); };
        _layer.Children.Add(_smoke);
        _card = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = content };
        _card.Tapped += (_, e) => { e.Handled = true; Finish(false); };
        _layer.Children.Add(_card);
        _layer.Visibility = Visibility.Visible;
        Anim.V(_smoke).Opacity = 0;
        Anim.Opacity(_smoke, 1, Anim.Medium);
        _card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Anim.PopSpring(_card);
    }

    /// <summary>열려 있으면 취소로 닫는다 (Esc)</summary>
    public static void Cancel() => Finish(false);

    private static async void Finish(bool ok)
    {
        if (_open is not { } tcs || _layer == null) return;
        _open = null;
        tcs.TrySetResult(ok);
        var card = _card;
        var smoke = _smoke;
        if (card != null)
        {
            // oneui-pop-out: 200ms 동안 0.94 로 줄며 사라짐
            card.IsHitTestVisible = false;
            Anim.Opacity(card, 0, 200);
            Anim.Scale(card, 0.94f);
        }
        if (smoke != null)
        {
            smoke.IsHitTestVisible = false;
            Anim.Opacity(smoke, 0, Anim.Fast);
        }
        await Task.Delay(220);
        if (_open != null) return; // 그 사이 새 대화상자가 열림
        _layer.Children.Clear();
        _layer.Visibility = Visibility.Collapsed;
    }

    /// <summary>대화상자 버튼 (흰 = 주 동작, 회색 = 나머지). 작은 건 height 34 — 대화상자 안 줄에 넣을 때, 40 은 화면의 동그라미 버튼 자리</summary>
    internal static FrameworkElement Button(string text, bool primary, Action click, double height = 44)
    {
        var label = Theme.Text(text, height < 40 ? 13 : 15, FontWeights.Bold, primary ? Colors.Black : Theme.OnSurface);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var idle = primary ? Colors.White : Theme.Chip;
        var hover = primary ? Color.FromArgb(255, 230, 230, 232) : Theme.ChipHover;
        var b = new Border
        {
            Height = height,
            MinWidth = height < 44 ? 0 : 96,
            Padding = new Thickness(height < 40 ? 16 : height < 44 ? 25 : 20, 0, height < 40 ? 16 : height < 44 ? 25 : 20, 0),
            CornerRadius = new CornerRadius(height / 2),
            Background = Theme.B(idle),
            Child = label,
        };
        SmoothShape.Pill(b, idle, hover);
        Anim.Pressable(b);
        b.Tapped += (_, e) => { e.Handled = true; click(); };
        return b;
    }
}
