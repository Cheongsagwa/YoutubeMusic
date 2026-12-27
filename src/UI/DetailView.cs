using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>
/// 앨범 · 플레이리스트 · 아티스트 상세 화면.
/// 뒤로 가기 / 머리(아트 · 제목 · 가수 · 재생 · 셔플) / 곡 목록(유리 카드) / 아래 셸프(다른 앨범 · 싱글 · 관련 아티스트 …)
/// </summary>
public sealed partial class DetailView : ScrollPage
{
    private readonly string _browseId;
    public string BrowseId => _browseId;
    public string? Params { get; }
    /// <summary>앨범 · 플레이리스트 · 아티스트가 아닌 화면 (최신 음악 · 차트 · 분위기 및 장르 · 더보기) — 셸프 · 버튼만</summary>
    private bool Generic => Params != null || _browseId.StartsWith("FEmusic_");
    private readonly List<TrackRow> _rows = new();
    private readonly TextBlock _status = Theme.Text("", 15, FontWeights.SemiBold, Theme.Secondary);
    private readonly IconButton _back;
    private PageData? _page;
    /// <summary>100곡 넘는 목록의 나머지 (스크롤 · 재생하면서 이어 받는다 — 재생기와 함께 쓴다)</summary>
    private TrackPager? _pager;
    private StackPanel? _trackList;
    private ShelvesView.MoreSentinel? _sentinel;
    private readonly HashSet<string> _known = new();
    public event Action? BackRequested;
    /// <summary>재생목록 · 앨범 아트가 정해짐 → 창 배경을 그 아트 블러로 (아티스트 화면은 없음)</summary>
    public event Action? ArtReady;
    public string? Art { get; private set; }

    /// <summary>이 카드를 누르면 바로 재생하는 대신 상세 화면을 여는지</summary>
    public static bool Opens(Card c) =>
        c.BrowseId != null && c.VideoId == null && (c.PageType switch
        {
            "MUSIC_PAGE_TYPE_ALBUM" or "MUSIC_PAGE_TYPE_ARTIST" or "MUSIC_PAGE_TYPE_PLAYLIST" => true,
            null => c.BrowseId.StartsWith("MPRE") || c.BrowseId.StartsWith("UC") || c.BrowseId.StartsWith("VL"),
            _ => false,
        });

    public DetailView(string browseId, string? @params = null)
    {
        _browseId = browseId;
        Params = @params;
        var back = _back = new IconButton(40)
        {
            Content = Theme.Icon(Icons.ChevronLeft, 24, Colors.White, stroke: true, strokeWidth: 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(Left - 12, 8, 0, 0),
        };
        Scroller.AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, _) => RestoreOffset = 0), true);
        Tip.Set(back, "뒤로");
        back.Click += () => BackRequested?.Invoke();
        Body.Children.Add(back);
        _status.Margin = new Thickness(Left, 24, 0, 0);
        Body.Children.Add(_status);

        var p = PlayerService.Instance;
        Anim.WhileLoaded(this, () =>
        {
            p.TrackChanged += MarkCurrent;
            TrackMenu.PlaylistEdited += OnPlaylistEdited;
            TrackMenu.PlaylistDeleted += OnPlaylistDeleted;
            MarkCurrent();
        }, () =>
        {
            p.TrackChanged -= MarkCurrent;
            TrackMenu.PlaylistEdited -= OnPlaylistEdited;
            TrackMenu.PlaylistDeleted -= OnPlaylistDeleted;
        });
        Unloaded += (_, _) => { if (!IsLoaded && _pager != null) _pager.Loaded -= OnMoreTracks; };
    }

    private FrameworkElement? _skel;
    /// <summary>스켈레톤의 큰 그림 자리 · 다 받은 뒤의 큰 그림 (앨범 · 재생목록) · 눌러서 들어온 카드의 그림</summary>
    internal Border? ArtBox { get; private set; }
    internal Cover? ArtCover { get; private set; }
    internal WeakReference<Cover>? Origin { get; set; }
    /// <summary>카드 이름 — 스켈레톤에 큰 제목으로 미리 놓아 자리를 잡는다 (NameBox). 다 받은 뒤의 큰 제목은 Heading</summary>
    internal WeakReference<TextBlock>? OriginName { get; set; }
    internal string? OriginTitle { get; set; }
    internal TextBlock? NameBox { get; private set; }
    internal TextBlock? Heading { get; private set; }
    private static TextBlock BigName(string text)
    {
        var title = Theme.Text(text, 32, FontWeights.ExtraBold, Theme.OnSurface, 2);
        title.TextAlignment = TextAlignment.Center;
        title.HorizontalAlignment = HorizontalAlignment.Center;
        return title;
    }
    private static TextBlock ArtistName(string text)
    {
        var title = Theme.Text(text, 48, FontWeights.ExtraBold, Theme.OnSurface, 2);
        title.LineHeight = 56;
        return title;
    }
    /// <summary>아티스트 화면의 글자 칸 — 소개가 없으면 회색 자리와 높이가 달라, 이름이 앉은 뒤 이 칸을 함께 옮긴다</summary>
    internal FrameworkElement? HeadInfo { get; private set; }
    /// <summary>그 카드의 그림 주소 — 스켈레톤의 그림 자리를 처음부터 맞는 모양으로 잡는다</summary>
    internal string? OriginUrl { get; set; }
    private static bool IsWide(string? url) => url?.Contains("ytimg.com") == true;
    /// <summary>큰 그림이 놓임 (그림이 없는 화면이거나 실패하면 null)</summary>
    internal event Action<Cover?>? ArtPlaced;
    /// <summary>앨범 · 재생목록 화면이나 아티스트 화면이 될 주소인지</summary>
    internal static bool HasBigArt(string browseId) => browseId.StartsWith("MPRE") || browseId.StartsWith("VL") || IsArtist(browseId);
    private static bool IsArtist(string browseId) => browseId.StartsWith("UC");

    /// <summary>스켈레톤을 치우고 상태 글자를 다시 쓸 수 있게</summary>
    private void Unskel()
    {
        if (_skel != null) Skeleton.Leave(Body, _skel, this);
        _skel = null;
        _status.Visibility = Visibility.Visible;
    }

    private void Failed(Exception e)
    {
        ArtPlaced?.Invoke(null);
        Unskel();
        Body.Children.Remove(_status);
        Body.Children.Add(Notice.Retry(Notice.Say("불러오지 못함", e), () =>
        {
            for (var i = Body.Children.Count - 1; i >= 0; i--)
                if (Body.Children[i] != _back) Body.Children.RemoveAt(i);
            Load();
        }, new Thickness(Left, 24, 0, 0)));
    }

    internal double RestoreOffset;
    internal double SavedOffset => RestoreOffset > 0 ? RestoreOffset : Scroller.VerticalOffset;
    private void RestoreScroll()
    {
        if (RestoreOffset <= 0) return;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () =>
        {
            if (RestoreOffset <= 0 || !IsLoaded) return;
            UpdateLayout();
            var target = RestoreOffset;
            while (Scroller.ScrollableHeight + 1 < target && _pager is { HasMore: true } pager)
            {
                var before = Scroller.ScrollableHeight;
                await pager.Next();
                if (!IsLoaded || Visibility != Visibility.Visible || RestoreOffset != target) return;
                UpdateLayout();
                if (Scroller.ScrollableHeight <= before) break;
            }
            if (RestoreOffset > 0) Scroller.ChangeView(null, Math.Min(target, Scroller.ScrollableHeight), null, true);
            RestoreOffset = 0;
        });
    }

    public async void Load()
    {
        // 회색 자리 (스켈레톤)
        _status.Visibility = Visibility.Collapsed;
        Border? box = null;
        var named = !string.IsNullOrWhiteSpace(OriginTitle);
        if (Generic) _skel = Skeleton.Page(PageShape.Get(_browseId, Params));
        else if (IsArtist(_browseId)) _skel = Skeleton.Artist(out box, NameBox = named ? ArtistName(OriginTitle!) : null);
        else _skel = Skeleton.Detail(Left, Right, out box, wide: IsWide(OriginUrl), album: _browseId.StartsWith("MPRE"),
            name: NameBox = named ? BigName(OriginTitle!) : null);
        ArtBox = box;
        Body.Children.Add(_skel);
        if (Generic)
        {
            LoadGeneric();
            return;
        }
        try
        {
            var page = await InnerTube.Instance.BrowsePage(_browseId);
            _page = page;
            if (page.Kind != PageKind.Artist && page.Thumb != null)
            {
                Art = page.Thumb;
                ArtReady?.Invoke();
            }
            foreach (var t in page.Tracks) _known.Add(t.VideoId);
            if (page.TracksContinuation != null)
            {
                _pager = new TrackPager(page.TracksContinuation, page.Thumb);
                _pager.Loaded += OnMoreTracks;
            }
            Body.Children.Remove(_status);
            Unskel();
            if (page.Title.Length == 0 && page.Tracks.Count == 0 && page.Shelves.Count == 0)
            {
                _status.Text = "표시할 내용 없음";
                Body.Children.Add(_status);
                ArtPlaced?.Invoke(null);
                return;
            }
            if (page.Kind != PageKind.Artist)
            {
                // 앨범 · 플레이리스트: pear(YT Music) 처럼 왼쪽 가운데 정렬 머리 + 오른쪽 곡 목록 카드
                var two = BuildTwoColumn(page);
                Body.Children.Add(two);
                Anim.Fill(two);
                ArtPlaced?.Invoke(ArtCover);
            }
            else
            {
                var head = BuildHeader(page);
                Body.Children.Add(head);
                Anim.Fill(HeadInfo!);
                ArtPlaced?.Invoke(ArtCover);
            }
            if (page.Kind == PageKind.Artist && page.Tracks.Count > 0)
            {
                var list = BuildArtistTop(page);
                Body.Children.Add(list);
                Anim.Fill(list, 60);
            }
            var delay = 105;
            foreach (var s in page.Shelves)
            {
                var shelf = ShelvesView.BuildShelf(s);
                if (s == _topAlbums) { _albumShelf = shelf; HideDoubledShelf(); }
                // 두 칸 화면에선 곡 목록과 같은 줄에 맞춘다
                if (page.Kind != PageKind.Artist) shelf.Margin = new Thickness(-Left, 0, 0, 0);
                Body.Children.Add(shelf);
                Anim.Fill(shelf, delay);
                delay = Math.Min(delay + 45, 180);
            }
            Body.Children.Add(BottomSpace());
            RestoreScroll();
            MarkCurrent();
        }
        catch (Exception e)
        {
            Log.Error("상세 화면 불러오기 실패", e);
            Failed(e);
        }
    }

    private async void LoadGeneric()
    {
        try
        {
            var data = await InnerTube.Instance.Home(_browseId, Params);
            Body.Children.Remove(_status);
            Unskel();
            if (data.Title != null)
            {
                var t = Theme.Text(data.Title, 36, FontWeights.ExtraBold, Theme.OnSurface);
                t.Margin = new Thickness(Left, 8, Right, 0);
                Body.Children.Add(t);
                Anim.Fill(t);
            }
            if (data.Buttons.Count > 0)
            {
                var b = ShelvesView.BuildButtons(data.Buttons);
                Body.Children.Add(b);
                Anim.Fill(b, 45);
            }
            var delay = 60;
            foreach (var s in data.Shelves)
            {
                var shelf = ShelvesView.BuildShelf(s);
                Body.Children.Add(shelf);
                Anim.Fill(shelf, delay);
                delay = Math.Min(delay + 45, 180);
            }
            if (data.Shelves.Count == 0 && data.Buttons.Count == 0)
            {
                _status.Text = "표시할 내용 없음";
                Body.Children.Add(_status);
            }
            Body.Children.Add(BottomSpace());
            RestoreScroll();
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => PageShape.Remember(_browseId, Params, data));
        }
        catch (Exception e)
        {
            Log.Error("화면 불러오기 실패", e);
            Failed(e);
        }
    }

    /// <summary>머리 — 왼쪽 큰 아트(아티스트는 동그라미), 오른쪽 종류 · 제목 · 가수 · 곡 수 · 설명 · 버튼</summary>
    private FrameworkElement BuildHeader(PageData page)
    {
        var artist = page.Kind == PageKind.Artist;
        var g = new Grid { Margin = new Thickness(Left, 16, Right, 8), ColumnSpacing = 32 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var size = artist ? 220 : 240;
        // 누른 사진이 그대로 커져 앉는다 — 화면 사진(넓은 배너)으로 바꾸면 앉자마자 다른 그림이 된다
        var art = ArtCover = new Cover(artist ? OriginUrl ?? page.Thumb : page.Thumb, size, size, size, artist ? size / 2.0 : 22) { VerticalAlignment = VerticalAlignment.Top };
        g.Children.Add(art);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 6, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        // 앨범 · 플레이리스트는 YT Music 부제목('앨범 • 2023', 'EP • 2024') 그대로, 아티스트는 구독자 수 앞에 '아티스트'
        var sub = artist ? (page.Subtitle == null ? "아티스트" : $"아티스트 • {page.Subtitle}")
            : page.Subtitle ?? (page.Kind == PageKind.Album ? "앨범" : "플레이리스트");
        info.Children.Add(Theme.Text(sub, 15, FontWeights.SemiBold, Theme.Secondary));
        var title = ArtistName(page.Title);
        if (!artist) (title.FontSize, title.LineHeight) = (40, 48);
        info.Children.Add(Heading = title);
        HeadInfo = info;

        if (page.Strapline != null)
        {
            var strap = Theme.Text(page.Strapline, 18, FontWeights.Bold, Theme.OnSurface);
            if (page.StraplineId != null)
            {
                var link = new Border { Background = new SolidColorBrush(Colors.Transparent), HorizontalAlignment = HorizontalAlignment.Left, Child = strap };
                link.PointerEntered += (_, _) => strap.TextDecorations = Windows.UI.Text.TextDecorations.Underline;
                link.PointerExited += (_, _) => strap.TextDecorations = Windows.UI.Text.TextDecorations.None;
                Anim.Hand(link);
                link.Tapped += (_, _) => App.MainWin?.OpenBrowse(page.StraplineId);
                info.Children.Add(link);
            }
            else info.Children.Add(strap);
        }
        if (page.SecondSubtitle != null) info.Children.Add(Theme.Text(page.SecondSubtitle, 14, FontWeights.Normal, Theme.Secondary));
        if (page.Description != null)
        {
            var d = Theme.Text(page.Description, 14, FontWeights.Normal, Theme.Secondary, 3);
            d.Margin = new Thickness(0, 4, 0, 0);
            info.Children.Add(d);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 14, 0, 0) };
        var canPlay = page.Tracks.Count > 0 || page.PlayPlaylistId != null;
        if (canPlay)
        {
            buttons.Children.Add(Pill("재생", true, () => PlayAll(false), c => Theme.Icon(Icons.Play, 20, c)));
            if (page.Tracks.Count > 1)
                buttons.Children.Add(Pill("셔플", false, () => PlayAll(true), c => Theme.Icon(Icons.Shuffle, 20, c, stroke: true)));
        }
        if (page.RadioPlaylistId is { } radio)
            buttons.Children.Add(Pill("라디오", false, () => PlayPlaylist(radio, $"{page.Title} 라디오"), c => Theme.Icon(Icons.Radio, 20, c, stroke: true)));
        if (page.ChannelId is { } channel) buttons.Children.Add(SubscribeButton(channel, page.Subscribed));
        if (page.Menu != null)
        {
            FrameworkElement? moreBtn = null;
            moreBtn = Circle(44, false, Icons.More, false, "더보기", () =>
                TrackMenu.ShowCard(moreBtn!, AsCard(page), moreBtn!.TransformToVisual(null).TransformPoint(new Point(-110, 50))));
            buttons.Children.Add(moreBtn);
        }
        if (buttons.Children.Count > 0) info.Children.Add(buttons);

        Grid.SetColumn(info, 1);
        g.Children.Add(info);
        return g;
    }

    /// <summary>
    /// 앨범 · 플레이리스트 화면 — 왼쪽 칸(아트 · 제목 32 · 만든 사람 · 정보 · 셔플 / ▶ / 링크) 가운데 정렬,
    /// 오른쪽 칸은 둥근 카드 안의 곡 목록. 왼쪽 칸은 고정이고 오른쪽 칸만 스크롤한다
    /// </summary>
    private FrameworkElement BuildTwoColumn(PageData page)
    {
        var g = new Grid { Margin = new Thickness(0, 56, Right, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 760 });

        var left = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40, 0, 0) };
        // 동영상 썸네일(ytimg)로 된 플레이리스트 표지는 16:9, 나머지는 정사각
        var wide = IsWide(page.Thumb);
        var art = new Cover(page.Thumb, 264, wide ? 148 : 264, 264, Theme.RadiusArt) { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
        ArtCover = art;
        left.Children.Add(art);
        left.Children.Add(Heading = BigName(page.Title));

        if (page.Strapline != null)
        {
            var who = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Background = new SolidColorBrush(Colors.Transparent) };
            if (page.StraplineThumb != null)
                who.Children.Add(new Cover(page.StraplineThumb, 24, 24, 24, 12, shimmer: false));
            var name = Theme.Text(page.Strapline, 14, FontWeights.SemiBold, Theme.OnSurface);
            name.VerticalAlignment = VerticalAlignment.Center;
            who.Children.Add(name);
            if (page.StraplineId != null)
            {
                who.PointerEntered += (_, _) => name.TextDecorations = Windows.UI.Text.TextDecorations.Underline;
                who.PointerExited += (_, _) => name.TextDecorations = Windows.UI.Text.TextDecorations.None;
                Anim.Hand(who);
                who.Tapped += (_, _) => App.MainWin?.OpenBrowse(page.StraplineId);
            }
            left.Children.Add(who);
        }
        foreach (var line in new[] { page.Subtitle, page.SecondSubtitle })
        {
            if (line == null) continue;
            var t = Theme.Text(line, 14, FontWeights.Normal, Theme.Secondary);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.Margin = new Thickness(0, -4, 0, 0);
            left.Children.Add(t);
            if (line == page.SecondSubtitle) _countLine = t;
        }

        // 수정하는 동안 [취소] [완료] 로 바뀌어도 아래 소개가 움직이지 않게 높이를 잡아 둔다
        _buttons = new Grid { Height = 64, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        _buttons.Children.Add(HeadButtons(page));
        left.Children.Add(_buttons);
        if (page.Description != null)
        {
            var d = Theme.Text(page.Description, 14, FontWeights.Normal, Theme.Secondary, 4);
            d.TextAlignment = TextAlignment.Center;
            d.Margin = new Thickness(0, 12, 0, 0);
            left.Children.Add(d);
        }
        PinSide(left);

        if (page.Tracks.Count > 0)
        {
            var list = new StackPanel();
            var album = page.Kind == PageKind.Album;
            for (var i = 0; i < page.Tracks.Count; i++)
            {
                var idx = i;
                var t = page.Tracks[i];
                // 앨범은 번호, 부제는 SubtitleFor (화면이 이미 말해 주는 가수는 줄마다 되풀이하지 않는다)
                var r = new TrackRow(t, divider: i < page.Tracks.Count - 1, subtitle: SubtitleFor(page, t),
                    number: album ? i + 1 : null);
                r.Click += row => PlayRow(page, row, idx);
                _rows.Add(r);
                list.Children.Add(r);
            }
            _trackList = list;
            if (_pager is { HasMore: true } pg) list.Children.Add(_sentinel = new ShelvesView.MoreSentinel(pg));
            var card = new Border
            {
                CornerRadius = new CornerRadius(Theme.RadiusCard),
                Background = Theme.B(Color.FromArgb(20, 255, 255, 255)),
                Padding = new Thickness(12, 8, 12, 8),
                Child = list,
                Margin = new Thickness(0, 24, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            g.Children.Add(card);
            // 앨범은 곡이 적고 순서에 뜻이 있어 두지 않는다
            if (!album && page.Tracks.Count > 1) g.Children.Add(_findBar = FindBar());
        }
        return g;
    }

    /// <summary>
    /// 머리 버튼: (보관함 저장) · 셔플 · ▶(64 흰 동그라미) · (수정) · ⋮ — 자주 누르는 것만 밖에, 다운로드 · 모두 좋아요 · 공유는 ⋮ 안으로.
    /// 수정은 고칠 수 있는 재생목록에만 — 큰 버튼 좌우로 두 개씩 놓인다
    /// </summary>
    private FrameworkElement HeadButtons(PageData page)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        // 보관함에 저장 (+ ↔ ✓) — YT 머리 버튼 그대로. 수정 뒤에 다시 그려도 누른 상태가 남게 한 번만 만든다
        if (page.LibraryToggle is { } lib)
        {
            _library ??= LibraryButton(page, lib);
            buttons.Children.Add(_library);
        }
        if (page.Tracks.Count > 1) buttons.Children.Add(Circle(40, false, Icons.Shuffle, true, "셔플", () => PlayAll(true)));
        if (page.Tracks.Count > 0) buttons.Children.Add(Circle(64, true, Icons.Play, false, "재생", () => PlayAll(false)));
        if (CanEdit(page))
        {
            FrameworkElement? pencil = null;
            pencil = Circle(40, false, Icons.Pencil, true, "수정", () => BeginEdit(pencil!));
            buttons.Children.Add(pencil);
        }
        FrameworkElement? moreBtn = null;
        moreBtn = Circle(40, false, Icons.More, false, "더보기", () =>
            TrackMenu.ShowCard(moreBtn!, AsCard(page), moreBtn!.TransformToVisual(null).TransformPoint(new Point(-112, 46)), PageRows(page, moreBtn!)));
        buttons.Children.Add(moreBtn);
        return buttons;
    }

    /// <summary>뒤로 가기와 왼쪽 칸을 스크롤 밖에 고정한다 — 창이 낮아 넘칠 때만 자기 혼자 스크롤, 아니면 휠은 곡 목록으로</summary>
    private void PinSide(FrameworkElement side)
    {
        const double width = 360, gap = 48;
        Body.Children.Remove(_back);
        var stack = new StackPanel();
        stack.Children.Add(_back);
        stack.Children.Add(new Border { Width = width, Margin = new Thickness(Left, 8, 0, 0), Child = side });
        var sv = new ScrollViewer
        {
            Content = stack,
            Width = Left + width,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, TopInset, 0, Theme.BarHeight + Theme.FloatGap * 2),
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Disabled,
        };
        _ = new WheelMotion(sv);
        sv.AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            if (sv.ScrollableHeight > 0) return;
            var properties = e.GetCurrentPoint(sv).Properties;
            if (properties.IsHorizontalMouseWheel || e.KeyModifiers != Windows.System.VirtualKeyModifiers.None) return;
            int delta = properties.MouseWheelDelta;
            if (delta % 120 != 0 || !Wheel.Scroll(delta))
            {
                Wheel.Stop();
                Scroller.ChangeView(null, Scroller.VerticalOffset - delta, null);
            }
        }), true);
        Children.Add(sv);
        Anim.Fill(side);
        Body.Margin = new Thickness(Left + width + gap, 0, 0, 0);
    }

    /// <summary>머리 ⋮ 에만 들어가는 줄 — 목록 전체 다운로드 · 오프라인 저장 · 모두 좋아요 (공유는 카드 메뉴에 이미 있다)</summary>
    private List<(int, string, string, Action, bool)> PageRows(PageData page, FrameworkElement at)
    {
        var rows = new List<(int, string, string, Action, bool)>();
        if (page.Tracks.Count > 0)
        {
            rows.Add((32, "오프라인 저장", Icons.Download, () => TrackMenu.SaveOffline(page.Tracks), false));
            rows.Add((33, "다운로드", Icons.Download, () => TrackMenu.DownloadAll(page.Tracks), false));
        }
        if (page.Tracks.Count > 1) rows.Add((31, "모두 좋아요 · 싫어요", Icons.ThumbUp, () => RateAllMenu(at, page), true));
        return rows;
    }

    /// <summary>pear album-actions — 이 목록의 곡 전부에 좋아요 · 싫어요를 누르거나 취소한다</summary>
    private static void RateAllMenu(FrameworkElement at, PageData page)
    {
        var m = new OneMenu(width: 280);
        m.Header($"곡 {page.Tracks.Count}개 모두");
        m.Item("모두 좋아요", Icons.ThumbUp, () => RateAll(page, true, "좋아요"));
        m.Item("모두 좋아요 취소", Icons.ThumbUp, () => RateAll(page, null, "좋아요 취소"));
        m.Item("모두 싫어요", Icons.ThumbDown, () => RateAll(page, false, "싫어요"));
        m.Item("모두 싫어요 취소", Icons.ThumbDown, () => RateAll(page, null, "싫어요 취소"));
        m.Show(at);
    }

    private static async void RateAll(PageData page, bool? like, string what)
    {
        if (!Auth.IsLoggedIn) { Toast.NeedLogin(); return; }
        var list = page.Tracks.ToList();
        Toast.Show($"{list.Count}곡 {what} 중…");
        var ok = 0;
        foreach (var t in list)
        {
            try { if (await InnerTube.Instance.Rate(t.VideoId, like)) ok++; }
            catch (Exception e) { Log.Warn($"모두 {what} 실패: {t.Title} {e.Message}"); }
            await Task.Delay(120); // 너무 빨리 보내면 YT 가 막는다
        }
        Toast.Show(ok == list.Count ? $"{ok}곡 모두 {what}" : $"{ok}/{list.Count}곡 {what}");
    }

    /// <summary>이 화면을 카드처럼 (⋮ 메뉴 · 공유 · 재생에 쓴다)</summary>
    private Card AsCard(PageData page) =>
        new(page.Title, page.Subtitle ?? "", page.Thumb, false, null, page.AudioPlaylistId, _browseId,
            page.Kind == PageKind.Album ? "MUSIC_PAGE_TYPE_ALBUM" : page.Kind == PageKind.Artist ? "MUSIC_PAGE_TYPE_ARTIST" : "MUSIC_PAGE_TYPE_PLAYLIST")
        { Menu = page.Menu };

    /// <summary>'보관함에 저장' 동그라미 — 누르면 YT 동작을 보내고 + ↔ ✓ 로 바뀐다</summary>
    private FrameworkElement LibraryButton(PageData page, YtMenuItem lib)
    {
        var on = lib.Toggled;
        var b = new IconButton(40);
        void Draw()
        {
            var g = new Grid();
            g.Children.Add(SmoothShape.Disc(40, Theme.Chip));
            g.Children.Add(Theme.Icon(on ? Icons.LibrarySaved : Icons.LibraryAdd, 20, Colors.White, stroke: true, strokeWidth: 2));
            b.Content = g;
        }
        Draw();
        Tip.Set(b, on ? (lib.ToggledText ?? "보관함에서 삭제") : lib.Text);
        b.Click += async () =>
        {
            var ep = on ? lib.ToggledEndpoint ?? lib.Endpoint : lib.Endpoint;
            var ok = await TrackMenu.RunEndpoint(ep, on ? "보관함에서 삭제" : "보관함에 추가", b, AsCard(page));
            if (!ok) return;
            on = !on;
            Draw();
            Anim.V(b.Content!).Scale = new Vector3(0.7f, 0.7f, 1);
            Anim.Scale(b.Content!, 1f);
        };
        return b;
    }

    private static FrameworkElement Circle(double size, bool primary, string icon, bool stroke, string tip, Action click)
    {
        var b = new IconButton(size);
        var grid = new Grid();
        grid.Children.Add(SmoothShape.Disc(size, primary ? Colors.White : Theme.Chip));
        grid.Children.Add(Theme.Icon(icon, primary ? 30 : 20, primary ? Colors.Black : Colors.White, stroke: stroke, strokeWidth: 2));
        b.Content = grid;
        if (primary) b.HoverBrush = new SolidColorBrush(Colors.Transparent);
        Tip.Set(b, tip);
        b.Click += click;
        return b;
    }

    /// <summary>구독 알약 — 구독 전엔 흰 바탕, 구독 중이면 반투명 칩 (YT Music 아티스트 머리)</summary>
    private FrameworkElement SubscribeButton(string channelId, bool subscribed)
    {
        var holder = new Grid();
        void Draw()
        {
            holder.Children.Clear();
            holder.Children.Add(Pill(subscribed ? "구독중" : "구독", !subscribed, async () =>
            {
                if (!Auth.IsLoggedIn) { Toast.NeedLogin(); return; }
                var ok = false;
                try { ok = await InnerTube.Instance.Subscribe(channelId, !subscribed); }
                catch (Exception e) { Log.Warn($"구독 실패: {e.Message}"); }
                if (!ok) { Toast.Show(subscribed ? "구독을 취소하지 못함" : "구독하지 못함"); return; }
                subscribed = !subscribed;
                Toast.Show(subscribed ? "구독 완료" : "구독 취소됨");
                Draw();
            }, c => Theme.Icon(subscribed ? Icons.LibrarySaved : Icons.Person, 20, c, stroke: true)));
        }
        Draw();
        return holder;
    }

    /// <summary>알약 버튼 44px — 주 버튼은 흰 바탕 검은 글씨, 나머지는 반투명 칩</summary>
    private static FrameworkElement Pill(string text, bool primary, Action click, Func<Color, FrameworkElement> icon)
    {
        var fg = primary ? Colors.Black : Colors.White;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(icon(fg));
        var label = Theme.Text(text, 15, FontWeights.Bold, fg);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        var idle = primary ? Colors.White : Theme.Chip;
        var hover = primary ? Color.FromArgb(255, 230, 230, 232) : Theme.ChipHover;
        var b = new Border
        {
            Height = 44,
            CornerRadius = new CornerRadius(22),
            Padding = new Thickness(20, 0, 24, 0),
            Background = Theme.B(idle),
            Child = row,
        };
        SmoothShape.Pill(b, idle, hover);
        Anim.Pressable(b);
        b.Tapped += (_, _) => click();
        return b;
    }

    // ── 아티스트 화면 위쪽: 왼쪽 인기곡, 오른쪽 앨범 네 장 (높이가 같다) ──
    private Shelf? _topAlbums;
    private FrameworkElement? _albumShelf;
    private bool _albumsBeside;
    internal const double TopGap = 16, BesideMin = 800;

    /// <summary>인기곡 옆에 놓을 앨범 셸프 — 앨범 · 싱글 카드가 두 장 이상인 첫 셸프 (곡이 하나뿐이면 판이 낮아 못 놓는다)</summary>
    internal static Shelf? TopAlbums(PageData page) =>
        page.Tracks.Count < 2 ? null : page.Shelves.FirstOrDefault(s =>
            s.Items.Count >= 2 && s.Items.Take(TopCount(page, s)).All(c => c.BrowseId?.StartsWith("MPRE") == true && Opens(c)));
    /// <summary>옆에 놓는 장수 — 네 장(두 줄), 앨범이나 곡이 모자라면 두 장(한 줄)</summary>
    internal static int TopCount(PageData page, Shelf shelf) => page.Tracks.Count >= 4 && shelf.Items.Count >= 4 ? 4 : 2;
    private int _topCount;

    /// <summary>옆에 다 나온 앨범을 아래에서 또 보이지 않게 — 더 볼 곳이 없는 앨범이 남으면 그대로 둔다</summary>
    private void HideDoubledShelf()
    {
        if (_albumShelf == null || _topAlbums == null) return;
        var doubled = _albumsBeside && (_topAlbums.MoreBrowseId != null || _topAlbums.Items.Count == _topCount);
        _albumShelf.Visibility = doubled ? Visibility.Collapsed : Visibility.Visible;
    }

    private FrameworkElement BuildArtistTop(PageData page)
    {
        _topAlbums = TopAlbums(page);
        // 옆에 놓을 게 없으면 곡을 폭에 맞춰 두 줄로 (기록 화면과 같게) — 한 줄로 길게 늘어나지 않는다
        var songs = BuildTracks(page, columns: _topAlbums == null);
        songs.Margin = new Thickness(0);
        songs.MaxWidth = double.PositiveInfinity;
        songs.HorizontalAlignment = HorizontalAlignment.Stretch;
        var g = new Grid { Margin = new Thickness(Left, 24, Right, 0), ColumnSpacing = TopGap };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        g.Children.Add(songs);
        if (_topAlbums is not { } shelf) { g.ColumnSpacing = 0; return g; }
        var albums = BuildTopAlbums(shelf, page.Tracks.Count * 68 + 16, _topCount = TopCount(page, shelf));
        Grid.SetColumn(albums, 1);
        g.Children.Add(albums);
        void Fit(double width)
        {
            _albumsBeside = width >= BesideMin;
            g.ColumnSpacing = _albumsBeside ? TopGap : 0;
            g.ColumnDefinitions[1].Width = _albumsBeside ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            albums.Visibility = _albumsBeside ? Visibility.Visible : Visibility.Collapsed;
            HideDoubledShelf();
        }
        Fit(Body.ActualWidth - Left - Right);
        g.SizeChanged += (_, e) => { if (e.NewSize.Width >= BesideMin != _albumsBeside) Fit(e.NewSize.Width); };
        return g;
    }

    /// <param name="height">왼쪽 인기곡 판의 높이 — 줄들이 이 높이를 나눠 가진다</param>
    private static FrameworkElement BuildTopAlbums(Shelf shelf, double height, int count)
    {
        var box = new StackPanel { Spacing = 12 };
        box.Children.Add(TopHead(shelf.Title, shelf.MoreBrowseId is { } more ? () => App.MainWin?.OpenBrowse(more, shelf.MoreParams) : null));
        var g = new Grid { Height = height, ColumnSpacing = 12, RowSpacing = 12 };
        // 두 장은 판이 낮으면 옆으로, 높으면 위아래로 — 카드 높이가 네 장일 때와 비슷하게
        bool two = count == 2, tall = height >= 4 * 68;
        for (var i = 0; i < 2; i++)
        {
            if (!(two && tall) || i == 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (!two || tall || i == 0) g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        }
        for (var i = 0; i < count; i++)
        {
            var tile = AlbumTile(shelf.Items[i], two && !tall ? height : (height - 12) / 2, two && !tall ? 160 : 120);
            Grid.SetRow(tile, two && tall ? i : i / 2);
            Grid.SetColumn(tile, two && tall ? 0 : i % 2);
            g.Children.Add(tile);
        }
        box.Children.Add(g);
        return box;
    }

    /// <summary>앨범 한 장 — 위에 그림, 아래에 이름 · 종류. 마우스를 올리면 오른쪽 위에 재생</summary>
    private static FrameworkElement AlbumTile(Card c, double height, double largest)
    {
        const double pad = 14;
        var size = Math.Clamp(height - pad * 2 - 52, 48, largest);
        var g = new ClickGrid { Background = new SolidColorBrush(Colors.Transparent) };
        var radius = new CornerRadius(Theme.RadiusCard);
        g.Children.Add(new Border { CornerRadius = radius, Background = Theme.B(Color.FromArgb(14, 255, 255, 255)) });
        var hover = new Border { CornerRadius = radius, Background = Theme.B(Theme.Chip) };
        Anim.V(hover).Opacity = 0;
        g.Children.Add(hover);
        var art = new Cover(c.Thumb, size, size, (int)size, 12, Color.FromArgb(20, 255, 255, 255))
        { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(pad, pad, 0, 0) };
        art.FollowSource(c.PlaylistId, c.BrowseId);
        g.Children.Add(art);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Spacing = 2, Margin = new Thickness(pad, 0, pad, pad) };
        var name = Theme.Text(c.Title, 14, FontWeights.Bold, Theme.OnSurface);
        text.Children.Add(name);
        if (c.Subtitle.Length > 0) text.Children.Add(Theme.Text(c.Subtitle, 14, FontWeights.Normal, Theme.Secondary));
        g.Children.Add(text);
        var play = new IconButton(40) { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 10, 0) };
        play.Content = Theme.Icon(Icons.Play, 22, Colors.White);
        Tip.Set(play, "재생");
        play.Click += () => Play.Card(c with { PageType = "play" });
        Anim.V(play).Opacity = 0;
        play.IsHitTestVisible = false;
        g.Children.Add(play);
        g.PointerEntered += (_, _) => { Anim.Opacity(hover, 1, 160); Anim.Opacity(play, 1, 160); play.IsHitTestVisible = true; };
        g.PointerExited += (_, _) => { Anim.Opacity(hover, 0, 240); Anim.Opacity(play, 0, 200); play.IsHitTestVisible = false; };
        g.Tapped += (_, _) => ArtFlight.Offer(art, name, () => Play.Card(c));
        g.RightTapped += (_, e) => { e.Handled = true; TrackMenu.ShowCard(g, c, e.GetPosition(null)); };
        return g;
    }

    /// <summary>위쪽 두 칸의 제목 줄 — 버튼이 없어도 높이가 같아 아래 판이 나란하다</summary>
    private static Grid TopHead(string title, Action? all)
    {
        var head = new Grid { Height = 40 };
        var t = Theme.Text(title, Theme.Heading, FontWeights.ExtraBold, Theme.OnSurface);
        t.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(t);
        if (all == null) return head;
        t.Margin = new Thickness(0, 0, 104, 0);
        var b = new Border
        {
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14, 0, 14, 0),
            Background = Theme.B(Theme.Chip),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = Theme.Text("모두 보기", 14, FontWeights.SemiBold, Theme.OnSurface),
        };
        ((TextBlock)b.Child).VerticalAlignment = VerticalAlignment.Center;
        Anim.FadeBg(b);
        b.PointerEntered += (_, _) => b.Background = Theme.B(Theme.ChipHover);
        b.PointerExited += (_, _) => b.Background = Theme.B(Theme.Chip);
        Anim.Pressable(b);
        b.Tapped += (_, _) => all();
        head.Children.Add(b);
        return head;
    }

    /// <summary>곡 목록 — 제목(아티스트 페이지의 '노래' · 모두 보기) + 유리 카드 안의 줄들</summary>
    private FrameworkElement BuildTracks(PageData page, bool columns = false)
    {
        var box = new StackPanel { Margin = new Thickness(Left, 24, Right, 0), Spacing = 12, MaxWidth = 1100 + Left, HorizontalAlignment = HorizontalAlignment.Left };
        if (page.Kind == PageKind.Artist)
            box.Children.Add(TopHead(page.TracksTitle ?? "노래", page.TracksMoreId is { } more ? () => App.MainWin?.OpenBrowse(more) : null));
        Panel list = columns ? new TrackColumns() : new StackPanel();
        for (var i = 0; i < page.Tracks.Count; i++)
        {
            var idx = i;
            var r = new TrackRow(page.Tracks[i], divider: !columns && i < page.Tracks.Count - 1, subtitle: SubtitleFor(page, page.Tracks[i]));
            r.Click += row => PlayFrom(page, page.Tracks, IndexOf(page, row.Track, idx));
            _rows.Add(r);
            list.Children.Add(r);
        }
        box.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(Theme.RadiusCard),
            Background = Theme.B(Color.FromArgb(14, 255, 255, 255)),
            Padding = new Thickness(8),
            Child = list,
        });
        return box;
    }

    private void PlayAll(bool shuffle)
    {
        var page = _page;
        if (page == null) return;
        // 아티스트 '재생' 은 인기곡 몇 개가 아니라 YT Music 이 주는 그 아티스트 곡 목록 전체
        if (!shuffle && page.Kind == PageKind.Artist && page.PlayPlaylistId != null)
        {
            PlayPlaylist(page.PlayPlaylistId, page.Title);
            return;
        }
        if (page.Tracks.Count == 0) return;
        var list = shuffle ? page.Tracks.OrderBy(_ => Random.Shared.Next()).ToList() : _order != 0 ? Sorted().Select(r => r.Track).ToList() : page.Tracks;
        PlayFrom(page, list, 0, shuffle);
    }

    /// <summary>
    /// 앨범 · 플레이리스트를 튼다 — 끝나면 YT Music 처럼 그 목록의 자동 믹스(RDAMPL + 목록 ID)가 이어진다
    /// (아티스트 인기곡 목록은 자동 믹스 대신 마지막 곡 라디오)
    /// </summary>
    private void PlayFrom(PageData page, List<Track> list, int index, bool shuffled = false)
    {
        var automix = page.Kind != PageKind.Artist && page.AudioPlaylistId is { } pl ? "RDAMPL" + pl : null;
        _ = PlayerService.Instance.PlayList(list, index, page.Title, automix, null, _pager, shuffled,
            page.Kind == PageKind.Artist ? null : new[] { page.AudioPlaylistId, _browseId });
    }

    /// <summary>곡의 지금 자리 (곡을 빼서 자리가 밀렸을 수 있어서 처음 자리 대신 찾는다)</summary>
    private static int IndexOf(PageData page, Track t, int hint) =>
        hint < page.Tracks.Count && page.Tracks[hint].VideoId == t.VideoId ? hint : Math.Max(0, page.Tracks.FindIndex(x => x.VideoId == t.VideoId));

    private bool Shows(string playlistId) =>
        _page?.AudioPlaylistId == playlistId || _browseId == "VL" + playlistId;

    /// <summary>이 재생목록에서 곡을 뺐으면 그 줄을 접으며 지운다</summary>
    private void OnPlaylistEdited(string playlistId, string? removedVideoId)
    {
        if (removedVideoId == null || !Shows(playlistId) || _page is not { } page) return;
        var row = _rows.FirstOrDefault(r => r.Track.VideoId == removedVideoId);
        if (row == null) return;
        _rows.Remove(row);
        page.Tracks.RemoveAll(t => t.VideoId == removedVideoId);
        _known.Remove(removedVideoId);
        if (_edit != null)
        {
            _edit.Rows.Remove(row);
            _edit.Order.Remove(row.Track.SetIds![0]);
        }
        Fold.Remove(row);
        if (_order != 0 || _find.Length > 0) Arrange(false);
        else if (_rows.Count > 0) _rows[^1].Divider = false;
    }

    private void OnPlaylistDeleted(string playlistId)
    {
        if (!Shows(playlistId)) return;
        _edit = null; // 없어진 목록의 수정은 저장할지 묻지 않는다
        BackRequested?.Invoke();
    }

    /// <summary>나머지 묶음이 오면 곡 목록 카드 끝에 줄을 붙인다 (앨범은 번호 이어서)</summary>
    /// <summary>
    /// 곡 줄 부제 — 화면 머리에 이미 있는 가수는 빼고 다른 정보만: 앨범 화면은 앨범 가수와 같으면 비움,
    /// 아티스트 화면은 앨범 이름, 플레이리스트는 '가수 • 앨범'
    /// </summary>
    private static string? SubtitleFor(PageData page, Track t) => page.Kind switch
    {
        PageKind.Album => t.Artist == page.Strapline ? "" : null,
        PageKind.Artist => t.Album ?? (t.Artist == page.Title ? "" : null),
        _ => t.Album == null ? null : $"{t.Artist} • {t.Album}",
    };

    private void OnMoreTracks(List<Track> add)
    {
        if (_page is not { } page || _trackList == null) return;
        var album = page.Kind == PageKind.Album;
        foreach (var t in add)
        {
            if (!_known.Add(t.VideoId))
            {
                // 앞 묶음에 이미 있는 곡 — 줄은 하나지만 뺄 때 같이 빠지게 번호를 기억한다
                if (t.SetIds is { } again) (_again.TryGetValue(t.VideoId, out var ids) ? ids : _again[t.VideoId] = new()).AddRange(again);
                continue;
            }
            if (_rows.Count > 0) _rows[^1].Divider = true;
            page.Tracks.Add(t);
            var idx = page.Tracks.Count - 1;
            var r = new TrackRow(t, divider: false, subtitle: SubtitleFor(page, t),
                number: album ? idx + 1 : null);
            r.Click += row => PlayRow(page, row, idx);
            _rows.Add(r);
            var at = _sentinel != null && _trackList.Children.Contains(_sentinel) ? _trackList.Children.Count - 1 : _trackList.Children.Count;
            _trackList.Children.Insert(at, r);
        }
        if (_pager?.HasMore != true && _sentinel != null) _trackList.Children.Remove(_sentinel);
        if (_order != 0 || _find.Length > 0) Arrange(false);
        MarkCurrent();
    }

    private static async void PlayPlaylist(string playlistId, string title)
    {
        try
        {
            var q = await InnerTube.Instance.GetQueue(null, playlistId);
            if (q.Tracks.Count > 0) await PlayerService.Instance.PlayList(q.Tracks, 0, q.Title ?? title, q.AutomixPlaylistId, q.AutomixParams, sources: new[] { playlistId });
            else Toast.Show("재생할 곡 없음");
        }
        catch (Exception e)
        {
            Log.Error("목록 재생 실패", e);
            Toast.Show(Notice.Say("재생하지 못함", e));
        }
    }

    private void MarkCurrent()
    {
        var id = PlayerService.Instance.Current?.VideoId;
        foreach (var r in _rows) r.SetCurrent(r.Track.VideoId == id);
    }
}
