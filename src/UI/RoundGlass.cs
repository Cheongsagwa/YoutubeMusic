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
    private WC.ShapeVisual? _shape;
    private WC.CompositionRoundedRectangleGeometry? _geo;
    private WC.CompositionVisualSurface? _surface;
    private Vector2 _size;
    private float _radius;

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
        if (_geo == null) return;
        _shape!.Size = _surface!.SourceSize = _size;
        _geo.Size = _size;
        _geo.CornerRadius = new(radius, radius);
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
        _geo = _c.CreateRoundedRectangleGeometry();
        var sprite = _c.CreateSpriteShape(_geo);
        sprite.FillBrush = _c.CreateColorBrush(Colors.White);
        _shape = _c.CreateShapeVisual();
        _shape.Shapes.Add(sprite);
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
        target.SystemBackdrop = _brush;
    }

    protected override void OnTargetDisconnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target)
    {
        target.SystemBackdrop = null;
        _brush?.Dispose(); _surface?.Dispose(); _shape?.Dispose();
        _brush = null; _geo = null;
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
