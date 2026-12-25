using Windows.UI.Text;

namespace OneMusic.UI;

/// <summary>재생 바 글자는 일반 목록과 같은 XAML TextBlock으로 그리고, 넘칠 때만 이동한다.
/// 이동은 컴포지션(GPU)에서 모니터 주사율 그대로 — 예전엔 화면 스레드가 1픽셀씩 옮겨서 1초에 38번만 움직였고, 스레드가 바쁘면 멈칫했다</summary>
public sealed class Marquee : Grid
{
    internal FrameClock Clock { get; init; } = RenderLoop.Main;
    private const double Speed = 38, Edge = 22;
    private const double HoldStart = 2200, HoldEnd = 1400, Fade = 280;
    private readonly TextBlock _label;
    private readonly RectangleGeometry _clip = new();
    private readonly Canvas _viewport = new();
    private SpriteVisual? _strip;
    private CompositionVisualSurface? _surface;
    private CompositionColorGradientStop _leftSolid = null!, _rightSolid = null!;
    /// <summary>X = 지금까지 왼쪽으로 옮긴 거리. 글자 위치와 양끝 흐림이 모두 이 값을 따라간다</summary>
    private CompositionPropertySet? _at;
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

    /// <summary>눈에 보이는 글자 폭 — 오른쪽 빈 곳은 뺀다</summary>
    internal double TextWidth => Math.Min(_label.ActualWidth, _viewport.ActualWidth);
    /// <summary>글자 위에서만 손 모양 커서</summary>
    internal void HandOnText() => Anim.Hand(_label);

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
            mask.ColorStops.Add(c.CreateColorGradientStop(0, Colors.Transparent));
            mask.ColorStops.Add(_leftSolid = c.CreateColorGradientStop(NoEdge, Colors.Black));
            mask.ColorStops.Add(_rightSolid = c.CreateColorGradientStop(1 - NoEdge, Colors.Black));
            mask.ColorStops.Add(c.CreateColorGradientStop(1, Colors.Transparent));
            var brush = c.CreateMaskBrush();
            brush.Source = image;
            brush.Mask = mask;
            _strip = c.CreateSpriteVisual();
            _strip.Brush = brush;
            ElementCompositionPreview.SetElementChildVisual(this, _strip);
            _at = c.CreatePropertySet();
            _at.InsertScalar("X", 0);
            ElementCompositionPreview.SetIsTranslationEnabled(_label, true);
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
        _running = true;
        Clock.Paused += OnPaused;
        Follow();
        Play();
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        Clock.Paused -= OnPaused;
        Rest();
        Anim.SetTranslation(_label, Vector3.Zero);
    }

    // 창이 숨거나 전체 화면 게임 중이면 멈추고, 돌아오면 처음부터
    private void OnPaused(bool paused)
    {
        if (paused) Rest(); else Play();
    }

    private void Rest()
    {
        if (_strip == null) return;
        _at!.StopAnimation("X");
        _at.InsertScalar("X", 0);
        _strip.StopAnimation("Opacity");
        _strip.Opacity = 1;
    }

    private const float NoEdge = 0.0001f;

    /// <summary>글자와 양끝 흐림을 _at.X 에 묶는다 (끝에 가까워질수록 그쪽 흐림이 걷힌다)</summary>
    private void Follow()
    {
        var c = _strip!.Compositor;
        ExpressionAnimation On(string text)
        {
            var e = c.CreateExpressionAnimation(text);
            e.SetReferenceParameter("at", _at);
            e.SetScalarParameter("edge", (float)Math.Min(Edge / _viewport.ActualWidth, 0.45));
            e.SetScalarParameter("over", (float)Over);
            e.SetScalarParameter("none", NoEdge);
            return e;
        }
        Anim.V(_label).StartAnimation("Translation", On("Vector3(-at.X, 0, 0)"));
        _leftSolid.StartAnimation("Offset", On("Max(none, edge * Clamp(at.X / 8, 0, 1))"));
        _rightSolid.StartAnimation("Offset", On("1 - Max(none, edge * Clamp((over - at.X) / 8, 0, 1))"));
    }

    /// <summary>한 바퀴: 처음에서 쉬고 → 끝까지 가고 → 쉬고 → 흐려졌다가 처음에서 다시 나타난다 (ms)</summary>
    internal static (double Go, double Arrive, double Leave, double Back, double Total) Cycle(double over)
    {
        var arrive = HoldStart + Math.Max(900, over / Speed * 1000);
        var leave = arrive + HoldEnd;
        return (HoldStart, arrive, leave, leave + Fade, leave + Fade * 2);
    }

    private void Play()
    {
        if (!_running || !Anim.Enabled || Clock.IsPaused || _strip == null) return;
        var c = _strip.Compositor;
        var over = (float)Over;
        var t = Cycle(over);
        float At(double ms) => (float)(ms / t.Total);
        var linear = c.CreateLinearEasingFunction();
        var x = c.CreateScalarKeyFrameAnimation();
        x.InsertKeyFrame(0, 0);
        x.InsertKeyFrame(At(t.Go), 0, linear);
        x.InsertKeyFrame(At(t.Arrive), over, c.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0), new Vector2(0.55f, 1)));
        x.InsertKeyFrame(At(t.Back), over, linear);
        x.InsertKeyFrame(At(t.Back + 1), 0, linear); // 안 보이는 순간에 처음으로
        x.InsertKeyFrame(1, 0, linear);
        var alpha = c.CreateScalarKeyFrameAnimation();
        alpha.InsertKeyFrame(0, 1);
        alpha.InsertKeyFrame(At(t.Leave), 1, linear);
        alpha.InsertKeyFrame(At(t.Back), 0, linear);
        alpha.InsertKeyFrame(At(t.Back + 1), 0, linear);
        alpha.InsertKeyFrame(1, 1, linear);
        x.Duration = alpha.Duration = TimeSpan.FromMilliseconds(t.Total);
        x.IterationBehavior = alpha.IterationBehavior = AnimationIterationBehavior.Forever;
        _at!.StartAnimation("X", x);
        _strip.StartAnimation("Opacity", alpha);
    }
}
