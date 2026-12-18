using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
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
    private CanvasRadialGradientBrush? _knob;
    private float _knobDpi;
    private CanvasRadialGradientBrush? _oldKnob;
    private Color _from;
    private Color[]? _oldShades;
    private long _changedAt;
    private bool _active = true;

    internal void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        if (active && IsLoaded) { _position = -1; StartRendering(); }
        else { StopRendering(); RenderLoop.Unwatch(_idle); EndFade(); }
    }

    private void EndFade()
    {
        _oldShades = null;
        _oldKnob?.Dispose();
        _oldKnob = null;
    }
    private double _phase;
    private readonly CanvasStrokeStyle _stroke = new() { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round };
    private float _zoom, _velocity;
    private Vector2[] _points = Array.Empty<Vector2>();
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
        _canvas.CreateResources += (_, _) => ResetKnob();
        Children.Add(_canvas);
        Loaded += (_, _) => StartRendering();
        Unloaded += (_, _) =>
        {
            StopRendering();
            RenderLoop.Unwatch(_idle);
            ResetKnob();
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
                var p = TransformToVisual(null).TransformPoint(new Point(PadX + Fraction(x) * TrackWidth, 0));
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
            var next = AlbumColor.WaveAccent(value);
            if (_color == next) return;
            if (_oldShades != null && _knob != null)
            {
                float t = FadeProgress();
                if (t < 1)
                {
                    _color = AlbumColor.Mix(_from, _color, t);
                    for (int i = 0; i < _shades.Length; ++i)
                    {
                        byte alpha = _shades[i].A;
                        _shades[i] = AlbumColor.Mix(_oldShades[i], _shades[i], t);
                        _shades[i].A = alpha;
                    }
                    _knob.Dispose();
                    _knob = CreateKnob(_canvas);
                }
            }
            EndFade();
            if (_active && IsLoaded && Anim.Enabled && _knob != null)
            {
                _oldKnob = _knob;
                _knob = null;
                _from = _color;
                _oldShades = _shades;
                _changedAt = Anim.Now;
                StartRendering();
            }
            else ResetKnob();
            _color = next;
            _shades = Shades(next);
            if (_active) _canvas.Invalidate();
        }
    }

    // 첫 층은 앨범색을 유지하고 위 두 층은 겹칠수록 밝아지게 합성한다.
    private static Color[] Shades(Color c)
    {
        var (h, s, _) = AlbumColor.ToHsl(c.R / 255.0, c.G / 255.0, c.B / 255.0);
        double shift = h is >= 75 and < 165 ? 12 : h is >= 180 and < 255 ? -12 : 0;
        return [
            AlbumColor.FromHsl(h, s, 0.61).WithAlpha(0.90),
            AlbumColor.FromHsl(h + shift, s, 0.68).WithAlpha(0.68),
            AlbumColor.FromHsl(h, s, 0.74).WithAlpha(0.60)
        ];
    }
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
        RenderLoop.Watch(_idle);
    }

    private void StartRendering()
    {
        RenderLoop.Unwatch(_idle);
        if (!_active || _rendering) return;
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
        _zoom = Anim.Enabled ? WaveProfile.Spring(_zoom, ref _velocity, _dragging ? 1 : 0, dt) : 0;
        if (!Anim.Enabled) _velocity = 0;
        var actual = Progress();
        if (_dragging || _position < 0 || Math.Abs(actual - _position) * Duration() > 0.45)
            _position = _dragging ? _dragFraction : actual;
        else _position += (actual - _position) * (1 - Math.Exp(-dt * 24));
        _canvas.Invalidate();
        if (_oldShades == null && _amp == 0 && !_dragging && !playing && _zoom == 0 && _velocity == 0) { _position = -1; Idle(); }
    }

    private static float Smooth(float t) => t * t * (3 - 2 * t);

    private float FadeProgress() => _oldShades == null ? 1 : Smooth(Math.Clamp((Anim.Now - _changedAt) / 720f, 0, 1));

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var ds = args.DrawingSession;
        var width = TrackWidth;
        if (width <= 0) return;
        float mix = FadeProgress();
        if (mix >= 1 && _oldShades != null) EndFade();
        var baseY = (float)ActualHeight - KnobRadius - 8;
        var progress = _dragging ? _dragFraction : _position >= 0 ? _position : Progress();
        var end = (float)(Math.Clamp(progress, 0, 1) * width);
        var rise = Smooth(_amp);
        var px = PadX;
        var half = LineWidth / 2;

        if (rise > 0 && end > 4)
        {
            var blend = ds.Blend;
            var fade = MathF.Min(EdgeFade, end / 2);
            int samples = (int)MathF.Ceiling(end / 4);
            // Batch vertices across the WinRT boundary. Pad the last block at the closing vertex.
            int count = (samples + 32) & ~31;
            if (_points.Length < count || _points.Length > count + 32) _points = new Vector2[count];
            _points[0] = new Vector2(px, baseY);
            Array.Fill(_points, _points[0], samples + 1, _points.Length - samples - 1);
            float zoom = Math.Max(0, _zoom);
            for (int i = 0; i < 3; i++)
            {
                for (int k = 1; k <= samples; k++)
                {
                    float x = Math.Min(k * 4f, end);
                    float edge = Smooth(Math.Clamp(Math.Min(x, end - x) / fade, 0, 1));
                    float distance = (end - x) / 70;
                    float lens = zoom == 0 ? 1 : 1 + 0.48f * zoom * MathF.Exp(-distance * distance);
                    float y = rise * edge * WaveProfile.Height(x, _phase, i, half, WaveHeight * lens);
                    _points[k] = new Vector2(px + x, baseY - y);
                }
                using var path = CanvasGeometry.CreatePolygon(ds, _points);
                if (i == 1) ds.Blend = CanvasBlend.Add;
                var shade = _shades[i];
                if (_oldShades != null)
                {
                    var alpha = shade.A;
                    shade = AlbumColor.Mix(_oldShades[i], shade, mix);
                    shade.A = alpha;
                }
                ds.FillGeometry(path, shade);
            }
            ds.Blend = blend;
        }

        // ② 직선 — 재생한 쪽은 앨범 색, 남은 쪽은 흐린 흰색
        var style = _stroke;
        if (end < width - half)
            ds.DrawLine(px + MathF.Max(end, half), baseY, px + width - half, baseY, Colors.White.WithAlpha(0.22), LineWidth, style);
        var loaded = (float)Math.Clamp(Buffered(), 0, 1) * width;
        if (loaded > end + half)
            ds.DrawLine(px + end, baseY, px + loaded - half, baseY, Colors.White.WithAlpha(0.20), LineWidth, style);
        if (end > half)
            ds.DrawLine(px + half, baseY, px + end, baseY, mix < 1 ? AlbumColor.Mix(_from, _color, mix) : _color, LineWidth, style);

        // ③ 손잡이 — 같은 색 빛(그림자 번짐) + 흰 테두리 + 앨범 색
        var radius = KnobRadius + Math.Max(0, _zoom) * 2;
        var brush = KnobBrush(sender);
        brush.Center = new Vector2(px + end, baseY);
        float extent = radius * 1.5f;
        if (_oldKnob != null)
        {
            _oldKnob.Center = brush.Center;
            _oldKnob.RadiusX = _oldKnob.RadiusY = extent;
            _oldKnob.Opacity = 1;
            ds.FillRectangle(px + end - extent, baseY - extent, 2 * extent, 2 * extent, _oldKnob);
        }
        brush.Opacity = _oldKnob == null ? 1 : mix;
        brush.RadiusX = brush.RadiusY = extent;
        ds.FillRectangle(px + end - extent, baseY - extent, 2 * extent, 2 * extent, brush);
    }

    private void ResetKnob()
    {
        EndFade();
        _knob?.Dispose();
        _knob = null;
    }

    // 한 번의 거리 계산으로 내부, 흰 테두리, 후광을 그린다. 이동 중에도 중심은 반올림하지 않는다.
    private CanvasRadialGradientBrush KnobBrush(CanvasControl sender)
    {
        if (_knob != null && _knobDpi == sender.Dpi) return _knob;
        if (_knobDpi != sender.Dpi) ResetKnob();
        _knobDpi = sender.Dpi;
        return _knob = CreateKnob(sender);
    }

    private CanvasRadialGradientBrush CreateKnob(CanvasControl sender)
    {
        float aa = Math.Min(0.9f, 0.675f * 96 / _knobDpi);
        CanvasGradientStop Stop(float distance, Color color) =>
            new() { Position = distance / (KnobRadius * 1.5f), Color = color };
        return new CanvasRadialGradientBrush(sender, new[]
        {
            Stop(0, _color),
            Stop(KnobRadius - KnobRing - aa, _color),
            Stop(KnobRadius - KnobRing + aa, Colors.White),
            Stop(KnobRadius - aa, Colors.White),
            Stop(KnobRadius + aa, _color.WithAlpha(0.44)),
            Stop(KnobRadius + 2.8f, _color.WithAlpha(0.12)),
            Stop(KnobRadius * 1.5f, _color.WithAlpha(0))
        });
    }
}
