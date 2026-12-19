using Windows.UI.Text;

namespace OneMusic.UI;

/// <summary>재생 바 글자는 일반 목록과 같은 XAML TextBlock으로 그리고, 넘칠 때만 이동한다.</summary>
public sealed class Marquee : Grid
{
    internal FrameClock Clock { get; init; } = RenderLoop.Main;
    private const double Speed = 38, Edge = 22;
    private const double HoldStart = 2200, HoldEnd = 1400, Fade = 280;
    private readonly TextBlock _label;
    private readonly TranslateTransform _move = new();
    private readonly RectangleGeometry _clip = new();
    private readonly Canvas _viewport = new();
    private SpriteVisual? _strip;
    private CompositionVisualSurface? _surface;
    private CompositionColorGradientStop _left = null!, _leftSolid = null!, _rightSolid = null!, _right = null!;
    private double _lastX = -1, _lastAlpha = -1;
    private long _start, _lastFrame;
    private bool _running;
    private bool _active = true;
    internal void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        if (active) Restart(); else Stop();
    }

    public Marquee(double size, FontWeight weight, Color color)
    {
        _label = Theme.Text("가A", size, weight, color);
        _label.TextTrimming = TextTrimming.None;
        _label.RenderTransform = _move;
        _label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Height = Math.Ceiling(_label.DesiredSize.Height);
        _label.Text = "";
        // Canvas는 폭을 제한하지 않아 긴 제목도 생략되지 않는다. 클립은 표시 영역에만 둔다.
        _viewport.Clip = _clip;
        _viewport.Children.Add(_label);
        Children.Add(_viewport);
        Background = new SolidColorBrush(Colors.Transparent);
        _label.SizeChanged += (_, _) => Restart();
        _viewport.SizeChanged += (_, _) => Restart();
        Loaded += (_, _) => Restart();
        Unloaded += (_, _) => Stop();
    }

    public string Text
    {
        get => _label.Text;
        set
        {
            value ??= "";
            if (_label.Text == value) return;
            _label.Text = value;
            Restart();
        }
    }

    private double Over => _label.ActualWidth - _viewport.ActualWidth;

    // 글꼴이 바뀌는 구간마다 그라데이션이 반복되지 않도록 단색 글자 바깥에 마스크를 한 번만 씌운다.
    private void PrepareStrip()
    {
        var source = Anim.V(_viewport);
        if (_strip == null)
        {
            var c = source.Compositor;
            _surface = c.CreateVisualSurface();
            _surface.SourceVisual = source;
            var image = c.CreateSurfaceBrush(_surface);
            image.Stretch = CompositionStretch.Fill;
            var mask = c.CreateLinearGradientBrush();
            mask.StartPoint = Vector2.Zero;
            mask.EndPoint = Vector2.UnitX;
            mask.ColorStops.Add(_left = c.CreateColorGradientStop(0, Colors.Black));
            mask.ColorStops.Add(_leftSolid = c.CreateColorGradientStop(0.1f, Colors.Black));
            mask.ColorStops.Add(_rightSolid = c.CreateColorGradientStop(0.9f, Colors.Black));
            mask.ColorStops.Add(_right = c.CreateColorGradientStop(1, Colors.Black));
            var brush = c.CreateMaskBrush();
            brush.Source = image;
            brush.Mask = mask;
            _strip = c.CreateSpriteVisual();
            _strip.Brush = brush;
            ElementCompositionPreview.SetElementChildVisual(this, _strip);
        }
        _surface!.SourceSize = _strip.Size = new Vector2((float)_viewport.ActualWidth, (float)_viewport.ActualHeight);
        _strip.IsVisible = true;
        source.Opacity = 0;
    }

    private void Restart()
    {
        Stop();
        ToolTipService.SetToolTip(this, Over > 0 ? Text : null);
        _clip.Rect = new Rect(0, 0, _viewport.ActualWidth, _viewport.ActualHeight);
        _move.X = 0;
        _lastX = _lastAlpha = -1;
        if (!_active || !IsLoaded || _viewport.ActualWidth <= 0 || _viewport.ActualHeight <= 0 || Over <= 0 || Text.Length == 0)
        {
            if (_strip != null)
            {
                _strip.IsVisible = false;
                Anim.V(_viewport).Opacity = 1;
            }
            return;
        }
        PrepareStrip();
        _start = Anim.Now;
        _running = true;
        Draw(0, 1);
        if (Anim.Enabled) Clock.Rendering += OnFrame;
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        Clock.Rendering -= OnFrame;
    }

    private void Draw(double x, double alpha)
    {
        var width = _viewport.ActualWidth;
        if (width <= 0 || _strip == null) return;
        var dpi = XamlRoot?.RasterizationScale ?? 1;
        x = x >= Over ? Over : Math.Clamp(Math.Round(x * dpi) / dpi, 0, Math.Max(0, Over));
        if (_lastAlpha != alpha)
        {
            _strip.Opacity = (float)Math.Clamp(alpha, 0, 1);
            _lastAlpha = alpha;
        }
        if (_lastX == x) return;
        _lastX = x;
        _move.X = -x;
        double edge = Math.Min(Edge / width, 0.45);
        _left.Color = x > 0 ? Colors.Transparent : Colors.Black;
        _right.Color = x < Over ? Colors.Transparent : Colors.Black;
        _leftSolid.Offset = (float)Math.Max(0.0001, edge * Math.Clamp(x / 8, 0, 1));
        _rightSolid.Offset = 1 - (float)Math.Max(0.0001, edge * Math.Clamp((Over - x) / 8, 0, 1));
    }

    private void OnFrame(object? sender, object args)
    {
        var now = Anim.Now;
        if (!_running || now == _lastFrame) return;
        _lastFrame = now;
        double over = Over;
        if (over <= 0 || _viewport.ActualWidth <= 0) { Restart(); return; }
        var move = Math.Max(900, over / Speed * 1000);
        var end = HoldStart + move + HoldEnd;
        var t = (now - _start) % (end + Fade * 2);
        if (t < HoldStart) Draw(0, 1);
        else if (t < HoldStart + move) Draw(over * Tween.Bezier(0.45, 0, 0.55, 1, (t - HoldStart) / move), 1);
        else if (t < end) Draw(over, 1);
        else if (t < end + Fade) Draw(over, 1 - (t - end) / Fade);
        else Draw(0, (t - end - Fade) / Fade);
    }
}
