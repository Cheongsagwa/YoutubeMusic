namespace OneMusic.UI;

/// <summary>
/// 화면 사이를 날아가는 앨범아트 한 장. 자리 · 크기 · 모서리를 모두 컴포지션(GPU)에서만 움직인다.
/// ⚠️ XAML Border 를 띄우고 CornerRadius 를 매 프레임 바꾸지 말 것 — 2.5.16.7 에서 날아가는 도중 창 전체의 그리기가 멈췄다
/// (화면 스레드는 쉬는데 새 프레임이 나오지 않아 로딩 화면이 그대로 남음)
/// </summary>
internal sealed class ArtSprite
{
    /// <summary>놓인 자리(이 층 기준)와 모서리 둥글기</summary>
    internal sealed record Pose(Rect At, double Radius)
    {
        /// <summary>날아가던 빠르기 (1ms 에 X · Y · 폭 · 높이 · 모서리) — 도중에 되돌려도 뚝 멈췄다 가지 않게</summary>
        internal double[]? Speed { get; init; }
        internal double[] Values => [At.X, At.Y, At.Width, At.Height, Radius];
    }

    // 감쇠비 0.86 — 끝에서 0.5% 쯤 넘쳤다 내려앉는다 (iOS 앱 열기처럼 살짝만).
    // 8 = 끝날 때 남은 흔들림이 0.06% 아래 — 더 작게 잡으면 넘친 채로 끝나 마지막에 몇 픽셀 튄다
    private const double Damping = 0.86, Omega = 8 / Damping;

    /// <summary>스프링을 탄 자리 (t 는 0~1). 출발할 때의 빠르기까지 이어받는다</summary>
    internal static Pose Along(Pose from, Pose to, double t, int ms)
    {
        if (t >= 1) return to;
        t = Math.Max(0, t);
        var wd = Omega * Math.Sqrt(1 - Damping * Damping);
        var fade = Math.Exp(-Damping * Omega * t);
        var rest = fade * (Math.Cos(wd * t) + Damping * Omega / wd * Math.Sin(wd * t));
        var push = fade * Math.Sin(wd * t) / wd * ms;
        double[] a = from.Values, b = to.Values;
        var v = b.Select((end, i) => end + (a[i] - end) * rest + (from.Speed?[i] ?? 0) * push).ToArray();
        return new(new Rect(v[0], v[1], Math.Max(1, v[2]), Math.Max(1, v[3])), Math.Max(0, v[4]));
    }

    private readonly Canvas _layer = new() { IsHitTestVisible = false };
    internal FrameworkElement Layer => _layer;
    private SpriteVisual? _sprite;
    private CompositionSurfaceBrush? _image;
    private LoadedImageSurface? _own;
    private Pose _from = new(default, 0), _to = new(default, 0);
    private long _start;
    private int _ms, _gen;
    internal bool Flying => _sprite != null;
    internal Pose Target => _to;

    internal Pose PoseOf(FrameworkElement el, double radius) =>
        new(el.TransformToVisual(_layer).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight)), radius);

    /// <summary>지금 보이는 자리 — 날아가는 도중에 되돌릴 때 여기서 출발한다</summary>
    internal Pose? Now
    {
        get
        {
            if (_sprite == null) return null;
            double at = Anim.Now - _start;
            var now = Along(_from, _to, at / _ms, _ms);
            var next = Along(_from, _to, (at + 1) / _ms, _ms).Values;
            return now with { Speed = now.Values.Select((x, i) => next[i] - x).ToArray() };
        }
    }

    /// <param name="light">떠날 때 · 앉을 때의 밝기 (어두운 카드에서 떠나거나 어두운 카드에 앉을 때 뚝 바뀌지 않게)</param>
    /// <param name="own">다 쓰고 여기서 치울 그림 (빌려 온 그림이면 null)</param>
    internal void Fly(ICompositionSurface surface, LoadedImageSurface? own, Pose from, Pose to, int ms, (float From, float To)? light = null)
    {
        Remove();
        var gen = _gen;
        var c = Anim.V(_layer).Compositor;
        (_from, _to, _ms, _own) = (from, to, Anim.D(ms), own);
        _image = c.CreateSurfaceBrush(surface);
        _image.Stretch = CompositionStretch.UniformToFill;
        var shape = c.CreateRoundedRectangleGeometry();
        var s = _sprite = c.CreateSpriteVisual();
        s.Brush = _image;
        s.Clip = c.CreateGeometricClip(shape);

        // 칸의 가로세로가 따로 변하므로 정사각으로 잘린 16:9 그림은 가면서 양옆이 펼쳐진다
        var offset = c.CreateVector3KeyFrameAnimation();
        var size = c.CreateVector2KeyFrameAnimation();
        var corner = c.CreateVector2KeyFrameAnimation();
        const int steps = 60;
        var linear = c.CreateLinearEasingFunction();
        for (var i = 0; i <= steps; i++)
        {
            var t = i / (float)steps;
            var p = Along(from, to, t, _ms);
            offset.InsertKeyFrame(t, new Vector3((float)p.At.X, (float)p.At.Y, 0), linear);
            size.InsertKeyFrame(t, SizeOf(p), linear);
            corner.InsertKeyFrame(t, new Vector2((float)p.Radius), linear);
        }
        offset.Duration = size.Duration = corner.Duration = TimeSpan.FromMilliseconds(_ms);
        s.Offset = new Vector3((float)from.At.X, (float)from.At.Y, 0);
        s.Size = shape.Size = SizeOf(from);
        shape.CornerRadius = new Vector2((float)from.Radius);
        ElementCompositionPreview.SetElementChildVisual(_layer, s);
        s.StartAnimation("Offset", offset);
        s.StartAnimation("Size", size);
        shape.StartAnimation("Size", size);
        shape.StartAnimation("CornerRadius", corner);
        if (light is { } l && (l.From < 1 || l.To < 1))
        {
            // 움직임이 큰 앞쪽에서 밝기도 함께 — 앉을 때는 이미 그 카드의 밝기다
            var glow = c.CreateScalarKeyFrameAnimation();
            glow.InsertKeyFrame(0, l.From, linear);
            glow.InsertKeyFrame(0.45f, l.To, c.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0), new Vector2(0.2f, 1)));
            glow.InsertKeyFrame(1, l.To, linear);
            glow.Duration = offset.Duration;
            s.Opacity = l.From;
            s.StartAnimation("Opacity", glow);
        }
        _start = Anim.Now;
        Rest(gen);
    }

    private static Vector2 SizeOf(Pose p) => new((float)p.At.Width, (float)p.At.Height);

    /// <summary>다 앉으면 매끈한 마스크로 바꾼다 — 기하 자르기는 멈춰 있으면 모서리 계단이 보인다</summary>
    private async void Rest(int gen)
    {
        await Task.Delay(_ms + 20);
        if (gen != _gen || _sprite is not { } s || _layer.XamlRoot is not { } root) return;
        var mask = s.Compositor.CreateMaskBrush();
        mask.Source = _image;
        mask.Mask = RoundMask.Create(s.Compositor, (float)_to.Radius, SizeOf(_to), root.RasterizationScale);
        s.Brush = mask;
        s.Clip = null;
    }

    internal async void Remove(int fadeMs = 0)
    {
        _gen++;
        if (_sprite is not { } s) return;
        var (image, own) = (_image, _own);
        (_sprite, _image, _own) = (null, null, null);
        if (fadeMs > 0 && Anim.Enabled)
        {
            Anim.PopupFade(s, 0, fadeMs);
            await Task.Delay(fadeMs + 20);
        }
        if (ElementCompositionPreview.GetElementChildVisual(_layer) == s) ElementCompositionPreview.SetElementChildVisual(_layer, null);
        s.Dispose();
        image?.Dispose();
        own?.Dispose();
    }
}
