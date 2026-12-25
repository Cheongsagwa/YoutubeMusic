using Microsoft.Graphics.Canvas.Text;
using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>
/// 설명 말풍선 (pear tooltip.ts) — 윈도우 기본 툴팁 대신 테두리 없는 둥근 유리.
/// 450ms 머무르면 요소 아래(공간이 없으면 위)에 뜨고, 누르거나 휠을 굴리면 사라진다.
/// 나타날 때 4px 비켜 있던 자리에서 0.96 → 1 로 (opacity 220 smooth · transform 440 ease)
/// </summary>
public static class Tip
{
    private const int Delay = 450;
    private static bool _seeking;
    private static Vector2 _tipSize;
    private static Vector3 _target;
    private static string _seekText = "", _seekShape = "";
    private static bool _seekQueued;
    private static Grid? _layer;
    private static Border? _box;
    private static TextBlock? _text;
    private static FrameworkElement? _current;
    private static int _gen;

    public static void Attach(Grid root)
    {
        _text = Theme.Text("", 13, FontWeights.SemiBold, Theme.OnSurface);
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(_text, FontNumeralAlignment.Tabular);
        _text.TextAlignment = TextAlignment.Center;
        _box = new Border
        {
            Padding = new Thickness(12, 7, 12, 7),
            CornerRadius = new CornerRadius(12),
            Background = Theme.BarGlass(),
            Child = _text,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Shadow = new ThemeShadow(),
            Translation = new Vector3(0, 0, 20),
        };
        Anim.V(_box).Opacity = 0;
        _layer = new Grid { IsHitTestVisible = false };
        _layer.Children.Add(_box);
        root.Children.Add(_layer);
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Hide()), true);
        root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => Hide()), true);
        // 마우스가 창 밖으로 빠르게 나가면 요소의 PointerExited 가 안 올 때가 있어서 창 기준으로도 닫는다
        root.PointerExited += (_, _) => Hide();
        root.PointerCanceled += (_, _) => Hide();
    }

    /// <summary>ToolTipService.SetToolTip 대신</summary>
    public static void Set(FrameworkElement el, string text)
    {
        el.PointerEntered += (_, _) => Begin(el, text);
        el.PointerExited += (_, _) => { if (_current == el) Hide(); };
        el.Unloaded += (_, _) => { if (_current == el) Hide(); };
    }

    private static async void Begin(FrameworkElement el, string text)
    {
        Hide();
        _current = el;
        var g = ++_gen;
        await Task.Delay(Delay);
        if (g != _gen || _current != el || el.XamlRoot == null || _box == null || _text == null) return;
        Place(el, text);
    }

    private static void Place(FrameworkElement el, string text)
    {
        if (_box == null || _text == null || el.XamlRoot == null) return;
        _text.Width = double.NaN;
        _seekShape = "";
        _text.Text = text;
        // 상자 대신 글자만 재서 여백을 더한다 — 재생 화면이 열려 레이아웃이 다시 잡히는 중에는
        // 상자의 DesiredSize 가 창 높이만큼(939px) 엉뚱하게 나와서 툴팁이 창 맨 위로 튀었다
        _text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var w = _text.DesiredSize.Width + _box.Padding.Left + _box.Padding.Right;
        var h = _text.DesiredSize.Height + _box.Padding.Top + _box.Padding.Bottom;
        var win = el.XamlRoot.Size;
        var r = el.TransformToVisual(null).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        const double gap = 8;
        var top = r.Bottom + gap;
        var above = top + h > win.Height - 8;
        if (above)
        {
            // 플로팅 바 안의 버튼은 바 위쪽(파도 재생 바 위)으로 — 파도를 가리지 않게
            var anchorTop = r.Top;
            for (var p = VisualTreeHelper.GetParent(el); p != null; p = VisualTreeHelper.GetParent(p))
                if (p is FloatingBar bar)
                {
                    anchorTop = bar.TransformToVisual(null).TransformPoint(new Point(0, 0)).Y;
                    break;
                }
            top = anchorTop - h - gap;
        }
        var left = Math.Clamp(r.Left + r.Width / 2 - w / 2, 8, Math.Max(8, win.Width - w - 8));
        _box.Margin = new Thickness(Math.Round(left), Math.Round(top), 0, 0);
        var v = Anim.V(_box);
        v.CenterPoint = new Vector3((float)w / 2, (float)h / 2, 0);
        v.Scale = new Vector3(0.96f, 0.96f, 1);
        Anim.SetTranslation(_box, new Vector3(0, above ? 4 : -4, 0));
        Anim.Opacity(_box, 1, Anim.Fast);
        Anim.Translate(_box, Vector3.Zero);
        Anim.Scale(_box, 1f);
    }

    /// <summary>
    /// 지금 바로 그 자리 위에 띄운다 (재생 바 위 시간 미리보기) — 창 기준 x, 위쪽 y.
    /// 자리는 애니메이션 없이 마우스에 바로 붙인다: 움직일 때마다 짧은 애니메이션을 새로 걸면 빨리 움직이는 동안 출발만 되풀이해서 버벅였다.
    /// 글자는 한 프레임에 한 번만 바꾸고, 상자 폭은 자릿수가 달라질 때만 다시 잰다
    /// </summary>
    public static void ShowNow(string text, double x, double y)
    {
        if (_box == null || _text == null) return;
        _gen++;
        _current = null;
        var shape = string.Concat(text.Select(ch => char.IsDigit(ch) ? '0' : ch));
        if (_seekShape != shape)
        {
            _seekShape = shape;
            _text.Width = double.NaN;
            _text.Text = shape;
            _text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var width = Math.Ceiling(_text.DesiredSize.Width);
            _tipSize = new Vector2((float)(width + _box.Padding.Left + _box.Padding.Right),
                (float)(_text.DesiredSize.Height + _box.Padding.Top + _box.Padding.Bottom));
            _text.Width = width;
            _text.Text = _seekText = text;
        }
        else if (_seekText != text)
        {
            _seekText = text;
            if (!_seeking) _text.Text = text;
            else if (!_seekQueued)
            {
                _seekQueued = true;
                RenderLoop.Main.Rendering += SeekFrame;
            }
        }
        var win = _box.XamlRoot?.Size ?? new Size(4000, 4000);
        var to = new Vector3((float)Math.Clamp(x - _tipSize.X / 2, 8, Math.Max(8, win.Width - _tipSize.X - 8)),
            (float)Math.Max(8, y - _tipSize.Y - 10), 20);
        if (_seeking && _target == to) return;
        _target = to;
        if (_seeking)
        {
            Anim.V(_box).Properties.InsertVector3("Translation", to);
            return;
        }
        _seeking = true;
        _box.Margin = new Thickness(0);
        var v = Anim.V(_box);
        v.StopAnimation("Scale");
        v.Scale = Vector3.One;
        Anim.SetTranslation(_box, to);
        Anim.PopupFade(v, 1, Anim.D(95));
    }

    private static void SeekFrame(object? sender, object e)
    {
        RenderLoop.Main.Rendering -= SeekFrame;
        _seekQueued = false;
        // 그새 다른 툴팁이 떴으면 그 글자를 덮지 않는다
        if (_text != null && _seekShape.Length > 0) _text.Text = _seekText;
    }

    /// <summary>개발용: 툴팁을 즉시 띄우고 위치 진단</summary>
    public static async Task<string> Test(FrameworkElement el, string text)
    {
        if (_box == null || _layer == null) return "no box";
        _gen++;
        Place(el, text);
        await Task.Delay(400);
        var r = el.TransformToVisual(null).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        var b = _box.TransformToVisual(null).TransformPoint(new Point(0, 0));
        var l = _layer.TransformToVisual(null).TransformPoint(new Point(0, 0));
        return $"el={r} box margin={_box.Margin} actual=({b.X:0},{b.Y:0}) size={_box.ActualWidth:0}x{_box.ActualHeight:0} layer=({l.X:0},{l.Y:0}) {_layer.ActualWidth:0}x{_layer.ActualHeight:0} win={el.XamlRoot.Size} trans={_box.Translation}";
    }

    public static void Hide()
    {
        _seeking = false;
        _gen++;
        _current = null;
        if (_box != null && Anim.V(_box).Opacity > 0) Anim.Opacity(_box, 0, Anim.Fast);
    }
}

// Apply inertia only to discrete wheel ticks, preserving native precision gestures.
internal sealed class WheelMotion
{
    private readonly ScrollViewer _view;
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint action, uint param, out uint value, uint flags);
    private const uint GetWheelScrollLines = 0x0068;
    private bool _moving;
    private double _target;
    private int _direction;

    internal WheelMotion(ScrollViewer view)
    {
        _view = view;
        if (!Anim.Enabled || view.Content is not UIElement body) return;
        body.PointerWheelChanged += (_, e) =>
        {
            var p = e.GetCurrentPoint(view).Properties;
            int delta = p.MouseWheelDelta;
            // Leave precision input, horizontal gestures and modified wheel actions to Windows.
            if (p.IsHorizontalMouseWheel || delta == 0 || delta % 120 != 0 ||
                e.KeyModifiers != Windows.System.VirtualKeyModifiers.None)
            {
                Stop();
                return;
            }
            if (Scroll(delta)) e.Handled = true;
        };
        view.Unloaded += (_, _) => Stop();
        view.AddHandler(UIElement.PointerPressedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => Stop()), true);
    }

    internal void Stop()
    {
        Tween.Stop(this);
        _moving = false;
    }

    internal bool Scroll(int delta)
    {
        if (!Anim.Enabled || delta == 0 || _view.ScrollableHeight <= 0) return false;
        if (!SystemParametersInfo(GetWheelScrollLines, 0, out uint lines, 0) || lines == 0) return false;
        double step = Math.Min(_view.ViewportHeight, 32.0 * lines);
        double start = _view.VerticalOffset;
        double basis = _moving && _direction == Math.Sign(delta) ? _target : start;
        _target = Math.Clamp(basis - step * delta / 120.0, 0, _view.ScrollableHeight);
        if (Math.Abs(start - _target) < 0.5) { Stop(); return false; }
        _direction = Math.Sign(delta);
        _moving = true;
        Tween.Run(this, 340, t => 1 - Math.Pow(1 - t, 4), k =>
        {
            if (!_view.IsLoaded || _view.Visibility != Visibility.Visible) { Stop(); return; }
            double y = Math.Clamp(start + (_target - start) * k, 0, _view.ScrollableHeight);
            if (k >= 1 || Math.Abs(y - _view.VerticalOffset) >= 0.5)
                _view.ChangeView(null, y, null, true);
            if (k >= 1) _moving = false;
        });
        return true;
    }
}

/// <summary>스크롤 목록의 가장자리에만 그라데이션 마스크를 씌운다.</summary>
public static class EdgeMask
{
    internal static byte EdgeAlpha(double remaining, double band)
    {
        if (band <= 0 || remaining <= 0) return 255;
        double t = Math.Min(1, remaining / band);
        return (byte)Math.Round(255 * (1 - t * t * (3 - 2 * t)));
    }

    // 재생 패널은 중앙의 XAML을 그대로 표시하고 위아래 띠만 합성한다.
    /// <param name="head">위 흐림 띠</param>
    /// <param name="tail">아래 흐림 띠</param>
    public static Grid PanelViewport(ScrollViewer sv, float head = 44, float tail = 56)
    {
        var viewport = new Grid();
        var center = new Grid();
        var overlay = new Grid { IsHitTestVisible = false };
        center.Children.Add(sv);
        viewport.Children.Add(center);
        viewport.Children.Add(overlay);

        var source = Anim.V(sv);
        var c = source.Compositor;
        // InsetClip 은 잘린 띠의 클릭까지 막아서 (맨 위 칩 · 첫 줄 · 끝 줄이 안 눌렸다) 도형 클립을 쓴다. 보이는 모습은 같다
        var middle = c.CreateRectangleGeometry();
        Anim.V(center).Clip = c.CreateGeometricClip(middle);
        var edges = c.CreateContainerVisual();
        ElementCompositionPreview.SetElementChildVisual(overlay, edges);

        // 원본 스크롤 뷰는 자르지 않는다. 가운데 영역만 부모에서 클립한다.
        Action<float, float, float, byte> Strip(bool top)
        {
            var surface = c.CreateVisualSurface();
            surface.SourceVisual = source;
            var image = c.CreateSurfaceBrush(surface);
            image.Stretch = CompositionStretch.Fill;
            var mask = c.CreateLinearGradientBrush();
            mask.StartPoint = new Vector2(0, top ? 0 : 1);
            mask.EndPoint = new Vector2(0, top ? 1 : 0);
            var outer = c.CreateColorGradientStop(0, Colors.Black);
            mask.ColorStops.Add(outer);
            mask.ColorStops.Add(c.CreateColorGradientStop(1, Colors.Black));
            var brush = c.CreateMaskBrush();
            brush.Source = image;
            brush.Mask = mask;
            var sprite = c.CreateSpriteVisual();
            sprite.Brush = brush;
            edges.Children.InsertAtTop(sprite);
            byte? previous = null;
            return (width, y, height, alpha) =>
            {
                if (height <= 0 || width <= 0)
                {
                    sprite.IsVisible = false;
                    previous = null;
                    return;
                }
                sprite.IsVisible = true;
                var size = new Vector2(width, height);
                var offset = new Vector2(0, y);
                if (sprite.Size != size || surface.SourceOffset != offset)
                {
                    sprite.Offset = new Vector3(offset, 0);
                    surface.SourceOffset = offset;
                    surface.SourceSize = sprite.Size = size;
                }
                if (previous == alpha) return;
                outer.Color = Color.FromArgb(alpha, 0, 0, 0);
                previous = alpha;
            };
        }

        var upper = Strip(true);
        var lower = Strip(false);
        Vector4? last = null;
        void Sync()
        {
            var w = (float)sv.ActualWidth;
            var h = (float)sv.ActualHeight;
            var scale = (float)(sv.XamlRoot?.RasterizationScale ?? 1);
            var a = EdgeAlpha(sv.VerticalOffset, head);
            var b = EdgeAlpha(sv.ScrollableHeight - sv.VerticalOffset, tail);
            var state = new Vector4(w, h, scale, sv.ScrollableHeight <= 0 ? -1 : a * 256 + b);
            if (state == last) return;
            last = state;
            float Band(float dip) => sv.ScrollableHeight <= 0 || w <= 0 ? 0 :
                MathF.Floor(Math.Min(dip, h * 0.45f) * scale) / scale;
            var top = Band(head);
            var bottom = Band(tail);
            middle.Offset = new Vector2(0, top);
            middle.Size = new Vector2(w, Math.Max(0, h - top - bottom));
            upper(w, 0, top, a);
            lower(w, h - bottom, bottom, b);
        }

        sv.Loaded += (_, _) => Sync();
        sv.SizeChanged += (_, _) => Sync();
        sv.ViewChanged += (_, _) => Sync();
        sv.RegisterPropertyChangedCallback(ScrollViewer.ScrollableHeightProperty, (_, _) => Sync());
        return viewport;
    }

    /// <param name="start">위(가로면 왼쪽) 흐림 띠 — 0 이면 흐리지 않는다</param>
    /// <param name="end">아래(가로면 오른쪽) 흐림 띠</param>
    /// <param name="horizontal">가로 줄 — 왼쪽 · 오른쪽 끝을 흐린다</param>
    public static void Attach(ScrollViewer sv, double start = 44, double end = 56, bool horizontal = false)
    {
        Grid? host = null;
        SpriteVisual? sprite = null;
        CompositionVisualSurface? surface = null;
        CompositionLinearGradientBrush? mask = null;
        CompositionColorGradientStop? t0 = null, t1 = null, b0 = null, b1 = null;
        var lastSize = new Vector2(-1);
        int lastTop = -1, lastBottom = -1;

        void Stops()
        {
            if (mask == null || t0 == null || t1 == null || b0 == null || b1 == null) return;
            var h = (float)Math.Max(1, horizontal ? sv.ActualWidth : sv.ActualHeight);
            // 띠 자리는 고정, 끝 색(투명 ↔ 불투명)만 바꾼다
            var ft = start > 0 ? (float)Math.Min(start / h, 0.45) : 0f;
            var fb = end > 0 ? (float)Math.Min(end / h, 0.45) : 0f;
            t1.Offset = Math.Max(0.0001f, ft);
            b0.Offset = Math.Min(0.9999f, 1 - fb);
        }

        void Sync()
        {
            if (host == null || sprite == null || surface == null) return;
            var size = new Vector2((float)sv.ActualWidth, (float)sv.ActualHeight);
            var off = horizontal ? sv.HorizontalOffset : sv.VerticalOffset;
            var scrollable = horizontal ? sv.ScrollableWidth : sv.ScrollableHeight;
            if (size != lastSize)
            {
                sprite.Size = size;
                surface.SourceSize = size;
                lastSize = size;
                Stops();
            }
            byte top = EdgeAlpha(off, start);
            byte bottom = EdgeAlpha(scrollable - off, end);
            if (lastTop != top) t0!.Color = Color.FromArgb(top, 0, 0, 0);
            if (lastBottom != bottom) b1!.Color = Color.FromArgb(bottom, 0, 0, 0);
            lastTop = top;
            lastBottom = bottom;
        }

        void Init()
        {
            if (host != null || sv.Parent is not Panel parent) return;
            host = new Grid { IsHitTestVisible = false };
            host.HorizontalAlignment = sv.HorizontalAlignment;
            host.VerticalAlignment = sv.VerticalAlignment;
            host.Visibility = sv.Visibility;
            var idx = parent.Children.IndexOf(sv);
            if (parent is Grid)
            {
                // 격자 안: 같은 칸에 형제로 겹쳐 둔다
                Grid.SetRow(host, Grid.GetRow(sv));
                Grid.SetColumn(host, Grid.GetColumn(sv));
                Grid.SetRowSpan(host, Grid.GetRowSpan(sv));
                Grid.SetColumnSpan(host, Grid.GetColumnSpan(sv));
                host.Margin = sv.Margin;
                parent.Children.Insert(idx + 1, host);
            }
            else
            {
                // StackPanel 등: 형제를 끼우면 자리를 차지하니, 목록을 Grid 로 한 겹 감싸서 그 안에 겹친다
                var wrap = new Grid
                {
                    Margin = sv.Margin,
                    HorizontalAlignment = sv.HorizontalAlignment,
                    VerticalAlignment = sv.VerticalAlignment,
                };
                sv.Margin = new Thickness(0);
                parent.Children.RemoveAt(idx);
                wrap.Children.Add(sv);
                wrap.Children.Add(host);
                parent.Children.Insert(idx, wrap);
            }
            sv.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => host.Visibility = sv.Visibility);

            var svVisual = Anim.V(sv);
            var c = svVisual.Compositor;
            surface = c.CreateVisualSurface();
            surface.SourceVisual = svVisual;
            var src = c.CreateSurfaceBrush(surface);
            src.Stretch = CompositionStretch.None;
            src.HorizontalAlignmentRatio = 0;
            src.VerticalAlignmentRatio = 0;
            mask = c.CreateLinearGradientBrush();
            mask.StartPoint = new Vector2(0, 0);
            mask.EndPoint = horizontal ? new Vector2(1, 0) : new Vector2(0, 1);
            t0 = c.CreateColorGradientStop(0, Colors.Black);
            t1 = c.CreateColorGradientStop(0.0001f, Colors.Black);
            b0 = c.CreateColorGradientStop(0.9999f, Colors.Black);
            b1 = c.CreateColorGradientStop(1, Colors.Black);
            mask.ColorStops.Add(t0);
            mask.ColorStops.Add(t1);
            mask.ColorStops.Add(b0);
            mask.ColorStops.Add(b1);
            var masked = c.CreateMaskBrush();
            masked.Source = src;
            masked.Mask = mask;
            sprite = c.CreateSpriteVisual();
            sprite.Brush = masked;
            ElementCompositionPreview.SetElementChildVisual(host, sprite);
            // 원래 목록은 화면에서만 숨긴다 (XAML 쪽 Opacity 가 아니라서 클릭 · 휠은 그대로 받는다)
            svVisual.Opacity = 0;
            Sync();
        }

        sv.Loaded += (_, _) => { Init(); Sync(); };
        sv.SizeChanged += (_, _) => Sync();
        sv.ViewChanged += (_, _) => Sync();
        // 팝업 등 다른 요소의 레이아웃 변경은 목록 마스크와 무관하다.
        sv.RegisterPropertyChangedCallback(horizontal ? ScrollViewer.ScrollableWidthProperty :
            ScrollViewer.ScrollableHeightProperty, (_, _) => Sync());
    }
}

public static class ListFade
{
    public static void Attach(ScrollViewer sv, bool horizontal = false, double start = 44, double end = 56)
    {
        // 지난번에 흐리게 한 줄들 — 끝에서 벗어나면 다시 1 로
        var faded = new HashSet<FrameworkElement>();
        var touched = new HashSet<FrameworkElement>();
        (double Lo, double Hi) Span(FrameworkElement item)
        {
            var r = item.TransformToVisual(sv).TransformBounds(new Rect(0, 0, item.ActualWidth, item.ActualHeight));
            return horizontal ? (r.Left, r.Right) : (r.Top, r.Bottom);
        }
        void Update()
        {
            if (sv.Content is not FrameworkElement content) return;
            var size = horizontal ? sv.ViewportWidth : sv.ViewportHeight;
            var offset = horizontal ? sv.HorizontalOffset : sv.VerticalOffset;
            var scrollable = horizontal ? sv.ScrollableWidth : sv.ScrollableHeight;
            // 띠는 남은 거리만큼만 — 끝에 다가가면 흐림이 줄어들며 사라진다 (끝에서 뚝 끊기지 않게)
            var fadeStart = Math.Min(start, Math.Max(0, offset));
            var fadeEnd = Math.Min(end, Math.Max(0, scrollable - offset));
            if (fadeStart < 1) fadeStart = 0;
            if (fadeEnd < 1) fadeEnd = 0;
            var items = Items(content).ToList();
            touched.Clear();
            try
            {
                // 줄은 위에서 아래로 놓여 있으니 화면에 걸친 첫 줄을 반으로 나눠 찾고, 화면 끝까지만 본다 (수백 줄이어도 몇십 번)
                int lo = 0, hi = items.Count - 1;
                while (lo < hi)
                {
                    var midIdx = (lo + hi) / 2;
                    if (Span(items[midIdx]).Hi <= 0) lo = midIdx + 1;
                    else hi = midIdx;
                }
                for (var i = Math.Max(0, lo - 1); i < items.Count; i++)
                {
                    var item = items[i];
                    var (a0, a1) = Span(item);
                    if (a0 > size) break;
                    var mid = (a0 + a1) / 2;
                    double a = 1;
                    if (fadeStart > 0) a = Math.Min(a, Math.Clamp(mid / fadeStart, 0, 1));
                    if (fadeEnd > 0) a = Math.Min(a, Math.Clamp((size - mid) / fadeEnd, 0, 1));
                    // 0.15 밑으로는 안 내려서 끝에 걸친 줄도 무엇인지는 보이게
                    var op = a >= 1 ? 1 : 0.15 + 0.85 * a;
                    if (Math.Abs(item.Opacity - op) > 0.01) item.Opacity = op;
                    if (op < 1) touched.Add(item);
                }
            }
            catch { /* 아직 배치 전 */ }
            foreach (var old in faded)
                if (!touched.Contains(old) && old.Opacity < 1) old.Opacity = 1;
            (faded, touched) = (touched, faded);
            touched.Clear();
        }
        sv.ViewChanged += (_, _) => Update();
        sv.SizeChanged += (_, _) => Update();
        sv.Loaded += (_, _) => Update();
        sv.RegisterPropertyChangedCallback(horizontal ? ScrollViewer.ScrollableWidthProperty :
            ScrollViewer.ScrollableHeightProperty, (_, _) => Update());
    }

    /// <summary>세로 · 가로 StackPanel 은 안으로 들어가고, 나머지는 한 덩어리 줄로 본다</summary>
    private static IEnumerable<FrameworkElement> Items(FrameworkElement el)
    {
        if (el is StackPanel sp)
        {
            foreach (var c in sp.Children.OfType<FrameworkElement>())
                foreach (var x in Items(c)) yield return x;
        }
        else yield return el;
    }
}

/// <summary>Win2D 로 그릴 때 쓸 글꼴 — XAML 과 같은 순서(Pretendard → Segoe UI Variable → 맑은 고딕)로 설치된 첫 글꼴</summary>
public static class Win2DFont
{
    private static string? _family;

    public static string Family
    {
        get
        {
            if (_family != null) return _family;
            try
            {
                var installed = CanvasTextFormat.GetSystemFontFamilies().ToHashSet(StringComparer.OrdinalIgnoreCase);
                _family = new[] { "Pretendard Variable", "Pretendard", "Segoe UI Variable Text", "Malgun Gothic" }
                    .FirstOrDefault(installed.Contains) ?? "Segoe UI";
            }
            catch (Exception e)
            {
                Log.Warn($"글꼴 목록 실패: {e.Message}");
                _family = "Segoe UI";
            }
            return _family;
        }
    }
}

/// <summary>
/// 그림을 불러오는 동안 빛이 지나가는 임시 배경 (pear 65 oneui-shimmer) — 다 불러오면 빛은 사라지고 그림이 페이드인.
/// 빛 띠는 칸 폭의 두 배짜리 그라데이션이 150% → −50% 로 흘러간다 (1.6초 반복).
/// 흘러가는 값 하나(T)를 모든 칸이 같이 쓰므로 카드가 수백 개여도 애니메이션은 하나다
/// </summary>
public static class Shimmer
{
    private static CompositionPropertySet? _clock;
    private static CompositionLinearGradientBrush? _brush;

    /// <summary>img 를 빛 지나가는 칸과 겹쳐 담은 Grid 를 돌려준다 (그림이 열리거나 실패하면 빛은 지운다)</summary>
    public static Grid Wrap(Image img)
    {
        var g = new Grid();
        var (host, done) = Create(0);
        g.Children.Add(host);
        g.Children.Add(img);
        img.ImageOpened += (_, _) => done();
        img.ImageFailed += (_, _) => done();
        return g;
    }

    /// <summary>
    /// 빛이 지나가는 칸 하나와, 그림이 다 오면 부를 '끝' 동작. radius 를 주면 둥근 칸 안에서만 지나간다
    /// (빛은 아주 옅어서 둥근 자르기의 계단은 보이지 않는다)
    /// </summary>
    public static (Grid Host, Action Done) Create(double radius)
    {
        var host = new Grid { IsHitTestVisible = false };
        if (!Anim.Enabled) { host.Visibility = Visibility.Collapsed; return (host, () => { }); }
        SpriteVisual? sprite = null;
        void Done()
        {
            if (sprite == null) { host.Visibility = Visibility.Collapsed; return; }
            ElementCompositionPreview.SetElementChildVisual(host, null);
            sprite.Dispose();
            sprite = null;
            host.Visibility = Visibility.Collapsed;
        }
        host.Loaded += (_, _) =>
        {
            if (host.Visibility != Visibility.Visible || sprite != null) return;
            var hv = Anim.V(host);
            var c = hv.Compositor;
            Ensure(c);
            sprite = c.CreateSpriteVisual();
            sprite.Brush = _brush;
            // 칸 폭 두 배 (background-size 200%) · 위치는 −w × (1.5 − 2T)
            var size = c.CreateExpressionAnimation("Vector2(host.Size.X * 2, host.Size.Y)");
            size.SetReferenceParameter("host", hv);
            sprite.StartAnimation("Size", size);
            var offset = c.CreateExpressionAnimation("Vector3(-host.Size.X * (1.5 - 2 * clock.T), 0, 0)");
            offset.SetReferenceParameter("host", hv);
            offset.SetReferenceParameter("clock", _clock!);
            sprite.StartAnimation("Offset", offset);
            if (radius > 0)
            {
                var geo = c.CreateRoundedRectangleGeometry();
                geo.CornerRadius = new Vector2((float)radius);
                geo.Size = new Vector2((float)host.ActualWidth, (float)host.ActualHeight);
                host.SizeChanged += (_, _) => geo.Size = new Vector2((float)host.ActualWidth, (float)host.ActualHeight);
                hv.Clip = c.CreateGeometricClip(geo);
            }
            else hv.Clip = c.CreateInsetClip();
            ElementCompositionPreview.SetElementChildVisual(host, sprite);
        };
        host.Unloaded += (_, _) => Done();
        return (host, Done);
    }

    private static void Ensure(Compositor c)
    {
        if (_clock != null) return;
        _clock = c.CreatePropertySet();
        _clock.InsertScalar("T", 0);
        var run = c.CreateScalarKeyFrameAnimation();
        run.InsertKeyFrame(0f, 0f);
        run.InsertKeyFrame(1f, 1f, c.CreateLinearEasingFunction());
        run.Duration = TimeSpan.FromMilliseconds(1600);
        run.IterationBehavior = AnimationIterationBehavior.Forever;
        _clock.StartAnimation("T", run);
        // linear-gradient(100deg, transparent 30%, 흰 8% 50%, transparent 70%)
        _brush = c.CreateLinearGradientBrush();
        _brush.StartPoint = new Vector2(0, 0.4f);
        _brush.EndPoint = new Vector2(1, 0.6f);
        _brush.ColorStops.Add(c.CreateColorGradientStop(0.3f, Color.FromArgb(0, 255, 255, 255)));
        _brush.ColorStops.Add(c.CreateColorGradientStop(0.5f, Color.FromArgb(22, 255, 255, 255)));
        _brush.ColorStops.Add(c.CreateColorGradientStop(0.7f, Color.FromArgb(0, 255, 255, 255)));
    }
}

/// <summary>
/// 불러오는 동안 보여 주는 회색 자리 (스켈레톤) — 카드 아트가 아직 안 온 회색 칸과 같은 색으로,
/// 천천히 숨 쉬듯 밝아졌다 어두워진다. 내용이 오면 이 자리를 치우고 진짜 셸프가 나타난다
/// </summary>
public static class Skeleton
{
    private static readonly Color Fill = Color.FromArgb(20, 255, 255, 255);

    private static Border Box(double w, double h, double r) =>
        new() { Width = w, Height = h, CornerRadius = new CornerRadius(r), Background = Theme.B(Fill), HorizontalAlignment = HorizontalAlignment.Left };

    /// <summary>셸프 모양 (제목 줄 + 카드 줄) × rows</summary>
    public static FrameworkElement Shelves(double left, int rows = 3, double size = 164)
    {
        var root = new StackPanel { IsHitTestVisible = false };
        for (var r = 0; r < rows; r++)
        {
            var title = Box(r == 0 ? 260 : 200 + r * 30 % 90, 30, 9);
            title.Margin = new Thickness(left, r == 0 ? 24 : 40, 0, 16);
            root.Children.Add(title);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(left, 0, 0, 0) };
            for (var i = 0; i < 10; i++)
            {
                var card = new StackPanel { Spacing = 8 };
                card.Children.Add(Box(size, size, 18));
                card.Children.Add(Box(size * 0.82, 14, 6));
                card.Children.Add(Box(size * 0.52, 12, 6));
                row.Children.Add(card);
            }
            root.Children.Add(new Border { Child = row, HorizontalAlignment = HorizontalAlignment.Stretch });
        }
        Pulse(root);
        return root;
    }

    /// <summary>
    /// 앨범 · 재생목록 화면 모양 — DetailView.BuildTwoColumn 과 같은 치수(왼쪽 360 칸 · 간격 48 · 아트 264 · 버튼 40/64 ·
    /// 오른쪽 카드 최대 760 · 줄 68)라서 내용이 와도 자리가 움직이지 않는다
    /// </summary>
    public static FrameworkElement Detail(double left, double right, int rows = 10) => Detail(left, right, out _, rows);

    /// <param name="art">큰 그림 자리</param>
    /// <param name="wide">16:9 표지</param>
    /// <param name="name">이미 아는 이름 — 회색 막대 대신 놓는다</param>
    internal static FrameworkElement Detail(double left, double right, out Border art, int rows = 10, bool wide = false, TextBlock? name = null)
    {
        var root = new Grid { IsHitTestVisible = false, Margin = new Thickness(left, 8, right, 0), ColumnSpacing = 48 };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 760 });
        var head = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40, 0, 0) };
        art = Box(264, wide ? 148 : 264, Theme.RadiusArt); art.HorizontalAlignment = HorizontalAlignment.Center; art.Margin = new Thickness(0, 0, 0, 8);
        head.Children.Add(art);
        if (name != null) head.Children.Add(name);
        else
        {
            var title = Box(190, 34, 10); title.HorizontalAlignment = HorizontalAlignment.Center; title.Margin = new Thickness(0, 4, 0, 4);
            head.Children.Add(title);
        }
        foreach (var w in new[] { 150.0, 110 })
        {
            var sub = Box(w, 13, 6); sub.HorizontalAlignment = HorizontalAlignment.Center;
            head.Children.Add(sub);
        }
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var d in new[] { 40.0, 40, 40, 64, 40, 40 }) btns.Children.Add(new Border { Width = d, Height = d, CornerRadius = new CornerRadius(d / 2), Background = Theme.B(Fill), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(btns);
        root.Children.Add(head);
        var list = new StackPanel();
        var panel = new Border
        {
            CornerRadius = new CornerRadius(Theme.RadiusCard),
            Background = Theme.B(Color.FromArgb(20, 255, 255, 255)),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 24, 0, 0),
            Child = list,
            VerticalAlignment = VerticalAlignment.Top,
        };
        for (var i = 0; i < rows; i++)
        {
            list.Children.Add(Row(i, i < rows - 1));
        }
        Grid.SetColumn(panel, 1);
        root.Children.Add(panel);
        Pulse(root);
        return root;
    }

    /// <summary>곡 한 줄 자리 (TrackRow 와 같은 치수)</summary>
    private static Grid Row(int i, bool divider, double thumbW = 44, double thumbH = 44, double height = 68, double textScale = 1, bool time = true)
    {
        var row = new Grid { Height = height, Padding = new Thickness(8, 0, 8, 0) };
        var inner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Center };
        inner.Children.Add(Box(thumbW, thumbH, Theme.RadiusThumb));
        var t = new StackPanel { Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        t.Children.Add(Box((140 + i * 37 % 140) * textScale, 14, 6));
        t.Children.Add(Box((90 + i * 23 % 110) * textScale, 12, 5));
        inner.Children.Add(t);
        row.Children.Add(inner);
        if (time)
        {
            var len = Box(32, 12, 5); len.HorizontalAlignment = HorizontalAlignment.Right; len.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(len);
        }
        if (divider) row.Children.Add(new Border { Height = 1, Background = Theme.B(Theme.Divider), VerticalAlignment = VerticalAlignment.Bottom });
        return row;
    }

    /// <summary>곡 목록 (다음 트랙 · 검색 결과 · 이어 받는 목록)</summary>
    public static FrameworkElement Tracks(int rows)
    {
        var root = new StackPanel { IsHitTestVisible = false, Spacing = 2 };
        for (var i = 0; i < rows; i++) root.Children.Add(Row(i, i < rows - 1));
        Pulse(root);
        return root;
    }

    /// <summary>동영상 연결 창의 검색 결과 (16:9 그림)</summary>
    public static FrameworkElement Videos(int rows)
    {
        var root = new StackPanel { IsHitTestVisible = false, Spacing = 2 };
        for (var i = 0; i < rows; i++) root.Children.Add(Row(i, false, 96, 54, 70, time: false));
        Pulse(root);
        return root;
    }

    /// <summary>관련 항목 — 제목 + 곡 4줄 × 2칸</summary>
    public static FrameworkElement Related(int shelves = 2)
    {
        var root = new StackPanel { IsHitTestVisible = false };
        for (var s = 0; s < shelves; s++)
        {
            var title = Box(150 - s * 30, 22, 8);
            title.Margin = new Thickness(4, 20, 0, 12);
            root.Children.Add(title);
            var cols = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            for (var c = 0; c < 2; c++)
            {
                var col = new StackPanel { Width = 204, Spacing = 16 };
                for (var i = 0; i < 4; i++)
                {
                    var row = Row(c * 4 + i, false, 48, 48, 48, 0.5, time: false);
                    row.Padding = new Thickness(4, 0, 0, 0);
                    col.Children.Add(row);
                }
                cols.Children.Add(col);
            }
            root.Children.Add(new Border { Child = cols });
        }
        Pulse(root);
        return root;
    }

    /// <summary>댓글 (동그란 사진 + 이름 + 본문 두 줄). reply 는 답글 크기</summary>
    public static FrameworkElement Comments(int rows, bool reply = false)
    {
        double size = reply ? 28 : 40;
        var root = new StackPanel { IsHitTestVisible = false, Spacing = reply ? 18 : 32 };
        for (var i = 0; i < rows; i++)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            var face = Box(size, size, size / 2);
            face.VerticalAlignment = VerticalAlignment.Top;
            row.Children.Add(face);
            var text = new StackPanel { Spacing = 9, Margin = new Thickness(0, 3, 0, 0) };
            text.Children.Add(Box(100 + i * 31 % 60, 12, 5));
            text.Children.Add(Box(230 + i * 47 % 60, 14, 6));
            if (!reply) text.Children.Add(Box(120 + i * 53 % 100, 14, 6));
            row.Children.Add(text);
            root.Children.Add(row);
        }
        Pulse(root);
        return root;
    }

    /// <summary>가사 줄</summary>
    public static FrameworkElement Lyrics(double left)
    {
        var root = new StackPanel { IsHitTestVisible = false, Spacing = 32, Margin = new Thickness(left, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var w in new[] { 210.0, 290, 170, 250, 310, 190, 260 }) root.Children.Add(Box(w, 20, 8));
        Pulse(root);
        return root;
    }

    /// <summary>숨 쉬듯 1 ↔ 0.45 (1.1초) — GPU 쪽 투명도라 가볍다</summary>
    /// <summary>
    /// 스켈레톤을 치우되 같은 자리에 그림만 남겨 흐린다 — 새 내용이 떠오르는 동안 겹쳐서 빈 화면이 깜빡이지 않게.
    /// 그림은 host 위에 GPU 로만 얹어서 새 내용의 자리를 밀지 않는다. skel 을 안 주면 host 안의 스켈레톤을 찾는다
    /// </summary>
    internal static void Leave(Panel host, FrameworkElement? skel = null)
    {
        skel ??= host.Children.OfType<FrameworkElement>().FirstOrDefault(x => Equals(x.Tag, Mark));
        if (skel == null || !host.Children.Contains(skel)) return;
        try { if (Anim.Enabled && skel.IsLoaded && skel.ActualWidth > 0) Ghost(host, skel); }
        catch (Exception e) { Log.Warn($"스켈레톤 전환 실패: {e.Message}"); }
        host.Children.Remove(skel);
    }

    private const string Mark = "skeleton";

    private static void Ghost(Panel host, FrameworkElement skel)
    {
        var c = Anim.V(host).Compositor;
        var ghost = c.CreateShapeVisual();
        ghost.Size = new Vector2((float)Math.Max(host.ActualWidth, skel.ActualWidth), (float)(host.ActualHeight + skel.ActualHeight));
        void Walk(UIElement el)
        {
            if (el is Panel p) { foreach (var x in p.Children) Walk(x); return; }
            if (el is not Border b) return;
            if (b.Background is SolidColorBrush fill && b.ActualWidth > 0 && b.ActualHeight > 0)
            {
                var at = b.TransformToVisual(host).TransformPoint(new Point());
                if (at.X < ghost.Size.X)
                {
                    var box = c.CreateRoundedRectangleGeometry();
                    box.Size = new Vector2((float)b.ActualWidth, (float)b.ActualHeight);
                    box.CornerRadius = new Vector2((float)b.CornerRadius.TopLeft);
                    var shape = c.CreateSpriteShape(box);
                    shape.Offset = new Vector2((float)at.X, (float)at.Y);
                    shape.FillBrush = c.CreateColorBrush(fill.Color);
                    ghost.Shapes.Add(shape);
                }
            }
            if (b.Child != null) Walk(b.Child);
        }
        Walk(skel);
        ghost.Opacity = 0.75f;
        ElementCompositionPreview.SetElementChildVisual(host, ghost);
        var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
        Anim.PopupFade(ghost, 0, 260);
        batch.End();
        batch.Completed += (_, _) =>
        {
            // 그 사이 새 그림이 얹혔으면 그것은 두고 내 것만 치운다
            if (ElementCompositionPreview.GetElementChildVisual(host) == ghost) ElementCompositionPreview.SetElementChildVisual(host, null);
            ghost.Dispose();
        };
    }

    private static void Pulse(FrameworkElement el)
    {
        el.Tag = Mark;
        if (!Anim.Enabled) return;
        var v = Anim.V(el);
        var a = v.Compositor.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0f, 1f);
        a.InsertKeyFrame(0.5f, 0.45f, v.Compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(0.6f, 1f)));
        a.InsertKeyFrame(1f, 1f, v.Compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(0.6f, 1f)));
        a.Duration = TimeSpan.FromMilliseconds(2200);
        a.IterationBehavior = AnimationIterationBehavior.Forever;
        v.StartAnimation("Opacity", a);
    }
}
