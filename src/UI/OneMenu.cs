using Microsoft.UI.Input;

namespace OneMusic.UI;

/// <summary>
/// pear ⋮ 메뉴와 같은 팝업 메뉴 — 뒤가 흐리게 비치는 유리(26px 둥근 모서리), 아이콘 + 글자 줄(48px),
/// 누른 쪽에서 캡슐이 펼쳐지며 메뉴 내용이 나타난다.
/// </summary>
public sealed class OneMenu
{
    private static readonly List<OneMenu> Open = new();
    /// <summary>메뉴를 띄우는 맨 위 층 (Popup 대신 — 재생 바에서 Popup · MenuFlyout 이 안 뜨던 문제)</summary>
    private static Grid? _layer;
    private Grid? _dismiss;
    private readonly StackPanel _items = new() { Padding = new Thickness(8) };
    private readonly Border _box;
    private bool _closing;
    private int _generation;
    private Vector2 _anchor, _travel;
    private Border? _shadow;

    private readonly double _preferredWidth;
    public OneMenu(double width = 264)
    {
        _preferredWidth = width;
        _box = new Border
        {
            Width = width,
            CornerRadius = new CornerRadius(Theme.RadiusCard),
            Background = Theme.Glass(0.62, Color.FromArgb(255, 40, 40, 44), blur: 20),
            BorderBrush = Theme.B(Color.FromArgb(24, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = _items,
        };
    }

    public static bool IsOpen => Open.Count > 0;

    public static void Attach(Grid root)
    {
        _layer = new Grid { Visibility = Visibility.Collapsed };
        root.Children.Add(_layer);
    }

    public static void CloseAll()
    {
        foreach (var m in Open.ToList()) m.Close();
    }

    /// <param name="value">제목 줄 오른쪽 끝에 흐리게 (음악 캐시의 지금 크기)</param>
    public void Header(string text, string? value = null)
    {
        var g = new Grid { Margin = new Thickness(16, 10, 16, 8) };
        g.Children.Add(Theme.Text(text, 15, FontWeights.ExtraBold, Theme.OnSurface));
        if (value != null)
        {
            var v = Theme.Text(value, 14, FontWeights.SemiBold, Theme.Secondary);
            v.HorizontalAlignment = HorizontalAlignment.Right;
            v.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(v);
        }
        _items.Children.Add(g);
    }

    /// <summary>누르지 않는 정보 줄 (전문 통계)</summary>
    public void Info(string label, string value)
    {
        var g = new Grid { Margin = new Thickness(16, 5, 16, 5), ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(Theme.Text(label, 13, FontWeights.SemiBold, Theme.Secondary));
        var v = Theme.Text(value, 13, FontWeights.SemiBold, Theme.OnSurface, 3);
        v.IsTextSelectionEnabled = true;
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        _items.Children.Add(g);
    }

    public void Separator() =>
        _items.Children.Add(new XRect { Height = 1, Fill = Theme.B(Theme.Divider), Margin = new Thickness(16, 6, 16, 6) });

    /// <param name="value">지금 값 — 이름 뒤에 붙이지 않고 오른쪽 끝에 흐리게 (재생 속도 · 보통 → 재생 속도 ········ 보통)</param>
    /// <param name="check">고른 항목 — 오른쪽 끝 체크 표시</param>
    public void Item(string text, string icon, Action click, bool keepOpen = false, string? value = null, bool check = false)
    {
        FrameworkElement? trailing = null;
        if (value != null)
        {
            var v = Theme.Text(value, 14, FontWeights.SemiBold, Theme.Secondary);
            v.MaxWidth = 120;
            trailing = v;
        }
        else if (check) trailing = Theme.Icon(Icons.Check, 18, Colors.White, stroke: true, strokeWidth: 2);
        if (trailing != null)
        {
            trailing.HorizontalAlignment = HorizontalAlignment.Right;
            trailing.VerticalAlignment = VerticalAlignment.Center;
            trailing.Margin = new Thickness(0, 0, 12, 0); // 스위치 오른쪽 끝과 맞춘다
        }
        _items.Children.Add(Row(text, icon, click, keepOpen, trailing: trailing));
    }

    private readonly List<Action> _refresh = new();

    /// <summary>
    /// 켜고 끄는 항목 — 오른쪽 One UI 스위치. 줄 어디를 눌러도 바뀌고 메뉴는 그대로 둔다 (따로 알림을 띄우지 않아도 결과가 보인다).
    /// 한 항목이 다른 항목도 바꿀 수 있으니(켤 때 바로 재생 → 이어 듣기) 누를 때마다 메뉴의 스위치를 전부 다시 맞춘다
    /// </summary>
    public void Toggle(string text, string icon, Func<bool> get, Action flip)
    {
        // 누르기는 줄이 받는다 — 스위치가 따로 받으면 두 번 바뀐다
        var sw = new OneToggle(get()) { IsHitTestVisible = false };
        // 메뉴 글자(15px) 옆에선 설정 줄 크기(48×28)가 무거워서 38×22 로 줄인다 — Viewbox 라 벡터 그대로 선명
        var small = new Viewbox { Width = 38, Height = 22, Child = sw, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), IsHitTestVisible = false };
        _items.Children.Add(Row(text, icon, () =>
        {
            flip();
            foreach (var r in _refresh) r();
        }, keepOpen: true, trailing: small));
        _refresh.Add(() => sw.Set(get(), true));
    }

    private Grid? _pair;

    /// <summary>한 줄 두 칸 (좋아요 · 싫어요). filled = 이미 누른 상태(채운 아이콘)</summary>
    public void Pair((string Text, string Icon, bool Filled, Action Click) a, (string Text, string Icon, bool Filled, Action Click) b)
    {
        if (_pair == null)
        {
            _pair = new Grid { ColumnSpacing = 4 };
            _pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _items.Children.Add(_pair);
        }
        _pair.Children.Clear();
        var ra = Row(a.Text, a.Icon, a.Click, false, center: true, filled: a.Filled);
        var rb = Row(b.Text, b.Icon, b.Click, false, center: true, filled: b.Filled);
        Grid.SetColumn(rb, 1);
        _pair.Children.Add(ra);
        _pair.Children.Add(rb);
    }

    private FrameworkElement Row(string text, string icon, Action click, bool keepOpen, bool center = false, bool filled = false, FrameworkElement? trailing = null)
    {
        var g = new Grid { Height = 48, CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Colors.Transparent) };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(center ? 0 : 16, 0, 12, 0), HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left };
        var ic = filled ? Theme.IconFilledStroke(icon, 20, Colors.White) : Theme.Icon(icon, 20, Colors.White, stroke: true, strokeWidth: 1.7);
        ic.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(ic);
        var t = Theme.Text(text, 15, FontWeights.SemiBold, Theme.OnSurface);
        t.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(t);
        g.Children.Add(row);
        if (trailing != null) g.Children.Add(trailing);
        Anim.FadeBg(g);
        g.PointerEntered += (_, _) => g.Background = Theme.B(Theme.ChipHover);
        g.PointerExited += (_, _) => g.Background = new SolidColorBrush(Colors.Transparent);
        Anim.Pressable(g, 0.96f);
        g.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (center && !filled && Anim.Enabled)
            {
                if (g.Tag != null) return;
                g.Tag = true;
                var solid = Theme.IconFilledStroke(icon, 20, Colors.White);
                solid.VerticalAlignment = VerticalAlignment.Center;
                row.Children.RemoveAt(0);
                row.Children.Insert(0, solid);
                solid.UpdateLayout();
                Anim.V(solid).Scale = new Vector3(0.65f,0.65f,1);
                Anim.ScaleTo(solid, 1, 360, Anim.Spring);
                int generation = _generation;
                if (!keepOpen) DispatcherQueue.GetForCurrentThread().TryEnqueue(async () =>
                { await Task.Delay(280); if (generation == _generation && g.IsLoaded) Close(); });
            }
            else if (!keepOpen) Close();
            try { click(); }
            catch (Exception ex) { Core.Log.Error("메뉴 동작 실패", ex); }
        };
        return g;
    }

    /// <summary>at 옆에 연다. pos(창 기준 좌표)가 있으면 그 자리에</summary>
    public void Show(FrameworkElement at, Point? pos = null)
    {
        try { ShowCore(at, pos); }
        catch (Exception e)
        {
            Core.Log.Error("메뉴 열기 실패", e);
            Toast.Show("메뉴를 열지 못함");
        }
    }

    private void ShowCore(FrameworkElement at, Point? pos)
    {
        CloseAll();
        ++_generation;
        // 닫힐 때 클릭이 안 되게 막아 둔 것을 다시 풀고, 줄어든 크기 · 투명도도 되돌린다
        // (안 풀면 두 번째로 연 메뉴는 보이기만 하고 클릭이 뒤의 '바깥 판'으로 빠져 메뉴가 그냥 닫혔다)
        _closing = false;
        _box.IsHitTestVisible = true;
        if (_box.Parent is Panel oldParent) oldParent.Children.Remove(_box);
        if (_shadow?.Parent is Panel previous) previous.Children.Remove(_shadow);
        var layer = _layer ?? throw new InvalidOperationException("메뉴 층이 없음");
        // 층은 닫혀 있을 땐 접혀(Collapsed) 있어서 크기가 0 으로 읽힌다 → 창(XamlRoot) 크기를 쓴다.
        // (예전엔 이 0 때문에 모든 메뉴가 왼쪽 위 구석 — 창 제목 줄 밑 — 으로 밀려 안 보였다)
        var win = at.XamlRoot?.Size ?? new Size(layer.ActualWidth, layer.ActualHeight);
        layer.Visibility = Visibility.Visible;
        _box.Width = Math.Min(_preferredWidth, Math.Max(1, win.Width - 16));
        _box.Margin = new Thickness(0);
        if (_box.Child is ScrollViewer scroll) scroll.MaxHeight = Math.Max(1, win.Height - 56);
        _box.Measure(new Size(_box.Width, double.PositiveInfinity));
        var w = _box.Width;
        var h = Math.Min(_box.DesiredSize.Height, Math.Max(1, win.Height - 54));
        if (_box.DesiredSize.Height > h) WrapScroll(Math.Max(1, h - 2));
        double x, y;
        if (pos is { } p)
        {
            x = p.X;
            y = p.Y;
            if (x + w > win.Width - 8 && p.X >= w + 8) x = p.X - w;
            if (y + h > win.Height - 8 && p.Y > win.Height / 2) y = p.Y - h;
        }
        else
        {
            // 창 기준 좌표 (null = 창 내용 맨 바깥)
            var r = at.TransformToVisual(null).TransformBounds(new Rect(0, 0, at.ActualWidth, at.ActualHeight));
            x = r.X + r.Width / 2 - w / 2;
            y = r.Bottom + 6;
            // 아래 공간이 없으면 위로 (재생 바의 ⋮)
            if (y + h > win.Height - 8) y = r.Y - h - 6;
        }
        // 창 제목 줄(32px)은 끌기 영역이라 그 밑으로
        x = Math.Clamp(x, 8, Math.Max(8, win.Width - w - 8));
        y = Math.Clamp(y, 40, Math.Max(40, win.Height - h - 8));
        // 바깥을 누르면 닫히는 투명 판
        _dismiss = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
        _dismiss.PointerPressed += (_, e) => { e.Handled = true; Close(); };
        _dismiss.RightTapped += (_, e) => e.Handled = true;
        _box.HorizontalAlignment = HorizontalAlignment.Left;
        _box.VerticalAlignment = VerticalAlignment.Top;
        _box.Margin = new Thickness(x, y, 0, 0);
        layer.Children.Add(_dismiss);
        _shadow ??= Anim.ShadowFor(_box, 32);
        _shadow.Margin = _box.Margin;
        _shadow.Visibility = Anim.Enabled ? Visibility.Collapsed : Visibility.Visible;
        layer.Children.Add(_shadow);
        layer.Children.Add(_box);
        Open.Add(this);
        // 펼쳐지는 시작점은 누른 곳. ⋮ 버튼은 pos 로 메뉴를 놓을 자리(버튼 왼쪽 아래)를 주므로, pos 가 at 밖이면 at 한가운데에서 시작한다
        var pressed = at.TransformToVisual(null).TransformBounds(new Rect(0, 0, at.ActualWidth, at.ActualHeight));
        var anchor = pos is { } hit && pressed.Contains(hit) ? hit : new Point(pressed.X + pressed.Width / 2, pressed.Y + pressed.Height / 2);
        Reveal(new Vector2((float)w, (float)h), new Vector2((float)(anchor.X - x), (float)(anchor.Y - y)));
    }

    // Align the initial circle with the click even when layout clamps the menu at a window edge.
    private static Vector2 Travel(Vector2 bounds, Vector2 anchor)
    {
        var radius = new Vector2(Math.Min((float)Theme.RadiusCard, Math.Min(bounds.X, bounds.Y) / 2));
        return Vector2.Clamp(anchor - Vector2.Clamp(anchor, radius, bounds - radius),
            new Vector2(-48), new Vector2(48));
    }

    private void MoveMenu(Vector2 to, int duration)
    {
        var v = Anim.V(_box);
        var move = v.Compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(1, new Vector3(to, 0), _closing ? Anim.ExitEase(v.Compositor) : Anim.PopupEase(v.Compositor));
        move.Duration = TimeSpan.FromMilliseconds(duration);
        v.StartAnimation("Translation", move);
    }

    private async void Reveal(Vector2 bounds, Vector2 anchor)
    {
        _anchor = anchor;
        int generation = _generation;
        var v = Anim.V(_box);
        var body = Anim.V(_items);
        v.StopAnimation("Scale");
        v.StopAnimation("Opacity");
        body.StopAnimation("Opacity");
        v.Scale = Vector3.One;
        v.Clip = null;
        v.CenterPoint = new Vector3(Vector2.Clamp(anchor, Vector2.Zero, bounds), 0);
        v.Opacity = body.Opacity = Anim.Enabled ? 0 : 1;
        _items.IsHitTestVisible = !Anim.Enabled;
        Anim.SetTranslation(_box, Vector3.Zero);
        if (!Anim.Enabled) return;
        const int duration = 320;
        _travel = Travel(bounds, anchor);
        Anim.SetTranslation(_box, new Vector3(_travel, 0));
        MoveMenu(Vector2.Zero, duration);
        Anim.RevealPill(v, bounds, anchor, 2 * (float)Theme.RadiusCard, duration);
        Anim.PopupFade(v, 1, 80);
        Anim.PopupFade(body, 1, 180, 65);
        await Task.Delay(110);
        if (generation != _generation || _closing) return;
        _items.IsHitTestVisible = true;
        await Task.Delay(duration - 110);
        if (generation != _generation || _closing) return;
        v.Clip = null;
        _shadow!.Visibility = Visibility.Visible;
    }

    /// <summary>메뉴가 창보다 길면 안쪽을 스크롤 (pear: max-height calc(100vh - 160px))</summary>
    private void WrapScroll(double h)
    {
        if (_box.Child is ScrollViewer existing) { existing.MaxHeight = h; return; }
        _box.Child = null;
        _box.Child = new ScrollViewer { Content = _items, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = h };
    }

    public async void Close()
    {
        if (_layer == null || _closing || !Open.Contains(this)) return;
        _closing = true;
        int generation = _generation;
        Open.Remove(this);
        if (_dismiss != null) _layer.Children.Remove(_dismiss);
        _box.IsHitTestVisible = false;
        if (Anim.Enabled)
        {
            var v = Anim.V(_box);
            bool fullyOpen = v.Clip == null;
            int duration = fullyOpen ? 210 : 95;
            if (_shadow != null) _shadow.Visibility = Visibility.Collapsed;
            if (fullyOpen && _box.ActualWidth > 0 && _box.ActualHeight > 0)
            {
                var bounds = new Vector2((float)_box.ActualWidth, (float)_box.ActualHeight);
                MoveMenu(_travel, duration);
                Anim.RevealPill(v, bounds, _anchor, 2 * (float)Theme.RadiusCard, duration, closing: true);
                Anim.PopupFade(Anim.V(_items), 0, 80);
            }
            Anim.PopupFade(v, 0, 85, duration - 85);
            await Task.Delay(duration);
            if (generation != _generation) return;
        }
        _layer.Children.Remove(_box);
        if (_shadow != null) _layer.Children.Remove(_shadow);
        if (Open.Count == 0) _layer.Visibility = Visibility.Collapsed;
    }
}
