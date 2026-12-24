using System.Buffers.Binary;
using System.Runtime.InteropServices.WindowsRuntime;
using OneMusic.Core;
using Windows.Graphics.Imaging;

namespace OneMusic.UI;

/// <summary>
/// 댓글에 붙은 움직이는 그림 (YouTube 가 GIF 를 움직이는 WebP 로 준다).
/// 화면에 보일 때만 한 장씩 풀어 그린다 — 모든 장을 미리 풀면 댓글 하나가 수십 MB 를 쓴다
/// </summary>
internal sealed class CommentGif : Grid
{
    private const double MaxW = 240, MaxH = 200;
    private readonly string _url;
    private readonly Image _image = new() { Stretch = Stretch.UniformToFill };
    private WriteableBitmap? _bitmap;
    private CancellationTokenSource? _run;
    private bool _near, _failed;

    /// <param name="large">눌러서 크게 볼 때 — 창 안에서 원본의 두 배까지</param>
    public CommentGif(CommentImage image, Size? large = null)
    {
        _url = image.Url;
        double w = image.Width > 0 ? image.Width : MaxW, h = image.Height > 0 ? image.Height : MaxH;
        var room = large ?? new Size(MaxW, MaxH);
        var fit = Math.Min(large == null ? 1 : 2, Math.Min(room.Width / w, room.Height / h));
        Width = Math.Max(24, Math.Round(w * fit));
        Height = Math.Max(24, Math.Round(h * fit));
        CornerRadius = new CornerRadius(large == null ? 12 : 20);
        HorizontalAlignment = HorizontalAlignment.Left;
        if (large == null) Margin = new Thickness(0, 4, 0, 4);
        Background = Theme.B(Theme.Chip);
        Children.Add(_image);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "댓글 GIF");
        EffectiveViewportChanged += (_, e) =>
        {
            _near = e.BringIntoViewDistanceY < ActualHeight + 60;
            Sync();
        };
        Loaded += (_, _) => Sync();
        if (large == null)
        {
            ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand);
            Tapped += (_, e) =>
            {
                e.Handled = true;
                if (_failed || XamlRoot is not { } root) return;
                OneDialog.Peek(new CommentGif(image, new Size(Math.Max(200, root.Size.Width - 160), Math.Max(200, root.Size.Height - 160))));
            };
        }
        Unloaded += (_, _) => Stop();
    }

    private void Sync()
    {
        if (!_near || !IsLoaded) Stop();
        else if (_run == null && !_failed) Play();
    }

    private void Stop()
    {
        _run?.Cancel();
        _run = null;
    }

    private bool Shown()
    {
        if (XamlRoot is not { IsHostVisible: true }) return false;
        for (DependencyObject? e = this; e != null; e = VisualTreeHelper.GetParent(e))
            if (e is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }

    private async void Play()
    {
        var run = _run = new CancellationTokenSource();
        var ct = run.Token;
        try
        {
            var bytes = await ImageCache.FromDisk(_url);
            if (ct.IsCancellationRequested) return;
            var delays = WebPFrames.Delays(bytes);
            using var stream = new MemoryStream(bytes).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var scale = XamlRoot?.RasterizationScale ?? 1;
            int w = Math.Max(1, (int)Math.Round(Width * scale)), h = Math.Max(1, (int)Math.Round(Height * scale));
            var size = new BitmapTransform { ScaledWidth = (uint)w, ScaledHeight = (uint)h, InterpolationMode = BitmapInterpolationMode.Fant };
            if (_bitmap == null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h) _bitmap = new WriteableBitmap(w, h);
            long due = Environment.TickCount64;
            for (uint i = 0; !ct.IsCancellationRequested; i = (i + 1) % decoder.FrameCount)
            {
                while (!Shown())
                {
                    await Task.Delay(400, ct);
                    due = Environment.TickCount64;
                }
                var index = i;
                var pixels = await Task.Run(async () =>
                {
                    var frame = await decoder.GetFrameAsync(index);
                    var data = await frame.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, size,
                        ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
                    return data.DetachPixelData();
                });
                if (ct.IsCancellationRequested) return;
                using (var target = _bitmap.PixelBuffer.AsStream()) target.Write(pixels);
                _bitmap.Invalidate();
                if (_image.Source == null)
                {
                    _image.Source = _bitmap;
                    Background = null;
                }
                // 멈춘 그림이거나 윈도우에서 애니메이션을 껐으면 첫 장만
                if (decoder.FrameCount < 2 || !Anim.Enabled) return;
                due = Math.Max(due + (index < delays.Count ? delays[(int)index] : 100), Environment.TickCount64);
                var wait = due - Environment.TickCount64;
                await Task.Delay((int)Math.Max(1, wait), ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (ct.IsCancellationRequested) return;
            Log.Warn($"댓글 GIF 실패: {e.GetType().Name} {e.Message}");
            _failed = true;
            var text = Theme.Text("GIF를 불러오지 못함", 13, FontWeights.SemiBold, Theme.Secondary);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.VerticalAlignment = VerticalAlignment.Center;
            Width = Math.Max(Width, 160);
            Children.Clear();
            Children.Add(text);
        }
    }
}

/// <summary>움직이는 WebP 의 장마다 머무는 시간 (ANMF 조각의 3바이트 값)</summary>
internal static class WebPFrames
{
    internal static List<int> Delays(ReadOnlySpan<byte> data)
    {
        var delays = new List<int>();
        if (data.Length < 12 || !data[..4].SequenceEqual("RIFF"u8) || !data[8..12].SequenceEqual("WEBP"u8)) return delays;
        long at = 12;
        while (at + 8 <= data.Length)
        {
            var chunk = data[(int)at..];
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            if (chunk[..4].SequenceEqual("ANMF"u8) && chunk.Length >= 24 && size >= 16)
            {
                int ms = chunk[20] | chunk[21] << 8 | chunk[22] << 16;
                delays.Add(ms <= 10 ? 100 : ms); // 브라우저처럼 0 에 가까운 값은 0.1초로
            }
            at += 8L + size + (size & 1);
        }
        return delays;
    }
}
