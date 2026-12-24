namespace OneMusic.UI;

/// <summary>
/// 카드의 앨범아트가 그대로 커지며 앨범 · 재생목록 화면의 큰 그림 자리로 옮겨 가고, 뒤로 가면 카드 자리로 돌아간다.
/// 화면 위에 얹은 그림 한 장만 GPU 로 움직이고, 도착하면 진짜 그림과 바꾼다.
/// 자리를 확신할 수 없으면(그림이 아직 없음 · 모양이 다름 · 카드가 화면 밖) 아무것도 하지 않아 원래 전환만 보인다
/// </summary>
internal sealed class ArtFlight
{
    internal const int OpenMs = 440, BackMs = 380;

    /// <summary>날아갈 그림: 어느 칸에서, 어디서(이 층 기준), 어떤 그림으로</summary>
    internal sealed record Start(Cover Cover, Rect At, ImageSource Image, double Radius);

    private static Cover? _offered;

    /// <summary>open 이 앨범 화면을 열면 이 그림이 날아간다 (그 안에서 바로 열 때만)</summary>
    internal static void Offer(Cover art, Action open)
    {
        _offered = art;
        try { open(); }
        finally { _offered = null; }
    }
    internal static Cover? Offered => _offered;

    private readonly Canvas _layer = new() { IsHitTestVisible = false };
    internal UIElement Layer => _layer;
    private Border? _flyer;
    private ImageSource? _image;
    private DetailView? _page;
    private Action? _restore;
    private long _landsAt;
    private int _gen;
    internal bool Flying => _flyer != null;

    /// <summary>그림이 떠 있고 정사각형이고 inside 안에 있을 때만 (재생 화면 안의 카드는 화면째 내려가므로 뺀다)</summary>
    internal Start? Capture(Cover? art, DependencyObject inside)
    {
        if (!Anim.Enabled || art is not { IsLoaded: true, Source: { } image } || art.ActualWidth < 1 || Math.Abs(art.Width - art.Height) > 1) return null;
        DependencyObject? up = art;
        while (up != null && up != inside) up = VisualTreeHelper.GetParent(up);
        return up == null ? null : new Start(art, At(art), image, art.Radius);
    }

    private Rect At(FrameworkElement el) => el.TransformToVisual(_layer).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));

    /// <summary>카드 → 앨범 화면. box 는 스켈레톤의 그림 자리 (그림이 그 위에 앉으므로 비워 둔다)</summary>
    internal void Open(DetailView page, Border? box, Start from)
    {
        Cancel();
        if (box is not { ActualWidth: > 0 }) return;
        _page = page;
        var fill = box.Background;
        box.Background = null;
        _restore = () => box.Background = fill;
        Launch(from, At(box), at: At(box), Theme.RadiusArt, OpenMs);
    }

    /// <summary>앨범 화면 → 카드. 카드가 보이는 자리(view)에 없으면 하지 않는다</summary>
    internal async void Return(Start from, Cover card, Rect view)
    {
        Cancel();
        if (!card.IsLoaded || card.ActualWidth < 1) return;
        var to = At(card);
        if (!Lands(to, view)) return;
        Anim.V(card).Opacity = 0;
        _restore = () => Anim.V(card).Opacity = 1;
        Launch(from, to, at: from.At, card.Radius, BackMs);
        var g = _gen;
        await Task.Delay(BackMs + 16);
        if (g == _gen) Cancel();
    }

    /// <summary>좌우로는 다 보이고, 위아래로는 가운데가 보이는지</summary>
    internal static bool Lands(Rect card, Rect view) =>
        card.Left >= view.Left - 8 && card.Right <= view.Right + 8 &&
        card.Top + card.Height / 2 > view.Top && card.Top + card.Height / 2 < view.Bottom;

    /// <param name="at">그림을 실제로 놓을 자리 — 둘 중 큰 쪽에 놓아야 줄였다 키워도 흐리지 않다</param>
    private void Launch(Start from, Rect to, Rect at, double radius, int ms)
    {
        _image = from.Image;
        var f = _flyer = new Border
        {
            Width = at.Width,
            Height = at.Height,
            Background = new ImageBrush { ImageSource = from.Image, Stretch = Stretch.UniformToFill },
        };
        Canvas.SetLeft(f, at.X);
        Canvas.SetTop(f, at.Y);
        _layer.Children.Add(f);
        Vector3 Shift(Rect r) => new((float)(r.X + r.Width / 2 - at.X - at.Width / 2), (float)(r.Y + r.Height / 2 - at.Y - at.Height / 2), 0);
        float first = (float)(from.At.Width / at.Width), last = (float)(to.Width / at.Width);
        var v = Anim.V(f);
        v.CenterPoint = new Vector3((float)at.Width / 2, (float)at.Height / 2, 0);
        v.Scale = new Vector3(first, first, 1);
        Anim.SetTranslation(f, Shift(from.At));
        // 크기를 줄여 그리면 모서리도 같이 줄어든다 → 보이는 둥글기가 from → to 로 이어지게 되돌려 준다
        void Round(double k) => f.CornerRadius = new CornerRadius((from.Radius + (radius - from.Radius) * k) / (first + (last - first) * k));
        Round(0);
        Anim.Slide(f, Shift(to), ms);
        v.StartAnimation("Scale", Anim.ScaleAnim(v.Compositor, new Vector3(last, last, 1), ms, Anim.SmoothCurve));
        Tween.Run(f, ms, Tween.Out, Round);
        _landsAt = Anim.Now + ms;
    }

    /// <summary>앨범 화면의 진짜 그림이 놓였다. 날아가는 그림이 다 앉고 화면이 떠오른 뒤에 바꾼다 (null 이면 그림이 없는 화면)</summary>
    internal async void Arrive(DetailView page, Cover? art)
    {
        if (_page != page || _flyer is not { } f) return;
        if (art == null || _image == null || Math.Abs(art.Width - f.Width) > 1 || Math.Abs(art.Height - f.Height) > 1)
        {
            Cancel(fade: true);
            return;
        }
        // 선명한 그림이 오기 전까지 카드 그림을 깔아 둔다 — 바꾸는 순간 회색 칸이 보이지 않게
        art.Seed(_image);
        Anim.V(art).Opacity = 0;
        _restore = () => Anim.V(art).Opacity = 1;
        var g = _gen;
        await Task.Delay((int)Math.Max(Anim.Medium + 40, _landsAt - Anim.Now + 16));
        if (g == _gen) Cancel(fade: true);
    }

    /// <summary>날던 그림을 치우고 가려 둔 것을 되돌린다</summary>
    internal async void Cancel(bool fade = false)
    {
        _gen++;
        var f = _flyer;
        _flyer = null;
        _page = null;
        _image = null;
        var restore = _restore;
        _restore = null;
        restore?.Invoke();
        if (f == null) return;
        if (fade && Anim.Enabled && f.IsLoaded)
        {
            Anim.Opacity(f, 0, 180);
            await Task.Delay(200);
        }
        Tween.Stop(f);
        _layer.Children.Remove(f);
    }
}
