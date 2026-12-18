using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using System.Numerics;
using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>
/// 삼성 뮤직 같은 파도 재생 바 (pear-desktop 테마 wave.ts 를 옮긴 것).
/// 재생한 구간에 서로 다른 파장의 물결 세 겹을 그린다.
/// 멈추면 파도가 그 자리에서 굳은 채 부드럽게 가라앉는다. 누르거나 끌어서 위치를 옮길 수 있다.
/// </summary>
public sealed class WaveSeekBar : Grid
{
    private const float LineWidth = 4;
    private const float WaveHeight = 13;
    private const float KnobRadius = 9;
    private const float KnobRing = 2;
    private const float EdgeFade = 40;
    private const float Rise = 0.45f, Fall = 1.1f;

    private readonly CanvasControl _canvas = new();
    private double _phase;
    private readonly CanvasStrokeStyle _stroke = new() { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round };
    private float _zoom;
    private double _position = -1;
    public Func<double> Buffered { get; set; } = () => PlayerService.Instance.BufferedFraction;
    private float _amp, _flow;
    private long _lastTicks;
    private bool _rendering;
    private Color _color = AlbumColor.Fallback;
    private Color[] _shades = Shades(AlbumColor.Fallback);

    private bool _dragging;
    private double _dragFraction;

    /// <summary>재생 위치 (0~1) 를 매 프레임 물어볼 함수</summary>
    public Func<double> Progress { get; set; } = () => 0;
    public Func<bool> IsPlaying { get; set; } = () => false;
    /// <summary>곡 길이(초) — 마우스를 올린 자리의 시간을 보여 줄 때</summary>
    public Func<double> Duration { get; set; } = () => 0;
    public event Action<double>? Seek;
    /// <summary>마우스 자리 시간 말풍선 — 말풍선(Tip)은 메인 창에만 있어서 다른 창(트레이 팝업)에선 끈다</summary>
    public bool HoverTip { get; set; } = true;
    /// <summary>끄는 중이면 그 자리 (0~1), 아니면 null</summary>
    public double? DragFraction => _dragging ? _dragFraction : null;

    public WaveSeekBar()
    {
        Height = 44;
        Background = new SolidColorBrush(Colors.Transparent);
        _canvas.Draw += OnDraw;
        Children.Add(_canvas);
        Loaded += (_, _) => StartRendering();
        Unloaded += (_, _) =>
        {
            StopRendering();
            _idle?.Stop();
            _canvas.RemoveFromVisualTree();
        };
        PointerPressed += (_, e) =>
        {
            _dragging = true;
            StartRendering();
            CapturePointer(e.Pointer);
            _dragFraction = Fraction(e.GetCurrentPoint(this).Position.X);
            _canvas.Invalidate();
        };
        PointerMoved += (_, e) =>
        {
            var x = e.GetCurrentPoint(this).Position.X;
            // 마우스를 올린 자리의 시간 (YT Music 재생 바처럼 말풍선으로)
            var dur = Duration();
            if (dur > 0 && HoverTip)
            {
                var p = TransformToVisual(null).TransformPoint(new Point(x, 0));
                Tip.ShowNow(Fmt.Time(Fraction(x) * dur), p.X, p.Y + 10);
            }
            if (!_dragging) return;
            _dragFraction = Fraction(x);
            _canvas.Invalidate();
        };
        PointerExited += (_, _) => { if (!_dragging) Tip.Hide(); };
        PointerReleased += (_, e) =>
        {
            if (!_dragging) return;
            _dragFraction = Fraction(e.GetCurrentPoint(this).Position.X);
            _position = _dragFraction;
            _dragging = false;
            ReleasePointerCapture(e.Pointer);
            Seek?.Invoke(_dragFraction);
            if (HoverTip) Tip.Hide();
        };
        PointerCaptureLost += (_, _) => { _dragging = false; Tip.Hide(); };
        // 넘기기만 하고 재생 화면은 열지 않게 (바를 누르면 재생 화면이 열린다)
        Tapped += (_, e) => e.Handled = true;
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand);
    }

    public Color Color
    {
        get => _color;
        set
        {
            _color = value;
            _shades = Shades(value);
            _canvas.Invalidate();
        }
    }

    /// <summary>
    /// 언덕 색 — 휴대폰 미디어 위젯처럼 줄(앨범 색)보다 밝은 파스텔에, 색상을 가까운 '밝은 색'(노랑 · 하늘 · 분홍) 쪽으로 조금 민다.
    /// 초록 → 연두 · 노랑, 파랑 → 하늘 · 흰빛, 주황 → 살구. 마지막은 거의 흰색 (Grey 층)
    /// </summary>
    private static Color[] Shades(Color c)
    {
        var (h, s, _) = AlbumColor.ToHsl(c.R / 255.0, c.G / 255.0, c.B / 255.0);
        // 빨강 · 주황 · 초록 → 노랑 쪽, 파랑 → 하늘 쪽, 보라 · 자주 → 분홍 쪽
        var anchor = h is > 250 and < 345 ? 320.0 : new[] { 60.0, 190.0 }.MinBy(a => Math.Abs(HueGap(h, a)));
        double Toward(double max) => (h + Math.Clamp(HueGap(h, anchor), -max, max) + 360) % 360;
        var sat = s < 0.12 ? s : Math.Max(s, 0.85); // 무채색 앨범은 그대로 회색 계열
        Color Tone(double hue, double k, double light) => AlbumColor.FromHsl(hue, sat * k, light);
        return [Tone(Toward(12), 1, 0.57), Tone(Toward(28), 1, 0.64), Tone(h, 1, 0.55), Tone(Toward(28), 1, 0.70)]; // 너무 밝으면(0.7~0.85) 어두운 바탕에서 베이지 · 회색으로 바랜다
    }

    /// <summary>a 에서 b 까지 색상환에서 가까운 쪽으로 몇 도 (-180~180)</summary>
    private static double HueGap(double a, double b) => (b - a + 540) % 360 - 180;

    private float PadX => KnobRadius + 8;
    private float TrackWidth => (float)Math.Max(0, ActualWidth - PadX * 2);

    private double Fraction(double x) => TrackWidth <= 0 ? 0 : Math.Clamp((x - PadX) / TrackWidth, 0, 1);

    private DispatcherQueueTimer? _idle;
    private double _idleProgress = -1;

    /// <summary>
    /// 멈춰서 파도가 다 가라앉으면 프레임 구독을 끊고 0.25초마다 위치만 다시 그린다
    /// (프레임 구독이 있으면 앱 전체가 1초에 60번 다시 그려져서). 재생되면 다시 매 프레임
    /// </summary>
    private void Idle()
    {
        StopRendering();
        if (_idle == null)
        {
            _idle = DispatcherQueue.CreateTimer();
            _idle.Interval = TimeSpan.FromMilliseconds(250);
            _idle.Tick += (_, _) =>
            {
                if ((IsPlaying() && Anim.Enabled) || _dragging) { StartRendering(); return; }
                var p = Progress();
                if (Math.Abs(p - _idleProgress) < 1e-6) return;
                _idleProgress = p;
                _canvas.Invalidate();
            };
        }
        _idleProgress = Progress();
        _idle.Start();
    }

    private void StartRendering()
    {
        _idle?.Stop();
        if (_rendering) return;
        _rendering = true;
        _lastTicks = 0;
        RenderLoop.Rendering += OnFrame;
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        RenderLoop.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, object e)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var dt = _lastTicks == 0 ? 1f / 60 : Math.Min((float)System.Diagnostics.Stopwatch.GetElapsedTime(_lastTicks, now).TotalSeconds, 0.05f);
        _lastTicks = now;
        bool playing = IsPlaying() && Anim.Enabled;
        var target = playing ? 1f : 0f;
        _amp += (target - _amp) * (1 - MathF.Exp(-3 * dt / (playing ? Rise : Fall)));
        if (MathF.Abs(target - _amp) < 0.002f) _amp = target;
        _flow += (target - _flow) * (1 - MathF.Exp(-dt / 0.24f));
        _phase += dt * _flow;
        _zoom += ((_dragging ? 1 : 0) - _zoom) * (1 - MathF.Exp(-dt * 15));
        if (!_dragging && _zoom < 0.002f) _zoom = 0;
        var actual = Progress();
        if (_dragging || _position < 0 || Math.Abs(actual - _position) * Duration() > 0.45)
            _position = _dragging ? _dragFraction : actual;
        else _position += (actual - _position) * (1 - Math.Exp(-dt * 24));
        _canvas.Invalidate();
        if (_amp == 0 && !_dragging && !playing && _zoom == 0) { _position = -1; Idle(); }
    }

    private static float Smooth(float t) => t * t * (3 - 2 * t);

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var ds = args.DrawingSession;
        var width = TrackWidth;
        if (width <= 0) return;
        var baseY = (float)ActualHeight - KnobRadius - 8;
        var progress = _dragging ? _dragFraction : _position >= 0 ? _position : Progress();
        var end = (float)(Math.Clamp(progress, 0, 1) * width);
        var rise = Smooth(_amp);
        var px = PadX;

        if (rise > 0 && end > 4)
        {
            var fade = MathF.Min(EdgeFade, end / 2);
            for (int i = 0; i < 3; i++)
            {
                using var pb = new CanvasPathBuilder(ds);
                pb.BeginFigure(px, baseY);
                // 각 프레임의 샘플 좌표를 고정해 손잡이 이동에 따른 미세한 떨림을 막는다.
                int samples = (int)MathF.Ceiling(end / 4);
                for (int k = 1; k <= samples; k++)
                {
                    float x = Math.Min(k * 4f, end);
                    float edge = Smooth(Math.Clamp(Math.Min(x, end - x) / fade, 0, 1));
                    float distance = (end - x) / 70;
                    float lens = 1 + 0.48f * _zoom * MathF.Exp(-distance * distance);
                    float y = WaveHeight * rise * edge * lens * (1 - i * 0.19f) * WaveProfile.Crest(x, _phase, i);
                    pb.AddLine(px + x, baseY - y);
                }
                pb.EndFigure(CanvasFigureLoop.Closed);
                using var path = CanvasGeometry.CreatePath(pb);
                ds.FillGeometry(path, _shades[i == 0 ? 3 : i - 1].WithAlpha(0.52 + i * 0.18));
            }
        }

        // ② 직선 — 재생한 쪽은 앨범 색, 남은 쪽은 흐린 흰색
        var style = _stroke;
        var half = LineWidth / 2;
        if (end < width - half)
            ds.DrawLine(px + MathF.Max(end, half), baseY, px + width - half, baseY, Colors.White.WithAlpha(0.22), LineWidth, style);
        var loaded = (float)Math.Clamp(Buffered(), 0, 1) * width;
        if (loaded > end + half)
            ds.DrawLine(px + end, baseY, px + loaded - half, baseY, Colors.White.WithAlpha(0.20), LineWidth, style);
        if (end > half)
            ds.DrawLine(px + half, baseY, px + end, baseY, _color, LineWidth, style);

        // ③ 손잡이 — 같은 색 빛(그림자 번짐) + 흰 테두리 + 앨범 색
        var radius = KnobRadius + _zoom * 2;
        ds.FillCircle(px + end, baseY, radius + 5, _color.WithAlpha(0.14 + _zoom * 0.1));
        ds.FillCircle(px + end, baseY, radius, Colors.White);
        ds.FillCircle(px + end, baseY, radius - KnobRing, _color);
    }
}
