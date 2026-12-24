using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>
/// LoadedImageSurface 를 다 불러올 때까지 붙잡아 둔다.
/// 지역 변수로만 들고 있으면 불러오는 사이에 GC 가 래퍼를 거둬 가고, 그러면 안쪽 그림도 함께 풀려 LoadCompleted 가 영영 오지 않는다
/// → 곡이 바뀌어도 아트가 그대로 남았다 (곡이 바뀔 땐 오디오 · 응답 바이트가 한꺼번에 생겨 GC 가 마침 그때 잘 돈다)
/// </summary>
internal static class ArtLoader
{
    private static readonly HashSet<LoadedImageSurface> Pending = new();

    public static void Start(byte[] bytes, Size size, Action<LoadedImageSurface, LoadedImageSourceLoadStatus> done)
    {
        var surface = LoadedImageSurface.StartLoadFromStream(new MemoryStream(bytes).AsRandomAccessStream(), size);
        Pending.Add(surface);
        surface.LoadCompleted += (s, e) =>
        {
            Pending.Remove(s);
            done(s, e.Status);
        };
    }
}

/// <summary>
/// 이전 그림과 새 그림을 먼저 합친 후 하나의 고정된 모서리 마스크를 씌운다.
/// </summary>
public sealed class ArtView : Grid
{
    internal FrameClock Clock { get; init; } = RenderLoop.Main;
    private readonly float _radius;
    private readonly int _decode;
    private SpriteVisual? _top;
    private CompositionMaskBrush? _rounded;
    private CompositionSurfaceBrush? _shown, _previous;
    private LoadedImageSurface? _shownSurface, _previousSurface;
    private CompositionEffectBrush? _transition;
    private static CompositionEffectFactory? _blend;
    internal bool PreserveAspect { get; init; }
    internal event Action<double>? AspectChanged;
    private string? _pendingUrl;
    private int _gen;
    /// <summary>지금 아트를 읽은 픽셀 크기 — 칸이 이보다 커지면(창 키우기) 더 크게 다시 읽는다</summary>
    private double _loadedPx;
    private DispatcherQueueTimer? _regrow;
    private XamlRoot? _display;
    private double _scale;
    private string? _loading, _displayed;
    private int _transitionId;
    private long _nextBlend;
    private CompositionEffectBrush? _idleBlend;

    /// <summary>개발용: 마지막으로 바꾸라 한 차례 · 실제로 드러낸 차례 (같으면 아트가 따라왔다)</summary>
    internal int RequestedGen => _gen;
    internal int ShownGen { get; private set; }

    public ArtView(float radius, int decodeSize)
    {
        _radius = radius;
        _decode = decodeSize;
        Background = Empty;
        CornerRadius = new CornerRadius(radius);
        Loaded += (_, _) =>
        {
            Init();
            _display = XamlRoot;
            if (_display != null) _display.Changed += DisplayChanged;
            Resize();
            if (_pendingUrl != null) Show(_pendingUrl);
        };
        Unloaded += (_, _) =>
        {
            if (_display != null) _display.Changed -= DisplayChanged;
            _display = null;
            _regrow?.Stop();
            Settle();
        };
        SizeChanged += (_, _) => Resize();
    }

    private Compositor C => Anim.V(this).Compositor;

    private void Init()
    {
        if (_top != null) return;
        _top = C.CreateSpriteVisual();
        _rounded = C.CreateMaskBrush();
        ElementCompositionPreview.SetElementChildVisual(this, _top);
    }

    private void DisplayChanged(XamlRoot root, XamlRootChangedEventArgs args)
    {
        if (_scale != root.RasterizationScale) Resize();
    }

    private void Resize()
    {
        if (_top == null || _rounded == null) return;
        var size = new Vector2((float)ActualWidth, (float)ActualHeight);
        if (size.X < 1 || size.Y < 1) return;
        double scale = XamlRoot?.RasterizationScale ?? 1;
        if (_top.Size == size && _scale == scale) return;
        _scale = scale;
        _top.Size = size;
        if (_radius > 0)
        {
            var old = _rounded.Mask;
            _rounded.Mask = RoundMask.Create(C, _radius, size, scale);
            old?.Dispose();
        }
        if (_pendingUrl != null && _loadedPx > 0 && Px() > _loadedPx * 1.15) Regrow();
    }

    private double Px() => ActualWidth > 0 ? ActualWidth * (XamlRoot?.RasterizationScale ?? 1) : _decode;

    private void Regrow()
    {
        if (_regrow == null)
        {
            _regrow = DispatcherQueue.CreateTimer();
            _regrow.IsRepeating = false;
            _regrow.Interval = TimeSpan.FromMilliseconds(300);
            _regrow.Tick += (_, _) =>
            {
                if (IsLoaded && _pendingUrl != null && Px() > _loadedPx * 1.15) Show(_pendingUrl);
            };
        }
        _regrow.Stop();
        _regrow.Start();
    }

    /// <summary>새 아트로 바꾼다 (주소가 같으면 그대로)</summary>
    private int _direction;
    public void Show(string? url, int direction = 0)
    {
        if (url != _pendingUrl) _direction = direction;
        _pendingUrl = url;
        if (_top == null) return;
        if (url != null && _loading == url) return;
        _regrow?.Stop();
        var gen = ++_gen;
        _loading = null;
        if (url != null && _displayed == url && _shown != null && Px() <= _loadedPx * 1.15)
        {
            ShownGen = gen;
            return;
        }
        var (u, fallback) = Theme.ImageUrl(url, Math.Max(_decode, (int)Px()), PreserveAspect);
        // 아트가 없는 곡이면 이전 곡 아트를 남겨 두지 않는다
        if (u == null) { Clear(); return; }
        _loading = url;
        Load(u, fallback, gen);
    }

    private async void Load(string url, string? fallback, int gen)
    {
        // 바이트는 캐시에서 (다음 곡 아트는 미리 받아 둔다 → 곡이 바뀌면 바로)
        byte[] bytes;
        try
        {
            await Clock.Visible;
            if (gen != _gen) return;
            bytes = await ImageCache.Get(url);
            if (gen != _gen) return;
            // Fetch immediately, but coalesce rapid skips before decoding or changing aspect.
            long delay = _nextBlend - Anim.Now;
            if (_transition != null && delay > 0 && OnScreen()) await Task.Delay((int)delay);
            await Clock.Visible;
        }
        catch (Exception e)
        {
            if (gen != _gen) return;
            if (fallback != null && fallback != url) Load(fallback, null, gen);
            else Failed(gen, e.Message);
            return;
        }
        if (gen != _gen) return;
        // 화면에 그려질 실제 픽셀 크기로 읽는다 — 2배로 읽어 GPU 가 4:1 로 줄이면(재생 바 52px) 테두리 · 글씨가 계단져 깨졌다.
        // 가로는 16/9 만큼 여유를 줘서 16:9 그림도 높이에 맞춰 꽉 채운다 (LoadedImageSurface 는 비율을 지켜 이 안에 맞춘다)
        var px = PreserveAspect ? Math.Max(_decode, Px()) : Px();
        var want = new Size(Math.Ceiling(px * 16 / 9), Math.Ceiling(px));
        try
        {
            ArtLoader.Start(bytes, want, (s, status) =>
            {
                if (gen != _gen) { s.Dispose(); return; }
                if (status != LoadedImageSourceLoadStatus.Success)
                {
                    s.Dispose();
                    if (fallback != null && fallback != url) Load(fallback, null, gen);
                    else Failed(gen, status.ToString());
                    return;
                }
                _loading = null;
                _loadedPx = px;
                bool refresh = _displayed == _pendingUrl;
                _displayed = _pendingUrl;
                ShownGen = gen;
                var natural = s.NaturalSize;
                if (natural.Width > 0 && natural.Height > 0)
                    AspectChanged?.Invoke(natural.Width / natural.Height);
                Reveal(s);
                if (refresh) Settle();
                if (Px() > px * 1.15) Regrow();
            });
        }
        catch (Exception e) { Failed(gen, e.Message); }
    }

    private void Failed(int gen, string reason)
    {
        if (gen != _gen) return;
        _loading = null;
        if (_displayed != _pendingUrl) Clear();
        Log.Warn($"아트 불러오기 실패: {reason}");
    }

    private static readonly Brush Empty = Theme.B(Color.FromArgb(20, 255, 255, 255));

    private void Clear()
    {
        _displayed = null;
        _loadedPx = 0;
        AspectChanged?.Invoke(1);
        if (_top == null || _rounded == null) return;
        Settle();
        _top.Brush = null;
        _rounded.Source = null;
        _idleBlend?.Dispose();
        _idleBlend = null;
        _shown?.Dispose();
        Drop(_shownSurface);
        _shown = null;
        _shownSurface = null;
        Background = Empty;
        CornerRadius = new CornerRadius(_radius);
    }

    private void Reveal(LoadedImageSurface surface)
    {
        if (_top == null || _rounded == null) { surface.Dispose(); return; }
        Settle();
        var c = C;
        var brush = c.CreateSurfaceBrush(surface);
        brush.Stretch = PreserveAspect ? CompositionStretch.Uniform : CompositionStretch.UniformToFill;
        brush.HorizontalAlignmentRatio = brush.VerticalAlignmentRatio = 0.5f;
        _previous = _shown;
        _previousSurface = _shownSurface;
        _shown = brush;
        _shownSurface = surface;
        // XAML 자체의 모서리 자르기와 반투명 받침이 같은 경계를 다시 그리지 않게 한다.
        Background = Theme.B(Colors.Transparent);
        CornerRadius = new CornerRadius(0);
        _rounded.Source = brush;
        _top.Brush = _radius > 0 ? _rounded : brush;
        if (!Anim.Enabled || !OnScreen())
        {
            _idleBlend?.Dispose();
            _idleBlend = null;
            Settle();
            return;
        }
        if (_previous == null)
        {
            _top.Opacity = 0;
            Anim.PopupFade(_top, 1, 360);
            return;
        }
        try
        {
            _blend ??= c.CreateEffectFactory(new Microsoft.Graphics.Canvas.Effects.CompositeEffect
            {
                Mode = Microsoft.Graphics.Canvas.CanvasComposite.SourceOver,
                Sources =
                {
                    new CompositionEffectSourceParameter("oldArt"),
                    new Microsoft.Graphics.Canvas.Effects.OpacityEffect
                    {
                        Name = "Incoming", Opacity = 0,
                        Source = new CompositionEffectSourceParameter("newArt")
                    }
                }
            }, new[] { "Incoming.Opacity" });
            var fx = _transition = _idleBlend ?? _blend.CreateBrush();
            _idleBlend = null;
            fx.SetSourceParameter("oldArt", _previous);
            fx.SetSourceParameter("newArt", brush);
            _rounded.Source = fx;
            if (_radius <= 0) _top.Brush = fx;
            var ease = Anim.PopupEase(c);
            var fade = c.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1, ease);
            fade.Duration = TimeSpan.FromMilliseconds(470);
            _nextBlend = Anim.Now + 190;
            fx.StartAnimation("Incoming.Opacity", fade);
            // 모서리 마스크는 움직이지 않고 그림만 확대 여유 안에서 움직인다.
            var zoom = c.CreateVector2KeyFrameAnimation();
            zoom.InsertKeyFrame(0, new Vector2(1.08f));
            zoom.InsertKeyFrame(1, Vector2.One, ease);
            zoom.Duration = fade.Duration;
            brush.CenterPoint = _top.Size / 2;
            brush.StartAnimation("Scale", zoom);
            var shift = c.CreateVector2KeyFrameAnimation();
            shift.InsertKeyFrame(0, new Vector2(_top.Size.X * 0.035f * Math.Sign(_direction), 0));
            shift.InsertKeyFrame(1, Vector2.Zero, ease);
            shift.Duration = fade.Duration;
            brush.StartAnimation("Offset", shift);
            Finish(++_transitionId);
        }
        catch (Exception e)
        {
            _transition?.Dispose();
            _transition = null;
            Log.Warn($"아트 전환 효과 생략: {e.Message}");
            Settle();
        }
    }

    private async void Finish(int id)
    {
        await Task.Delay(490);
        if (id == _transitionId && _transition != null) Settle();
    }

    private LoadedImageSurface? _lent;

    /// <summary>url 이 지금 떠 있으면 그 그림을 빌려준다. 돌려받을(GiveBack) 때까지는 그림이 바뀌어도 치우지 않는다</summary>
    internal LoadedImageSurface? Lend(string? url)
    {
        GiveBack();
        return _lent = url != null && _displayed == url ? _shownSurface : null;
    }

    internal void GiveBack()
    {
        var lent = _lent;
        _lent = null;
        if (lent != _shownSurface && lent != _previousSurface) lent?.Dispose();
    }

    private void Drop(LoadedImageSurface? surface)
    {
        if (surface != _lent) surface?.Dispose();
    }

    public void Settle()
    {
        if (_top == null || _rounded == null || _shown == null) return;
        _top.StopAnimation("Opacity");
        _top.Opacity = 1;
        _shown.StopAnimation("Offset");
        _shown.StopAnimation("Scale");
        _shown.Offset = Vector2.Zero;
        _shown.Scale = Vector2.One;
        _rounded.Source = _shown;
        if (_radius <= 0) _top.Brush = _shown;
        if (_transition != null)
        {
            _transition.StopAnimation("Incoming.Opacity");
            _transition.SetSourceParameter("oldArt", _shown);
            _idleBlend = _transition;
            _transition = null;
        }
        _previous?.Dispose();
        _previous = null;
        Drop(_previousSurface);
        _previousSurface = null;
    }
    private bool OnScreen()
    {
        for (DependencyObject? e = this; e != null; e = VisualTreeHelper.GetParent(e))
            if (e is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }
}

/// <summary>
/// 앰비언트 모드 (pear ambient-mode) — 재생 화면 앨범아트 뒤로 아트가 크게 흐려진 빛이 번진다.
/// 곡이 바뀌면 새 빛이 천천히(0.9초) 피어나고 옛 빛은 사라진다. 아트를 작게(96px) 받아 크게 흐려서 가볍다
/// </summary>
public sealed class AmbientGlow : Grid
{
    private static CompositionEffectFactory? _factory;
    private SpriteVisual? _current;
    private LoadedImageSurface? _currentSurface;
    private ContainerVisual? _root;
    private string? _url, _requested;
    private int _gen;

    public AmbientGlow()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => { Init(); if (_url != null) Show(_url); };
        SizeChanged += (_, _) => Resize();
    }

    private void Init()
    {
        if (_root != null) return;
        var c = Anim.V(this).Compositor;
        _root = c.CreateContainerVisual();
        ElementCompositionPreview.SetElementChildVisual(this, _root);
        Resize();
    }

    /// <summary>
    /// 빛은 아트보다 사방으로 12% 더 크게. 가장자리는 둥근 그라데이션으로 0 까지 흐려서
    /// 재생 화면 칸 경계에 잘려도 네모난 모서리가 보이지 않게 한다
    /// </summary>
    private void Resize()
    {
        if (_root == null) return;
        var w = (float)ActualWidth;
        var h = (float)ActualHeight;
        _root.Size = new Vector2(w * 1.24f, h * 1.24f);
        _root.Offset = new Vector3(-w * 0.12f, -h * 0.12f, 0);
        foreach (var v in _root.Children.OfType<SpriteVisual>()) v.Size = _root.Size;
    }

    public void Show(string? url)
    {
        _url = url;
        if (_root == null || !Anim.Enabled) return;
        if (_requested == url) return;
        _requested = url;
        var gen = ++_gen;
        var (u, fallback) = Theme.ImageUrl(url, 48);
        if (u == null) { FadeOut(); return; }
        Load(u, fallback, gen);
    }

    private async void Load(string url, string? fallback, int gen)
    {
        byte[] bytes;
        try
        {
            await RenderLoop.Main.Visible;
            if (gen != _gen) return;
            bytes = await ImageCache.Get(url);
            await RenderLoop.Main.Visible;
        }
        catch
        {
            if (gen != _gen) return;
            if (fallback != null) Load(fallback, null, gen);
            else { _requested = null; FadeOut(); }
            return;
        }
        if (gen != _gen || _root == null) return;
        try { ArtLoader.Start(bytes, new Size(96, 96), Done); }
        catch { _requested = null; FadeOut(); }

        void Done(LoadedImageSurface s, LoadedImageSourceLoadStatus status)
        {
            if (gen != _gen || _root == null) { s.Dispose(); return; }
            if (status != LoadedImageSourceLoadStatus.Success)
            {
                s.Dispose();
                if (fallback != null) Load(fallback, null, gen);
                else { _requested = null; FadeOut(); }
                return;
            }
            var c = _root.Compositor;
            _factory ??= c.CreateEffectFactory(new Microsoft.Graphics.Canvas.Effects.GaussianBlurEffect
            {
                BlurAmount = 60,
                BorderMode = Microsoft.Graphics.Canvas.Effects.EffectBorderMode.Soft,
                Optimization = Microsoft.Graphics.Canvas.Effects.EffectOptimization.Speed,
                Source = new CompositionEffectSourceParameter("art"),
            });
            var art = c.CreateSurfaceBrush(s);
            art.Stretch = CompositionStretch.UniformToFill;
            var brush = _factory.CreateBrush();
            brush.SetSourceParameter("art", art);
            // 가운데는 진하고 바깥으로 갈수록 0 — 네모난 가장자리가 생기지 않는 둥근 빛
            var fade = c.CreateRadialGradientBrush();
            fade.EllipseCenter = new Vector2(0.5f, 0.5f);
            fade.EllipseRadius = new Vector2(0.5f, 0.5f);
            fade.ColorStops.Add(c.CreateColorGradientStop(0f, Colors.Black));
            fade.ColorStops.Add(c.CreateColorGradientStop(0.55f, Color.FromArgb(200, 0, 0, 0)));
            fade.ColorStops.Add(c.CreateColorGradientStop(1f, Color.FromArgb(0, 0, 0, 0)));
            var masked = c.CreateMaskBrush();
            masked.Source = brush;
            masked.Mask = fade;
            var sprite = c.CreateSpriteVisual();
            sprite.Brush = masked;
            sprite.Size = _root.Size;
            sprite.Opacity = 0;
            _root.Children.InsertAtTop(sprite);
            var a = c.CreateScalarKeyFrameAnimation();
            a.InsertKeyFrame(1f, 0.55f, Anim.Smooth(c));
            a.Duration = TimeSpan.FromMilliseconds(900);
            sprite.StartAnimation("Opacity", a);
            FadeOut();
            _current = sprite;
            _currentSurface = s;
        }
    }

    /// <summary>지금 빛을 서서히 끄고 치운다</summary>
    private async void FadeOut()
    {
        var old = _current;
        var oldSurface = _currentSurface;
        _current = null;
        _currentSurface = null;
        if (old == null || _root == null) return;
        var c = _root.Compositor;
        var a = c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1f, 0f, Anim.Smooth(c));
        a.Duration = TimeSpan.FromMilliseconds(900);
        old.StartAnimation("Opacity", a);
        await Task.Delay(950);
        _root?.Children.Remove(old);
        if (old.Brush is CompositionMaskBrush mb)
        {
            (mb.Source as CompositionEffectBrush)?.GetSourceParameter("art")?.Dispose();
            mb.Source?.Dispose();
            mb.Mask?.Dispose();
        }
        old.Brush?.Dispose();
        old.Dispose();
        oldSurface?.Dispose();
    }
}

/// <summary>
/// 창 전체 앨범아트 배경 — 앨범아트를 창 크기로 크게 늘려 아주 세게 흐린다 (앨범의 여러 색이 그대로 번져 보이게).
/// 글씨가 읽히게 어둡게 깔고, 곡이 바뀌면 서서히 바뀐다
/// </summary>
public sealed class ArtBackdrop : Grid
{
    private static CompositionEffectFactory? _factory;
    private ContainerVisual? _root;
    private SpriteVisual? _current;
    private LoadedImageSurface? _currentSurface;
    private string? _url, _requested;
    private int _gen;
    public float Strength { get; set; } = 0.75f;

    public ArtBackdrop()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => { Init(); if (_url != null) Show(_url); };
        SizeChanged += (_, _) => Resize();
    }

    private void Init()
    {
        if (_root != null) return;
        _root = Anim.V(this).Compositor.CreateContainerVisual();
        ElementCompositionPreview.SetElementChildVisual(this, _root);
        Resize();
    }

    private void Resize()
    {
        if (_root == null) return;
        _root.Size = new Vector2((float)ActualWidth, (float)ActualHeight);
        foreach (var v in _root.Children.OfType<SpriteVisual>()) v.Size = _root.Size;
    }

    public void Show(string? url)
    {
        _url = url;
        if (_root == null) return;
        if (_requested == url) return;
        _requested = url;
        var gen = ++_gen;
        var (u, fallback) = Theme.ImageUrl(url, 64);
        if (u == null) { FadeOut(); return; }
        Load(u, fallback, gen);
    }

    private async void Load(string url, string? fallback, int gen)
    {
        byte[] bytes;
        try
        {
            await RenderLoop.Main.Visible;
            if (gen != _gen) return;
            bytes = await ImageCache.Get(url);
            await RenderLoop.Main.Visible;
        }
        catch
        {
            if (gen != _gen) return;
            if (fallback != null) Load(fallback, null, gen);
            else { _requested = null; FadeOut(); }
            return;
        }
        if (gen != _gen || _root == null) return;
        try { ArtLoader.Start(bytes, new Size(64, 64), Done); }
        catch { _requested = null; FadeOut(); }

        void Done(LoadedImageSurface s, LoadedImageSourceLoadStatus status)
        {
            if (gen != _gen || _root == null) { s.Dispose(); return; }
            if (status != LoadedImageSourceLoadStatus.Success)
            {
                s.Dispose();
                if (fallback != null) Load(fallback, null, gen);
                else { _requested = null; FadeOut(); }
                return;
            }
            var c = _root.Compositor;
            // 흐림 → 채도 살짝 올림 (흐리면 색이 탁해져서)
            _factory ??= c.CreateEffectFactory(new Microsoft.Graphics.Canvas.Effects.SaturationEffect
            {
                Saturation = 1.35f,
                Source = new Microsoft.Graphics.Canvas.Effects.GaussianBlurEffect
                {
                    BlurAmount = 90,
                    BorderMode = Microsoft.Graphics.Canvas.Effects.EffectBorderMode.Hard,
                    Optimization = Microsoft.Graphics.Canvas.Effects.EffectOptimization.Speed,
                    Source = new CompositionEffectSourceParameter("art"),
                },
            });
            var art = c.CreateSurfaceBrush(s);
            art.Stretch = CompositionStretch.UniformToFill;
            var brush = _factory.CreateBrush();
            brush.SetSourceParameter("art", art);
            var sprite = c.CreateSpriteVisual();
            sprite.Brush = brush;
            sprite.Size = _root.Size;
            sprite.Opacity = 0;
            _root.Children.InsertAtTop(sprite);
            var a = c.CreateScalarKeyFrameAnimation();
            a.InsertKeyFrame(1f, Strength, Anim.Smooth(c));
            a.Duration = TimeSpan.FromMilliseconds(1100);
            sprite.StartAnimation("Opacity", a);
            FadeOut();
            _current = sprite;
            _currentSurface = s;
        }
    }

    private async void FadeOut()
    {
        var old = _current;
        var oldSurface = _currentSurface;
        _current = null;
        _currentSurface = null;
        if (old == null || _root == null) return;
        var c = _root.Compositor;
        var a = c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1f, 0f, Anim.Smooth(c));
        a.Duration = TimeSpan.FromMilliseconds(1100);
        old.StartAnimation("Opacity", a);
        await Task.Delay(1150);
        _root?.Children.Remove(old);
        (old.Brush as CompositionEffectBrush)?.GetSourceParameter("art")?.Dispose();
        old.Brush?.Dispose();
        old.Dispose();
        oldSurface?.Dispose();
    }
}
