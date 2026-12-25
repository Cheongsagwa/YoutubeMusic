using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas.Effects;
using WC = Windows.UI.Composition;

namespace OneMusic.UI;

/// <summary>
/// 앱 밖에 뜨는 작은 창의 유리 — 창 뒤 화면을 앱 유리(Theme.BarGlass)와 같은 값으로 흐리고 원하는 둥글기로 자른다.
/// 윈도우 기본 아크릴은 흐림 · 둥글기를 못 바꿔서 직접 그린다. 창 뒤 화면을 받는 기능이 윈도우 11 부터라 그 전엔 못 쓴다 (Supported)
/// </summary>
internal sealed class RoundGlass : Microsoft.UI.Xaml.Media.SystemBackdrop
{
    private static WC.Compositor? _c;
    private static object? _queue;
    private WC.CompositionEffectBrush? _brush;
    private WC.ContainerVisual? _shape, _body; // _body: 나타나고 사라질 때 크기 · 투명도가 바뀌는 덩어리
    private WC.CompositionVisualSurface? _surface;
    private Vector2 _size;
    private float _radius;
    private (bool Open, Vector2 Anchor, int Ms)? _goal;

    /// <summary>숨어 있을 때의 크기 — 앱 팝업이 닫힐 때와 같은 값</summary>
    internal const float Small = 0.94f;

    /// <summary>
    /// 유리가 나타나거나 사라진다 — 지금 모습에서 이어서 움직인다 (닫히는 중에 다시 열어도 튀지 않게).
    /// 창 안쪽 내용도 같은 값으로 함께 움직일 것 (유리와 내용은 서로 다른 컴포지터라 따로 건다)
    /// </summary>
    /// <param name="anchor">줄어드는 쪽 (0~1, 창 크기에 대한 비율)</param>
    internal void Reveal(bool open, Vector2 anchor, int ms)
    {
        _goal = (open, anchor, ms);
        if (_body == null) return;
        var c = _c!;
        _body.CenterPoint = new(anchor * _size, 0);
        var ease = open ? c.CreateCubicBezierEasingFunction(new(0.18f, 0.82f), new(0.24f, 1)) : c.CreateCubicBezierEasingFunction(new(0.38f, 0), new(0.8f, 0.34f));
        var fade = c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1, open ? 1 : 0, ease);
        var scale = c.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(1, open ? Vector3.One : new(Small, Small, 1), ease);
        fade.Duration = scale.Duration = TimeSpan.FromMilliseconds(ms);
        _body.StartAnimation("Opacity", fade);
        _body.StartAnimation("Scale", scale);
    }

    internal static bool Supported { get; } = Environment.OSVersion.Version.Build >= 22000;

    /// <summary>창틀 · 윈도우 둥근 모서리를 없애고 투명하게 — 보이는 건 이 유리와 내용뿐</summary>
    internal static void Prepare(IntPtr hwnd)
    {
        // WS_CAPTION | WS_THICKFRAME, WS_EX_DLGMODALFRAME | WINDOWEDGE | CLIENTEDGE — 남아 있으면 둘레에 흰 줄 3픽셀이 보인다
        SetWindowLongPtr(hwnd, -16, GetWindowLongPtr(hwnd, -16) & ~(nint)0x00C40000);
        SetWindowLongPtr(hwnd, -20, GetWindowLongPtr(hwnd, -20) & ~(nint)0x301);
        SetWindowPos(hwnd, 0, 0, 0, 0, 0, 0x37); // 크기 · 자리 · 순서 · 포커스는 그대로, 틀만 다시
        int on = 1, none = 1; uint noBorder = 0xFFFFFFFE;
        DwmSetWindowAttribute(hwnd, 17, ref on, 4);   // 창 뒤 화면 쓰기
        DwmSetWindowAttribute(hwnd, 33, ref none, 4); // 윈도우 둥근 모서리 끄기
        DwmSetWindowAttribute(hwnd, 34, ref noBorder, 4);
        var m = new MARGINS();
        DwmExtendFrameIntoClientArea(hwnd, ref m);
        var rgn = CreateRectRgn(-2, -2, -1, -1);
        var bb = new BLURBEHIND { flags = 3, enable = 1, rgn = rgn };
        DwmEnableBlurBehindWindow(hwnd, ref bb);
        DeleteObject(rgn);
    }

    /// <summary>창 크기 · 둥글기 (실제 픽셀)</summary>
    internal void Resize(float w, float h, float radius)
    {
        (_size, _radius) = (new(w, h), radius);
        if (_shape == null || w <= 0 || h <= 0) return;
        _shape.Size = _surface!.SourceSize = _body!.Size = _size;
        _body.Children.RemoveAll();
        var c = _c!;
        void Box(float x, float y, float bw, float bh, WC.CompositionBrush brush)
        {
            var box = c.CreateSpriteVisual();
            box.Offset = new(x, y, 0);
            box.Size = new(bw, bh);
            box.Brush = brush;
            _body.Children.InsertAtTop(box);
        }
        // ⚠️ 둥근 사각형 도형(ShapeVisual)을 마스크로 쓰면 가장자리가 0 아니면 100% 라 모서리가 계단진다 (크게 그려 줄여도 같다).
        // 모서리 넷을 둥근 그라데이션으로 — 경계 1픽셀에서 이어지게 바뀐다. 모서리 칸은 픽셀에 딱 맞게 올림
        var full = c.CreateColorBrush(Colors.White);
        float r = MathF.Ceiling(radius), o = radius + 1;
        Box(r, 0, w - 2 * r, h, full);
        Box(0, r, r, h - 2 * r, full);
        Box(w - r, r, r, h - 2 * r, full);
        foreach (var (right, bottom) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            var arc = c.CreateRadialGradientBrush();
            arc.MappingMode = WC.CompositionMappingMode.Absolute;
            arc.EllipseCenter = new(right ? r - radius : radius, bottom ? r - radius : radius);
            arc.EllipseRadius = new(o, o);
            arc.ColorStops.Add(c.CreateColorGradientStop((radius - 0.5f) / o, Colors.White));
            arc.ColorStops.Add(c.CreateColorGradientStop((radius + 0.5f) / o, Color.FromArgb(0, 255, 255, 255)));
            Box(right ? w - r : 0, bottom ? h - r : 0, r, r, arc);
        }
    }

    protected override void OnTargetConnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        if (_c == null)
        {
            if (Windows.System.DispatcherQueue.GetForCurrentThread() == null)
            {
                var o = new QUEUEOPTIONS { size = Marshal.SizeOf<QUEUEOPTIONS>(), thread = 2, apartment = 2 };
                Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(o, out var q));
                _queue = q;
            }
            _c = new WC.Compositor();
        }
        _shape = _c.CreateContainerVisual();
        _body = _c.CreateContainerVisual();
        _body.Opacity = 0;
        _body.Scale = new(Small, Small, 1);
        _shape.Children.InsertAtTop(_body);
        _surface = _c.CreateVisualSurface();
        _surface.SourceVisual = _shape;
        var mask = _c.CreateSurfaceBrush(_surface);
        mask.Stretch = WC.CompositionStretch.Fill;
        const float s = 1.4f;
        // 윈도우 설정에서 투명 효과를 끄면 뒤가 안 흐려지니 거의 불투명하게
        var clear = new Windows.UI.ViewManagement.UISettings().AdvancedEffectsEnabled;
        var effect = new CompositeEffect
        {
            Mode = Microsoft.Graphics.Canvas.CanvasComposite.DestinationIn,
            Sources =
            {
                new CompositeEffect
                {
                    Sources =
                    {
                        new ColorMatrixEffect
                        {
                            ClampOutput = true,
                            ColorMatrix = new Matrix5x4
                            {
                                M11 = 0.213f + 0.787f * s, M21 = 0.715f - 0.715f * s, M31 = 0.072f - 0.072f * s,
                                M12 = 0.213f - 0.213f * s, M22 = 0.715f + 0.285f * s, M32 = 0.072f - 0.072f * s,
                                M13 = 0.213f - 0.213f * s, M23 = 0.715f - 0.715f * s, M33 = 0.072f + 0.928f * s, M44 = 1,
                            },
                            Source = new GaussianBlurEffect { BlurAmount = 20, BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Balanced, Source = new WC.CompositionEffectSourceParameter("back") },
                        },
                        new ColorSourceEffect { Color = Color.FromArgb((byte)(clear ? 128 : 245), 40, 40, 44) },
                    },
                },
                new WC.CompositionEffectSourceParameter("mask"),
            },
        };
        _brush = _c.CreateEffectFactory(effect).CreateBrush();
        _brush.SetSourceParameter("back", _c.CreateHostBackdropBrush());
        _brush.SetSourceParameter("mask", mask);
        Resize(_size.X, _size.Y, _radius);
        if (_goal is { Open: true } g) Reveal(true, g.Anchor, g.Ms);
        target.SystemBackdrop = _brush;
    }

    protected override void OnTargetDisconnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target)
    {
        target.SystemBackdrop = null;
        _brush?.Dispose(); _surface?.Dispose(); _body?.Dispose(); _shape?.Dispose();
        _brush = null; _shape = _body = null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct MARGINS { public int l, r, t, b; }
    [StructLayout(LayoutKind.Sequential)] private struct BLURBEHIND { public uint flags; public int enable; public IntPtr rgn; public int max; }
    [StructLayout(LayoutKind.Sequential)] private struct QUEUEOPTIONS { public int size, thread, apartment; }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int a, ref uint v, int s);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
    [DllImport("dwmapi.dll")] private static extern int DwmEnableBlurBehindWindow(IntPtr h, ref BLURBEHIND b);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(IntPtr h, int i, nint v);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int t, uint f);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int a, int b, int c, int d);
    [DllImport("gdi32.dll")] private static extern int DeleteObject(IntPtr o);
    [DllImport("CoreMessaging.dll")] private static extern int CreateDispatcherQueueController(QUEUEOPTIONS o, [MarshalAs(UnmanagedType.IUnknown)] out object q);
}
