using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>
/// 카드의 앨범아트가 그대로 커지며 앨범 · 재생목록 화면의 큰 그림 자리로 옮겨 가고, 뒤로 가면 카드 자리로 돌아간다.
/// 카드 이름도 함께 커지며 큰 제목 자리로 간다.
/// 자리를 확신할 수 없으면(그림이 아직 없음 · 늦게 옴 · 카드가 화면 밖) 아무것도 하지 않아 원래 전환만 보인다
/// </summary>
internal sealed class ArtFlight
{
    internal const int OpenMs = 720, BackMs = 600;
    /// <summary>날릴 그림을 이보다 오래 기다려야 하면 그만둔다 (뒤늦게 튀어나오지 않게)</summary>
    private const int LoadLimit = 250;

    internal sealed record Start(Cover Cover, ArtSprite.Pose At, string Url, TextBlock? Name = null, TitleSprite.Label? Title = null, float Light = 1);

    private static Cover? _offered;
    private static TextBlock? _offeredName;

    /// <summary>open 이 앨범 화면을 열면 이 그림이 날아간다 (그 안에서 바로 열 때만)</summary>
    internal static void Offer(Cover art, TextBlock? name, Action open)
    {
        (_offered, _offeredName) = (art, name);
        try { open(); }
        finally { (_offered, _offeredName) = (null, null); }
    }
    internal static Cover? Offered => _offered;
    internal static TextBlock? OfferedName => _offeredName;

    private readonly ArtSprite _sprite = new();
    private readonly TitleSprite _title;
    internal ArtFlight() => _title = new((Canvas)_sprite.Layer);
    internal FrameworkElement Layer => _sprite.Layer;
    private DetailView? _page;
    private Action? _restore, _source; // _source: 떠나온 카드 (흐려지는 화면에 그림이 두 장 보이지 않게)
    private long _landsAt;
    private int _gen;
    private double _titleTop;
    private bool _shifted;
    internal bool Flying => _sprite.Flying;
    /// <summary>
    /// 풀어 둔 그림 한 장 — 뒤로 갈 때 앨범 화면이 사라지는 바로 그 프레임에 날리기 시작한다
    /// (그때서야 풀면 두세 프레임 동안 그림도 화면도 없이 비어 보였다)
    /// </summary>
    private (string Url, LoadedImageSurface Image)? _kept;

    private async void Keep(string url, LoadedImageSurface image)
    {
        var old = _kept?.Image;
        _kept = (url, image);
        if (old == null) return;
        // 아직 날거나 흐려지는 중일 수 있다
        await Task.Delay(OpenMs + BackMs);
        old.Dispose();
    }

    /// <summary>이 화면에서 뒤로 갈 때 날릴 그림을 미리 풀어 둔다</summary>
    internal async void Prepare(DetailView page, int wait = 0)
    {
        if (page.Origin == null || !Anim.Enabled) return;
        await Task.Delay(wait);
        if (!page.IsLoaded || page.Visibility != Visibility.Visible || page.ArtCover is not { ShownUrl: { } url } art || _kept?.Url == url) return;
        var gen = _gen;
        if (await Load(url, art.ActualWidth) is not { } image) return;
        if (gen == _gen) Keep(url, image);
        else image.Dispose();
    }

    /// <summary>그림이 떠 있고 inside 안에 있을 때만 (재생 화면 안의 카드는 화면째 내려가므로 뺀다)</summary>
    internal Start? Capture(Cover? art, DependencyObject inside, TextBlock? name = null)
    {
        if (!Anim.Enabled || art is not { IsLoaded: true, ShownUrl: { } url } || art.ActualWidth < 1) return null;
        DependencyObject? up = art;
        while (up != null && up != inside) up = VisualTreeHelper.GetParent(up);
        return up == null ? null : new Start(art, _sprite.PoseOf(art, art.Radius), url, name, _title.Of(name), art.Level);
    }

    /// <summary>카드 → 앨범 화면. box 는 스켈레톤의 그림 자리 (그림이 그 위에 앉으므로 비워 둔다)</summary>
    internal async void Open(DetailView page, Border? box, Start from)
    {
        Cancel();
        if (box is not { ActualWidth: > 0 }) return;
        _page = page;
        var gen = _gen;
        // 그림을 푸는 동안 이름이 먼저 보였다 사라지지 않게 미리 비워 둔다 (날지 않게 되면 그대로 보인다)
        if (from.Title != null && page.NameBox is { } name) _restore = Hide(name);
        var image = await Load(from.Url, box.ActualWidth);
        if (gen != _gen) { image?.Dispose(); return; }
        if (image == null || !box.IsLoaded) { image?.Dispose(); Cancel(); return; }
        Keep(from.Url, image);
        Open(page, box, from, image, null);
    }

    internal void Open(DetailView page, Border box, Start from, ICompositionSurface image, LoadedImageSurface? own)
    {
        _page = page;
        _restore?.Invoke();
        var fill = box.Background;
        box.Background = null;
        _restore = () => box.Background = fill;
        if (from.Title is { } title && _title.Of(page.NameBox) is { } head)
        {
            _restore += Hide(page.NameBox!);
            _titleTop = head.Top;
            _title.Fly(title, head, OpenMs);
        }
        _sprite.Fly(image, own, from.At, _sprite.PoseOf(box, box.CornerRadius.TopLeft), OpenMs, (from.Light, 1));
        _landsAt = Anim.Now + OpenMs;
        LiftOff(from);
    }

    /// <summary>카드 그림이 날아올랐으니 떠나는 화면이 다 흐려질 때까지 카드 자리는 비워 둔다</summary>
    private async void LiftOff(Start from)
    {
        _source = Hide(from.Cover);
        if (from.Title != null && from.Name != null) _source += Hide(from.Name);
        var gen = _gen;
        await Task.Delay(MainWindow.LeaveMs + 60);
        if (gen == _gen) PutBack();
    }

    private void PutBack()
    {
        var source = _source;
        _source = null;
        source?.Invoke();
    }

    /// <summary>앨범 화면 → 카드. 카드가 보이는 자리(view)에 없으면 하지 않는다</summary>
    /// <param name="opened">들어올 때 날린 그림의 주소</param>
    internal async void Return(Start from, Cover card, TextBlock? name, Rect view, string? opened = null)
    {
        Cancel();
        if (!card.IsLoaded || card.ActualWidth < 1 || !Lands(_sprite.PoseOf(card, card.Radius).At, view)) return;
        var gen = _gen;
        var title = from.Title != null ? _title.Of(name) : null;
        // 그림을 푸는 동안에도 카드는 비워 둔다 — 그림이 카드 자리에 먼저 보였다가 큰 그림 자리로 돌아가 날아오면 순간이동처럼 보인다
        _restore = Hide(card);
        if (title != null) _restore += Hide(name!);
        var image = _kept is { } kept && (kept.Url == from.Url || kept.Url == opened) ? kept.Image : null;
        if (image == null)
        {
            image = await Load(from.Url, from.At.At.Width);
            if (gen != _gen) { image?.Dispose(); return; }
            if (image == null || !card.IsLoaded) { image?.Dispose(); Cancel(); return; }
            Keep(from.Url, image);
        }
        if (title != null) _title.Fly(from.Title!, title, BackMs);
        _sprite.Fly(image, null, from.At, _sprite.PoseOf(card, card.Radius), BackMs, (from.Light, card.Level));
        await Task.Delay(BackMs + 20);
        if (gen != _gen) return;
        // 같은 자리 · 같은 밝기라 바로 바꾼다 (겹쳐 흐리면 반투명한 두 장이 겹쳐 잠깐 밝아진다)
        Cancel();
        card.RaiseBars();
    }

    /// <summary>좌우로는 다 보이고, 위아래로는 가운데가 보이는지</summary>
    internal static bool Lands(Rect card, Rect view) =>
        card.Left >= view.Left - 8 && card.Right <= view.Right + 8 &&
        card.Top + card.Height / 2 > view.Top && card.Top + card.Height / 2 < view.Bottom;

    /// <summary>이미 받아 둔 그림을 컴포지션 그림으로 푼다. 늦거나 실패하면 null</summary>
    private async Task<LoadedImageSurface?> Load(string url, double side)
    {
        var limit = Anim.Now + LoadLimit;
        try
        {
            var bytes = await ImageCache.Get(url).WaitAsync(TimeSpan.FromMilliseconds(LoadLimit));
            var px = side * (Layer.XamlRoot?.RasterizationScale ?? 1);
            var done = new TaskCompletionSource<LoadedImageSurface?>();
            ArtLoader.Start(bytes, new Size(Math.Ceiling(px * 16 / 9), Math.Ceiling(px)), (s, status) =>
            {
                if (status == LoadedImageSourceLoadStatus.Success && Anim.Now <= limit) done.TrySetResult(s);
                else { s.Dispose(); done.TrySetResult(null); }
            });
            return await done.Task;
        }
        catch (Exception e)
        {
            Log.Warn($"앨범아트 전환 건너뜀: {e.GetType().Name}");
            return null;
        }
    }

    /// <summary>앨범 화면의 진짜 그림이 놓였다. 날아온 그림이 앉고 진짜 그림이 다 뜬 뒤에 바꾼다 (null 이면 그림이 없는 화면)</summary>
    internal async void Arrive(DetailView page, Cover? art)
    {
        if (_page != page) return;
        var to = _sprite.Target.At;
        if (!Flying || art == null || Math.Abs(art.Width - to.Width) > 1 || Math.Abs(art.Height - to.Height) > 1)
        {
            Cancel(fade: true);
            return;
        }
        _restore = Hide(art);
        if (_title.Flying && page.Heading is { } name)
        {
            _restore += Hide(name);
            if (page.HeadInfo is { } info)
            {
                // 이름이 앉을 자리와 진짜 자리가 다르면 글자 칸을 회색 자리에 맞춰 두었다가, 앉은 뒤 함께 제자리로
                info.UpdateLayout();
                if (_title.Of(name) is { } real && Math.Abs(_titleTop - real.Top) > 1)
                {
                    _shifted = true;
                    Anim.SetTranslation(info, new Vector3(0, (float)(_titleTop - real.Top), 0));
                    _restore += () => Anim.Slide(info, Vector3.Zero, 420);
                }
            }
        }
        var gen = _gen;
        var limit = Anim.Now + 1500;
        await Task.Delay((int)Math.Max(Anim.Medium, _landsAt - Anim.Now) + 20);
        while (gen == _gen && art.ShownUrl == null && Anim.Now < limit) await Task.Delay(50);
        if (gen == _gen && art.ShownUrl != null) await Task.Delay(Cover.FadeMs);
        if (gen != _gen) return;
        Cancel(fade: true);
        Prepare(page);
    }

    private static Action Hide(UIElement el)
    {
        Anim.V(el).Opacity = 0;
        return () => Anim.V(el).Opacity = 1;
    }

    /// <summary>날던 그림을 치우고 가려 둔 것을 되돌린다</summary>
    internal void Cancel(bool fade = false)
    {
        _gen++;
        _page = null;
        PutBack();
        var restore = _restore;
        _restore = null;
        restore?.Invoke();
        _sprite.Remove(fade ? 160 : 0);
        _title.Remove(fade && !_shifted ? 160 : 0);
        _shifted = false;
    }
}
