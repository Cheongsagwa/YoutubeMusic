using OneMusic.Core;
using System.Runtime.InteropServices.WindowsRuntime;

namespace OneMusic.UI;

internal static class SmoothShape
{
    // 같은 색·픽셀 크기의 컨트롤은 한 비트맵을 공유한다. 글자와 배경은 별도로 그린다.
    private static readonly Dictionary<(int, int, Color, double), WriteableBitmap> Cache = new();
    private static int _bytes;

    private static WriteableBitmap Bitmap(int w, int h, Color color, double stroke)
    {
        var key = (w, h, color, stroke);
        if (Cache.TryGetValue(key, out var result)) return result;
        var bytes = RoundPixels.Capsule(w, h, color, stroke);
        result = new WriteableBitmap(w, h);
        using (var stream = result.PixelBuffer.AsStream()) stream.Write(bytes);
        result.Invalidate();
        if (Cache.Count >= 96 || _bytes + bytes.Length > 4 * 1024 * 1024)
        {
            Cache.Clear();
            _bytes = 0;
        }
        Cache[key] = result;
        _bytes += bytes.Length;
        return result;
    }

    internal static ImageBrush Paint(FrameworkElement host, Color color, bool outline = false)
    {
        var brush = new ImageBrush { Stretch = Stretch.Fill };
        Track(host, (w, h, dpi) => brush.ImageSource = Bitmap(w, h, color, outline ? dpi : 0));
        return brush;
    }

    /// <summary>알약 모양 유리. 가장자리를 화면 픽셀에 맞춰 부드럽게 섞는다 (host 의 CornerRadius 는 0 으로)</summary>
    internal static Brush Glass(FrameworkElement host, double whiteOpacity, float blur)
    {
        var brush = new BlurBrush { Blur = blur, Tint = Colors.White.WithAlpha(whiteOpacity), FallbackColor = Colors.White.WithAlpha(whiteOpacity), Masked = true };
        Track(host, (w, h, _) => brush.Shape(RoundMask.Create(CompositionTarget.GetCompositorForCurrentThread(),
            Math.Min(w, h) / 2f, new Vector2(w, h), 1)));
        return brush;
    }

    /// <summary>host 의 실제 픽셀 크기가 바뀔 때마다 다시 그린다</summary>
    private static void Track(FrameworkElement host, Action<int, int, double> draw)
    {
        XamlRoot? root = null;
        double scale = 0;
        int w = 0, h = 0;
        void Refresh()
        {
            if (root == null) return;
            var dpi = root.RasterizationScale;
            int width = (int)Math.Round(host.ActualWidth * dpi);
            int height = (int)Math.Round(host.ActualHeight * dpi);
            if (width < 1 || height < 1 || (w == width && h == height && scale == dpi)) return;
            draw(width, height, dpi);
            (w, h, scale) = (width, height, dpi);
        }
        void Changed(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            if (sender.RasterizationScale != scale) Refresh();
        }
        void Connect()
        {
            if (root != null) root.Changed -= Changed;
            root = host.XamlRoot;
            if (root != null) root.Changed += Changed;
            Refresh();
        }
        host.Loaded += (_, _) => Connect();
        if (host.IsLoaded) Connect();
        host.Unloaded += (_, _) => { if (root != null) root.Changed -= Changed; root = null; };
        host.SizeChanged += (_, _) => Refresh();
    }

    internal static Border Disc(double size, Color color, bool outline = false)
    {
        var disc = new Border { Width = size, Height = size };
        disc.Background = Paint(disc, color, outline);
        return disc;
    }

    internal static void Pill(Border pill, Color color, Color? hover = null)
    {
        pill.CornerRadius = new CornerRadius(0);
        var normal = Paint(pill, color);
        pill.Background = normal;
        if (hover is not { } over) return;
        var hot = Paint(pill, over);
        pill.PointerEntered += (_, _) => pill.Background = hot;
        pill.PointerExited += (_, _) => pill.Background = normal;
    }

    internal static void ButtonFill(Button button)
    {
        button.CornerRadius = new CornerRadius(0);
        button.Background = Paint(button, Colors.White);
        button.Resources["ButtonBackgroundPointerOver"] = Paint(button, Color.FromArgb(255, 239, 241, 245));
        button.Resources["ButtonBackgroundPressed"] = Paint(button, Color.FromArgb(255, 215, 219, 225));
    }
}
