using Microsoft.UI.Input;
using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>카드 · 곡을 눌렀을 때 무엇을 틀지</summary>
public static class Play
{
    public static async void Card(Card c, Shelf? shelf = null)
    {
        try
        {
            var p = PlayerService.Instance;
            if (DetailView.Opens(c))
            {
                App.MainWin?.OpenBrowse(c.BrowseId!);
                return;
            }
            if (c.VideoId != null && c.PlaylistId == null)
            {
                var t = shelf?.Tracks?.FirstOrDefault(x => x.VideoId == c.VideoId)
                        ?? new Track(c.VideoId, c.Title, InnerTube.StripType(c.Subtitle).Split(" • ")[0], null, c.Thumb, 0);
                await p.PlaySong(t);
                return;
            }
            // 믹스 · 라디오(RD…)는 끝없는 라디오로 — 칩이 목록 위, 자동재생 토글 없음 (YT Music 과 같게)
            if (c.PlaylistId?.StartsWith("RD") == true)
            {
                await p.PlayRadio(c.VideoId, c.PlaylistId, null, c.Title);
                return;
            }
            if (c.PlaylistId != null)
            {
                var q = await InnerTube.Instance.GetQueue(c.VideoId, c.PlaylistId);
                if (q.Tracks.Count > 0) await p.PlayList(q.Tracks, 0, q.Title ?? c.Title, q.AutomixPlaylistId, q.AutomixParams, sources: new[] { c.PlaylistId, c.BrowseId });
                else Toast.Show("재생할 곡 없음");
                return;
            }
            if (c.BrowseId != null)
            {
                var list = await InnerTube.Instance.BrowseTracks(c.BrowseId);
                if (list.Count > 0) await p.PlayList(list, 0, c.Title, sources: new[] { c.BrowseId });
                else Toast.Show("재생할 곡 없음");
            }
        }
        catch (Exception e)
        {
            Log.Error("카드 재생 실패", e);
            Toast.Show(Notice.Say("재생하지 못함", e));
        }
    }
}

/// <summary>세로로 스크롤하는 화면의 공통 틀 — 스크롤바 숨김, 위 · 아래 끝 그라데이션 (pear 테마: 위 44 · 아래 56)</summary>
public class ScrollPage : Grid
{
    /// <summary>화면은 창 맨 위부터 그려지고, 이만큼 밑에서 내용이 시작한다 (창 끌기 32 + 상단 바 90)</summary>
    public const double TopInset = 122;

    /// <summary>검색창 같은 데서 포커스를 이 화면으로 가져온다 (Tab 순서엔 안 끼게 잠깐만 IsTabStop)</summary>
    public void TakeFocus()
    {
        Scroller.IsTabStop = true;
        if (!Scroller.Focus(FocusState.Programmatic)) Scroller.IsTabStop = false;
    }

    protected readonly ScrollViewer Scroller = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        HorizontalScrollMode = ScrollMode.Disabled,
    };

    /// <summary>스크롤되어 있는지 바뀌면 (상단 바 유리를 켜고 끈다)</summary>
    public static event Action<ScrollPage, bool>? ScrolledChanged;
    public bool IsScrolled => _topShown;
    protected readonly StackPanel Body = new();
    private bool _topShown;

    /// <summary>내용 왼쪽 · 오른쪽 여백 — 홈 · 둘러보기 · 보관함 · 검색 · 상세 화면 모두 같게 (너무 붙으면 답답해서 다시 넓힘)</summary>
    public const double Left = 48, Right = 48;

    internal readonly WheelMotion Wheel;

    public ScrollPage()
    {
        // 위 여백은 스크롤 상자가 아니라 내용 쪽에 — 스크롤 상자에 여백을 주면 그 위로 내용이 잘려서
        // 상단 바 뒤(유리 아래)로 내용이 흘러 들어가지 않았다
        Scroller.Content = new Border { Padding = new Thickness(0, TopInset, 0, 0), Child = Body };
        Wheel = new WheelMotion(Scroller);
        Children.Add(Scroller);
        Scroller.UseSystemFocusVisuals = false;
        Scroller.LostFocus += (_, _) => Scroller.IsTabStop = false;
        // 위아래 끝은 흐리지 않는다 — 내용이 상단 바 · 재생 바 유리 밑으로 그대로 흘러 들어가 비친다
        Scroller.ViewChanged += (_, _) => UpdateScrolled();
    }

    private void UpdateScrolled()
    {
        var top = Scroller.VerticalOffset > 1;
        if (top == _topShown) return;
        _topShown = top;
        ScrolledChanged?.Invoke(this, top);
    }

    protected static Border BottomSpace() => new() { Height = Theme.BarHeight + Theme.FloatGap * 2 + 24 };

    /// <summary>맨 위로 부드럽게 (지금 탭을 다시 누르면 — YT Music 과 같게)</summary>
    public void ScrollToTop() { Wheel.Stop(); Scroller.ChangeView(null, 0, null, false); }
    public void ScrollTo(double y) { Wheel.Stop(); Scroller.ChangeView(null, y, null, true); }
}

/// <summary>셸프 화면 (홈 · 둘러보기 · 보관함) — pear 의 One UI 셸프 모양 그대로</summary>
public sealed class ShelvesView : ScrollPage
{
    private readonly string _browseId;
    private readonly bool _withChips;
    private bool _loaded;
    private string? _chipParams;
    /// <summary>보관함 칩(재생목록 · 노래 · 앨범 …)은 다른 화면(browseId)으로 간다</summary>
    private string? _chipBrowse;
    private readonly TextBlock _status = Theme.Text("", 15, FontWeights.SemiBold, Theme.Secondary);

    private string? _more;
    private bool _loadingMore;
    private Border? _bottom;
    private int _gen;
    private bool _rotated;

    private bool IsLibrary => _browseId == "FEmusic_library_landing";
    /// <summary>보관함 위 One UI 알약 탭 — 0 보관함 · 1 기록 · 2 오프라인 저장</summary>
    private PillTabs? _libTabs;
    private int _libTab;
    private const int HistoryTab = 1, OfflineTab = 2;

    /// <summary>내 이름 — 셸프 머리 · 카드 부제에서 나 자신을 가리키는 반복 글씨를 뺄 때 쓴다</summary>
    internal static string Me = "";

    public ShelvesView(string browseId, bool withChips)
    {
        _browseId = browseId;
        _withChips = withChips;
        if (IsLibrary)
        {
            _libTabs = new PillTabs("보관함", "기록", "오프라인 저장") { Width = 420, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(Left, 16, 0, 4) };
            _libTabs.Changed += async i =>
            {
                _libTab = i;
                // 알약이 미끄러진 뒤에 내용을 바꾼다
                await Task.Delay(200);
                Reload();
            };
            Offline.Instance.Changed += () => DispatcherQueue.TryEnqueue(() => { if (_libTab == OfflineTab && _loaded) Reload(); });
        }
        Body.Padding = new Thickness(0, 0, 0, 0);
    }

    private async void LoadMore()
    {
        if (_more == null || _loadingMore || _bottom == null) return;
        _loadingMore = true;
        var gen = _gen;
        var token = _more;
        try
        {
            var data = await InnerTube.Instance.HomeMore(token);
            if (gen != _gen) return;
            _more = data.Continuation == token || data.Shelves.Count == 0 ? null : data.Continuation;
            Body.Children.Remove(_bottom);
            _bottom = null;
            await AddShelves(data.Shelves, gen);
        }
        catch (Exception e)
        {
            Log.Warn($"셸프 이어 받기 실패: {e.Message}");
            if (gen == _gen) _more = null;
        }
        finally { if (gen == _gen) _loadingMore = false; }
    }

    /// <param name="shown">회색 자리에 채우는 중이면, 저장해 둔 홈으로 이미 보이던 셸프 수. 이어 받은 셸프는 -1</param>
    private async Task AddShelves(List<Shelf> shelves, int gen, int shown = -1)
    {
        for (var i = 0; i < shelves.Count; i++)
        {
            if (i > 0)
            {
                // 첫 줄을 먼저 배치하고 입력과 재생 이벤트 사이에 나머지를 한 줄씩 만든다.
                var turn = new TaskCompletionSource();
                if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => turn.SetResult())) return;
                await turn.Task;
                if (gen != _gen) return;
            }
            var shelf = BuildShelf(shelves[i]);
            Body.Children.Add(shelf);
            if (shown < 0) Anim.Appear(shelf, Math.Min(i * 60, 360));
            else if (i >= shown) Anim.Fill(shelf, Math.Min(i * 45, 180));
            if (i == 0 && _browseId == "FEmusic_home" && gen == 1 && !_loadingMore)
                Log.Info($"성능: App 생성 → 홈 첫 줄 구성 {App.Startup.ElapsedMilliseconds} ms");
        }
        // 레이아웃 전의 ScrollableHeight(0)를 보고 다음 페이지까지 무조건 받지 않는다.
        var bottom = _bottom = BottomSpace();
        if (_more != null)
            bottom.EffectiveViewportChanged += (_, e) =>
            {
                if (gen == _gen && bottom == _bottom && e.BringIntoViewDistanceY < 900) LoadMore();
            };
        Body.Children.Add(bottom);
    }

    public void Reload() => Reload(false);

    /// <param name="keepChips">칩 줄은 그대로 두고 그 아래만 다시 받는다 (칩을 골랐을 때)</param>
    private void Reload(bool keepChips)
    {
        _loaded = false;
        LoadOnce(null, keepChips);
    }

    /// <summary>화면에 놓인 칩 줄과 그 글씨 — 칩을 골라도 줄은 그대로 두고 고른 표시만 옮긴다</summary>
    private Grid? _chipHost;
    private string[] _chipTexts = [];

    /// <summary>내용을 비운다 — 보관함 탭은 늘 남기고, 칩 줄은 keepChips 일 때만</summary>
    private void ClearBody(bool keepChips)
    {
        if (!keepChips) _chipHost = null;
        for (var i = Body.Children.Count - 1; i >= 0; i--)
            if (Body.Children[i] is var c && c != _libTabs && c != _chipHost) Body.Children.RemoveAt(i);
        if (_libTabs != null && !Body.Children.Contains(_libTabs)) Body.Children.Insert(0, _libTabs);
    }

    internal static FrameworkElement LoginCard()
    {
        var card = new StackPanel { Spacing = 14, Padding = new Thickness(28) };
        var border = new Border { CornerRadius = new CornerRadius(Theme.RadiusCard), Background = Theme.BarGlass(), Child = card, HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = 520, Margin = new Thickness(Left, 32, 0, 0) };
        card.Children.Add(Theme.Text("YouTube Music 로그인", 22, FontWeights.ExtraBold, Theme.OnSurface));
        var btn = new Border { CornerRadius = new CornerRadius(22), Background = Theme.B(Colors.White), Padding = new Thickness(24, 12, 24, 12), HorizontalAlignment = HorizontalAlignment.Left };
        SmoothShape.Pill(btn, Colors.White);
        btn.Child = Theme.Text("구글 계정으로 로그인", 15, FontWeights.Bold, Colors.Black);
        Anim.Pressable(btn);
        btn.Tapped += (_, _) => LoginWindow.Ask();
        card.Children.Add(btn);
        return border;
    }

    public async void LoadOnce(Task<HomeData>? initialHome = null, bool keepChips = false)
    {
        if (_loaded) return;
        _loaded = true;
        var gen = ++_gen;
        _loadingMore = false;
        _more = null;
        _bottom = null;
        keepChips &= _chipHost != null && Auth.IsLoggedIn;
        ClearBody(keepChips);
        if (IsLibrary && _libTab == OfflineTab)
        {
            ShowOffline();
            return;
        }
        var history = IsLibrary && _libTab == HistoryTab;
        // 계정 이름은 셸프와 같이 받는다 (이미 받았으면 바로 끝난다)
        var me = InnerTube.Instance.MyName();
        if (!Auth.IsLoggedIn)
        {
            var lc = LoginCard();
            Body.Children.Add(lc);
            Anim.Appear(lc);
            _loaded = false;
            return;
        }
        _status.Margin = new Thickness(Left, 32, 0, 0);
        // 회색 셸프 자리 (스켈레톤) — 내용이 오면 진짜 셸프로 바뀐다
        var (shapeId, shapeParam) = (history ? "FEmusic_history" : _chipBrowse ?? _browseId, history ? null : _chipParams);
        var shape = PageShape.Get(shapeId, shapeParam);
        var skel = Skeleton.Page(shape, chips: !keepChips);
        Body.Children.Add(skel);
        var shown = 0;
        try
        {
            List<Shelf> shelves;
            List<Chip> chips = new();
            List<NavButton> buttons = new();
            if (_withChips && !history)
            {
                var request = initialHome ?? InnerTube.Instance.Home(_chipBrowse ?? _browseId, _chipParams);
                var key = _browseId == "FEmusic_home" && _chipBrowse == null && _chipParams == null ? HomeCache.Key() : null;
                if (key != null && gen == 1 && !request.IsCompleted)
                {
                    var preview = HomeCache.Read(key);
                    if (await Task.WhenAny(request, preview) == preview && !request.IsCompleted &&
                        gen == _gen && key == HomeCache.Key() && await preview is { Count: > 0 } rows)
                    {
                        try
                        {
                            var elements = rows.Select(row => BuildShelf(row)).ToArray();
                            Skeleton.Leave(Body, skel);
                            // 칩은 저장해 두지 않는다 — 자리를 잡아 두어 나중에 밀리지 않게
                            if (!keepChips && shape.Chips.Length > 0) Body.Children.Add(Skeleton.Chips(shape));
                            foreach (var element in elements) Body.Children.Add(element);
                            shown = elements.Length;
                            Log.Info($"홈 캐시 표시 {App.Startup.ElapsedMilliseconds} ms");
                        }
                        catch { HomeCache.Clear(); }
                    }
                }
                var home = await request;
                if (key != null && gen == _gen && key == HomeCache.Key()) HomeCache.Save(key, home.Shelves);
                if (gen != _gen) return;
                shelves = home.Shelves;
                chips = home.Chips;
                buttons = home.Buttons;
                _more = home.Continuation;
            }
            else shelves = await InnerTube.Instance.BrowseShelves(history ? "FEmusic_history" : _browseId);
            var name = await me;
            // 기다리는 사이 탭 · 칩을 바꿨으면 늦게 온 옛 응답이 새 화면을 덮지 않게
            if (gen != _gen) return;
            Me = name;
            Skeleton.Leave(Body, skel);
            // 홈의 칩 줄은 그대로 둔다. 보관함은 고른 뒤 칩 구성이 달라질 수 있어서 그때만 새로 만든다
            keepChips &= !IsLibrary || chips.Count == 0 || chips.Select(c => c.Text).ToHashSet().SetEquals(_chipTexts);
            ClearBody(keepChips);
            if (chips.Count > 0 && !keepChips)
            {
                _chipTexts = chips.Select(c => c.Text).ToArray();
                var chipRow = BuildChips(chips);
                if (_browseId == "FEmusic_library_landing")
                {
                    // 보관함: 오른쪽에 정렬 (최근 활동 · 가나다순 · 가나다 역순)
                    var row = new Grid();
                    row.Children.Add(chipRow);
                    var sort = SortPill(SortNames, () => _sort, i => { _sort = i; Reload(); });
                    sort.HorizontalAlignment = HorizontalAlignment.Right;
                    sort.VerticalAlignment = VerticalAlignment.Center;
                    sort.Margin = new Thickness(0, 12, Right, 0);
                    row.Children.Add(sort);
                    _chipHost = row;
                }
                else _chipHost = new Grid { Children = { chipRow } };
                Body.Children.Add(_chipHost);
                Anim.Fill(_chipHost);
            }
            if (_sort != 0)
                shelves = shelves.Select(sh => sh.Grid ? sh with { Items = _sort == 1 ? sh.Items.OrderBy(c => c.Title, StringComparer.CurrentCulture).ToList() : sh.Items.OrderByDescending(c => c.Title, StringComparer.CurrentCulture).ToList() } : sh).ToList();
            if (buttons.Count > 0)
            {
                var nav = BuildButtons(buttons);
                Body.Children.Add(nav);
                Anim.Fill(nav);
            }
            if (shelves.Count == 0 && buttons.Count == 0)
            {
                if (InnerTube.Instance.LoggedOut)
                {
                    // 세션이 풀렸으면 살려서 다시 받고, 그래도 안 되면 다시 로그인해야 한다
                    if (!_rotated)
                    {
                        _rotated = true;
                        // 복구하는 동안 빈 화면이면 고장 난 줄 안다 — 불러올 때와 같은 스켈레톤을 그대로 이어서 보여 준다 (살리면 ReloadAll 이 진짜 내용으로 바꾼다)
                        var wait = Skeleton.Page(shape, chips: _chipHost == null);
                        Body.Children.Add(wait);
                        var back = await LoginWindow.Recover();
                        if (gen != _gen) return; // 그새 다른 화면을 불러왔다
                        if (back) return;
                        Skeleton.Leave(Body, wait);
                    }
                    var lc = LoginCard();
                    Body.Children.Add(lc);
                    Anim.Appear(lc);
                    _loaded = false;
                    return;
                }
                _status.Text = "표시할 내용 없음";
                Body.Children.Add(_status);
                _loaded = false;
                return;
            }
            _rotated = false;
            await AddShelves(shelves, gen, shown);
            if (gen != _gen) return;
            var seen = new HomeData(chips, shelves) { Buttons = buttons };
            // 걸러 본 화면은 칩이 안 올 수 있다 — 그때는 칩 줄이 그대로 있으니 자리도 필요 없다
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => PageShape.Remember(shapeId, shapeParam, seen));
        }
        catch (Exception e)
        {
            Log.Error("셸프 불러오기 실패", e);
            if (gen != _gen) return;
            Skeleton.Leave(Body, skel);
            Body.Children.Remove(_status);
            Body.Children.Add(Notice.Retry(Notice.Say("불러오지 못함", e), () => Reload(keepChips), new Thickness(Left, 32, 0, 0)));
            _loaded = false;
        }
    }

    /// <summary>개발용: n 번째 가로 줄을 › 한 번 넘긴다</summary>
    public void PageShelf(int n)
    {
        var svs = new List<ScrollViewer>();
        void Walk(DependencyObject o)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            {
                var c = VisualTreeHelper.GetChild(o, i);
                if (c is ScrollViewer { HorizontalScrollBarVisibility: ScrollBarVisibility.Hidden, VerticalScrollMode: ScrollMode.Disabled } h) svs.Add(h);
                else Walk(c);
            }
        }
        Walk(Body);
        if (n < svs.Count) svs[n].ChangeView(SnapTarget(svs[n], svs[n].HorizontalOffset + svs[n].ViewportWidth * 0.8), null, null);
    }

    /// <summary>개발용: 보관함 탭 고르기</summary>
    public void SelectLibTab(int i) => _libTabs?.Select(i);

    /// <summary>보관함 '오프라인 저장' 탭 — 이 PC 에 저장한 곡 (인터넷 없이 재생)</summary>
    private void ShowOffline()
    {
        var saved = Offline.Instance.Tracks;
        if (saved.Count == 0)
        {
            var empty = Theme.Text("오프라인 저장한 곡 없음. 곡의 ⋮ 메뉴에서 '오프라인 저장'을 누르면 여기에 표시됨", 15, FontWeights.SemiBold, Theme.Secondary, 3);
            empty.Margin = new Thickness(Left, 32, Right, 0);
            Body.Children.Add(empty);
            Anim.Appear(empty);
            return;
        }
        // 탭 이름이 이미 '오프라인 저장' — 셸프 머리는 두지 않는다
        var shelf = BuildShelf(new Shelf("", saved.Select(t => new Card(t.Title, t.Artist, t.Thumb, false, t.VideoId, null, null)).ToList(), saved.ToList()) { List = true });
        Body.Children.Add(shelf);
        Anim.Appear(shelf);
        Body.Children.Add(_bottom = BottomSpace());
    }

    private int _sort;
    private static readonly string[] SortNames = ["최근 활동", "가나다순", "가나다 역순"];

    /// <summary>정렬 알약 (보관함 · 재생목록) — 'Recent activity ⌄' 처럼 테두리 알약, 누르면 메뉴</summary>
    internal static FrameworkElement SortPill(string[] names, Func<int> now, Action<int> pick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var label = Theme.Text(names[now()], 14, FontWeights.SemiBold, Theme.OnSurface);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        row.Children.Add(Theme.Icon(Icons.ChevronDown, 16, Colors.White, stroke: true, strokeWidth: 2));
        var pill = new Border
        {
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(16, 0, 12, 0),
            Background = Theme.B(Theme.Chip),
            Child = row,
        };
        Anim.FadeBg(pill);
        pill.PointerEntered += (_, _) => pill.Background = Theme.B(Theme.Selected);
        pill.PointerExited += (_, _) => pill.Background = Theme.B(Theme.Chip);
        Anim.Pressable(pill);
        pill.Tapped += (_, _) =>
        {
            var m = new OneMenu();
            for (var i = 0; i < names.Length; i++)
            {
                var k = i;
                m.Item(names[i], Icons.Stats, () => { label.Text = names[k]; pick(k); }, check: i == now());
            }
            m.Show(pill);
        };
        return pill;
    }

    /// <summary>
    /// 큰 이동 버튼 — 둘러보기 맨 위 3개(최신 음악 · 차트 · 분위기 및 장르)는 한 줄에 같은 폭으로,
    /// 분위기 및 장르 화면의 많은 버튼은 왼쪽 색 띠가 있는 격자로
    /// </summary>
    internal static FrameworkElement BuildButtons(List<NavButton> buttons)
    {
        if (buttons.Count <= 4)
        {
            var g = new Grid { Margin = new Thickness(Left, 24, Right, 8), ColumnSpacing = 24 };
            var icons = buttons.All(b => NavIcon(b) != null);
            for (var i = 0; i < buttons.Count; i++)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var b = NavButtonView(buttons[i], big: true, icons ? NavIcon(buttons[i]) : null);
                Grid.SetColumn(b, i);
                g.Children.Add(b);
            }
            return g;
        }
        var wrap = new WrapPanel { Margin = new Thickness(Left, 24, Right, 8), HSpacing = 16, VSpacing = 16 };
        foreach (var b in buttons) wrap.Children.Add(NavButtonView(b, big: false));
        return wrap;
    }

    /// <summary>YT Music 웹이 그림을 붙이는 버튼 (둘러보기 맨 위 셋)</summary>
    internal static (string, bool)[]? NavIcon(NavButton b) => b.BrowseId switch
    {
        "FEmusic_new_releases" => Icons.NewMusic,
        "FEmusic_charts" => Icons.Charts,
        "FEmusic_moods_and_genres" => Icons.Moods,
        _ => null,
    };

    /// <param name="icon">있으면 웹처럼 그림을 위에, 글자를 아래에 둔 큰 카드</param>
    private static FrameworkElement NavButtonView(NavButton nb, bool big, (string, bool)[]? icon = null)
    {
        var g = new ClickGrid { Height = icon != null ? 104 : big ? 56 : 48, Width = big ? double.NaN : 196, CornerRadius = new CornerRadius(icon != null ? 16 : big ? 12 : 8), Background = Theme.B(Theme.Chip) };
        if (nb.Stripe is { } c)
            g.Children.Add(new XRect { Width = 6, Fill = Theme.B(c), HorizontalAlignment = HorizontalAlignment.Left });
        var t = Theme.Text(nb.Text, big ? 22 : 15, FontWeights.Bold, Theme.OnSurface);
        t.VerticalAlignment = VerticalAlignment.Center;
        t.Margin = new Thickness(big ? 24 : 18, 0, 12, 0);
        if (icon != null)
        {
            var pic = Theme.Icon(28, Colors.White, icon);
            pic.HorizontalAlignment = HorizontalAlignment.Left;
            pic.VerticalAlignment = VerticalAlignment.Top;
            pic.Margin = new Thickness(20, 18, 0, 0);
            g.Children.Add(pic);
            t.VerticalAlignment = VerticalAlignment.Bottom;
            t.Margin = new Thickness(21, 0, 12, 16);
        }
        g.Children.Add(t);
        Anim.FadeBg(g);
        g.PointerEntered += (_, _) => g.Background = Theme.B(Theme.ChipHover);
        g.PointerExited += (_, _) => g.Background = Theme.B(Theme.Chip);
        Anim.Pressable(g);
        g.Tapped += (_, _) => App.MainWin?.OpenBrowse(nb.BrowseId, nb.Params);
        return g;
    }

    /// <summary>홈 맨 위 분위기 칩 — 36px 알약, 고르면 흰 칩</summary>
    private FrameworkElement BuildChips(List<Chip> chips)
    {
        var sv = HorizontalRow(out var row);
        row.Spacing = 12;
        // 스크롤 칸 자체를 좌우 여백 안쪽으로 (넘겨도 내용이 여백으로 밀려 나가지 않게)
        sv.Margin = new Thickness(Left, 0, Right, 0);
        row.Padding = new Thickness(0, 24, 0, 12);
        Chip? picked = chips.FirstOrDefault(c => c.Selected || (c.Params != null && c.Params == _chipParams)
                                                 || (_chipBrowse != null && c.BrowseId == _chipBrowse && c.Params == _chipParams));
        var pills = new List<(Chip Chip, ChipPill Pill)>();
        foreach (var c in chips)
        {
            var pill = new ChipPill(c.Text, c == picked, Theme.ChipHover);
            pills.Add((c, pill));
            pill.Tapped += (_, _) =>
            {
                // 고른 칩을 다시 누르면 해제
                picked = c == picked ? null : c;
                foreach (var (other, p) in pills) p.Set(other == picked);
                _chipParams = picked?.Params;
                _chipBrowse = picked == null || c.BrowseId == _browseId ? null : c.BrowseId;
                Reload(true);
            };
            row.Children.Add(pill);
        }
        return sv;
    }

    /// <param name="pixelFade">메인 화면 줄은 픽셀 마스크(EdgeMask). 재생 화면 안은 원본 텍스트를 유지하고 양 끝 항목의 투명도만 바꾼다</param>
    internal static ScrollViewer HorizontalRow(out StackPanel row, bool pixelFade = true)
    {
        var sv = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            // 휠이 가로 목록에 먹히지 않게 사용자 스크롤은 끄고, 넘기기는 ChangeView 로만
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        row = new StackPanel { Orientation = Orientation.Horizontal };
        sv.Content = row;
        // 더 넘길 내용이 있는 쪽 끝을 흐린다 (pear: 메인 가로 목록 56px)
        if (pixelFade) EdgeMask.Attach(sv, 40, 40, horizontal: true);
        else ListFade.Attach(sv, horizontal: true, start: 56, end: 56);
        // 마우스 휠은 가로로 넘기지 않고 화면을 위아래로 (가로는 ‹ › 버튼으로)
        return sv;
    }

    internal static FrameworkElement BuildShelf(Shelf s)
    {
        var box = new StackPanel { Padding = new Thickness(0, 32, 0, 0) };
        // 머리: (프로필 사진) + 작은 글씨 + 제목 ExtraBold
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(Left, 0, 0, 16), Spacing = 16 };
        // 작은 글씨가 내 이름이면 (다시 듣기 등) 나를 다시 알려 줄 뿐 — 이름 · 내 사진 둘 다 뺀다
        var mine = s.Strapline != null && Me.Length > 0 && s.Strapline == Me;
        if (s.Avatar != null && !mine)
        {
            var av = new Cover(s.Avatar, 56, 56, 56, 28, shimmer: false);
            head.Children.Add(av);
        }
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        if (s.Strapline != null && !mine) titles.Children.Add(Theme.Text(s.Strapline, 14, FontWeights.Normal, Theme.Secondary));
        // 더 볼 수 있는 셸프는 제목 자체가 링크 (› 하나로 표시) — 따로 '더보기' 알약을 두지 않는다
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var title = Theme.Text(s.Title, Theme.Heading, FontWeights.ExtraBold, Theme.OnSurface);
        titleLine.Children.Add(title);
        // 좁은 창에서 긴 제목은 화면 밖으로 나가지 않게 줄인다 (사진 72 · 화살표 36)
        var beside = (s.Avatar != null && !mine ? 72 : 0) + 36;
        box.SizeChanged += (_, e) => title.MaxWidth = Math.Max(80, e.NewSize.Width - Left - Right - beside);
        if (s.MoreBrowseId is { } moreId && !s.List && !s.Grid)
        {
            var chev = Theme.Icon(Icons.ChevronRight, 26, Colors.White, stroke: true, strokeWidth: 2.4);
            chev.VerticalAlignment = VerticalAlignment.Center;
            chev.Margin = new Thickness(0, 2, 0, 0);
            titleLine.Children.Add(chev);
            titleLine.Background = new SolidColorBrush(Colors.Transparent);
            Anim.Pressable(titleLine);
            Tip.Set(titleLine, "모두 보기");
            titleLine.Tapped += (_, _) => App.MainWin?.OpenBrowse(moreId, s.MoreParams);
        }
        titles.Children.Add(titleLine);
        head.Children.Add(titles);
        if (s.List && s.Tracks is { Count: > 0 } listTracks)
        {
            // 곡 목록 (기록 · 보관함 노래 · 오프라인 저장): 둥근 판 안에 폭에 맞춰 여러 칸
            if (s.Title.Length > 0) box.Children.Add(head);
            var rows = new TrackColumns();
            var known = new HashSet<string>();
            void AddRows(IEnumerable<Track> tracks)
            {
                foreach (var t in tracks)
                {
                    if (!known.Add(t.VideoId)) continue;
                    var tr = new TrackRow(t, divider: false, subtitle: t.Album != null ? $"{t.Artist} • {t.Album}" : null);
                    tr.Click += r => _ = PlayerService.Instance.PlaySong(r.Track);
                    tr.FollowPlaying();
                    rows.Children.Insert(rows.Children.Count - (rows.Children.LastOrDefault() is MoreSentinel ? 1 : 0), tr);
                }
            }
            AddRows(listTracks);
            // 더 있으면 끝에 다다를 때 이어 받는다 (YT Music 보관함 노래 · 기록처럼 스크롤로)
            if (s.ListContinuation != null)
            {
                var pager = new TrackPager(s.ListContinuation);
                var sentinel = new MoreSentinel(pager);
                rows.Children.Add(sentinel);
                pager.Loaded += add =>
                {
                    AddRows(add);
                    if (!pager.HasMore) rows.Children.Remove(sentinel);
                };
            }
            box.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(Theme.RadiusCard),
                Background = Theme.B(Color.FromArgb(14, 255, 255, 255)),
                Padding = new Thickness(8),
                Child = rows,
                Margin = new Thickness(Left, 0, Right, 0),
            });
            return box;
        }
        if (s.Grid && s.Buttons is { } gridButtons)
        {
            // 분위기 및 장르 화면의 구역(맞춤 · 분위기 및 상황 · 장르): 4칸 격자, 칸 폭은 화면에 맞춰 늘어난다 (pear)
            if (s.Title.Length > 0) box.Children.Add(head);
            var grid = new Grid { Margin = new Thickness(Left, 0, Right, 8), ColumnSpacing = 16, RowSpacing = 16 };
            for (var c = 0; c < 4; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < gridButtons.Count; i++)
            {
                if (i % 4 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var b = NavButtonView(gridButtons[i], big: false);
                b.Width = double.NaN;
                Grid.SetRow(b, i / 4);
                Grid.SetColumn(b, i % 4);
                grid.Children.Add(b);
            }
            box.Children.Add(grid);
            return box;
        }
        if (s.Grid)
        {
            // 보관함: 줄바꿈 격자 (pear 의 보관함 화면)
            if (s.Title.Length > 0) box.Children.Add(head);
            var wrap = new WrapPanel { Margin = new Thickness(Left, 0, Right, 8), HSpacing = 16, VSpacing = 24 };
            foreach (var c in Tidy(s.Items))
            {
                // 높이는 줄마다 가장 긴 카드에 맞춘다 (WrapPanel) — 부제가 한 줄뿐인 줄에 빈 칸이 남지 않게
                var card = new CardView(c, 166, square: true);
                card.Click += cc => Play.Card(cc, s);
                wrap.Children.Add(card);
            }
            box.Children.Add(wrap);
            return box;
        }
        var headRow = new Grid();
        headRow.Children.Add(head);
        box.Children.Add(headRow);

        var sv = HorizontalRow(out var row);
        // ‹ › 는 셸프에 마우스를 올렸을 때만 (넘길 때만 필요한 버튼)
        var arrows = ShelfArrows(sv);
        RevealOnHover(box, arrows);
        headRow.Children.Add(arrows);
        // 스크롤 칸 자체를 좌우 여백 안쪽으로 — 넘겨도 카드가 여백까지 밀려 나가지 않는다
        sv.Margin = new Thickness(Left, 0, Right, 0);
        row.Padding = new Thickness(0, 0, 0, 8);
        var twoRows = s.Strapline != null || s.Title is "다시 듣기" or "Listen again";
        if (s.Buttons is { } navButtons)
        {
            // 둘러보기 '분위기 및 장르': 4행 가로 격자 — ‹ › 로 넘긴다 (pear). 전부 펼치지 않아 화면이 깔끔하다
            row.Spacing = 16;
            for (var i = 0; i < navButtons.Count; i += 4)
            {
                var col = new StackPanel { Spacing = 16 };
                foreach (var b in navButtons.Skip(i).Take(4)) col.Children.Add(NavButtonView(b, big: false));
                row.Children.Add(col);
            }
        }
        else if (s.Tracks != null && s.Tracks.Count >= 4 && s.Tracks.Count == s.Items.Count)
        {
            // 빠른 선곡: 4줄 × 여러 칸, 줄 436×48 · 48px 아트
            row.Spacing = 24;
            // 호버 배경이 줄보다 넓어서 스크롤 칸을 그만큼 넓힌다 (아트 자리는 그대로)
            const double pad = QuickPad;
            sv.Margin = new Thickness(Left - pad, -pad, Right - pad, 0);
            row.Padding = new Thickness(pad);
            for (var i = 0; i < s.Tracks.Count; i += 4)
            {
                var col = new StackPanel { Width = 436, Spacing = 16 };
                foreach (var t in s.Tracks.Skip(i).Take(4)) col.Children.Add(QuickRow(t));
                row.Children.Add(col);
            }
        }
        else if (twoRows)
        {
            // 다시 듣기: 164px 정사각 카드 2줄
            row.Spacing = 24;
            for (var i = 0; i < s.Items.Count; i += 2)
            {
                var col = new StackPanel { Spacing = 16 };
                foreach (var c in s.Items.Skip(i).Take(2))
                {
                    var card = new CardView(c, 164, square: true, fixedHeight: true, playButton: false);
                    card.Click += cc => Play.Card(cc, s);
                    col.Children.Add(card);
                }
                row.Children.Add(col);
            }
        }
        else
        {
            row.Spacing = 24;
            foreach (var c in s.Items)
            {
                var card = new CardView(c, 196);
                card.Click += cc => Play.Card(cc, s);
                row.Children.Add(card);
            }
        }
        box.Children.Add(sv);
        return box;
    }

    /// <summary>
    /// 긴 곡 목록 끝 표시 — 화면 끝에서 900px 안으로 들어오면 다음 묶음을 받는다 (받는 동안 곡 한 줄 자리를 보여 준다)
    /// </summary>
    internal sealed class MoreSentinel : Grid
    {
        public MoreSentinel(TrackPager pager)
        {
            Height = 68;
            Children.Add(Skeleton.Tracks(1));
            EffectiveViewportChanged += (s, e) =>
            {
                if (e.BringIntoViewDistanceY < 900 && pager.HasMore) _ = pager.Next();
            };
        }
    }

    /// <summary>셸프 머리 오른쪽 ‹ › — 테두리만 있는 36px 동그라미, 끝에 닿으면 흐려진다 (pear 셸프 버튼)</summary>
    /// <summary>넘길 자리를 카드 왼쪽 끝에 맞춘다 — 멈췄을 때 첫 카드가 여백 선에 딱 붙게 (반쯤 잘린 카드 없이)</summary>
    private static double SnapTarget(ScrollViewer sv, double target)
    {
        target = Math.Clamp(target, 0, sv.ScrollableWidth);
        if (sv.Content is not Panel row || target >= sv.ScrollableWidth - 1) return target;
        double best = 0;
        foreach (var c in row.Children.OfType<FrameworkElement>())
        {
            double x;
            try { x = c.TransformToVisual(row).TransformPoint(new Point(0, 0)).X - row.Margin.Left - ((row as StackPanel)?.Padding.Left ?? 0); }
            catch { continue; }
            if (x <= target + 1) best = x; else break;
        }
        return Math.Clamp(best, 0, sv.ScrollableWidth);
    }

    /// <summary>
    /// 보관함 격자 카드 부제에서 반복되는 조각을 뺀다 — 내 이름(전부 내 것), 모든 카드가 같은 첫 조각
    /// (칩으로 '재생목록' 을 고르면 전부 '재생목록 • …'). 남는 건 카드마다 다른 정보뿐
    /// </summary>
    private static IEnumerable<Card> Tidy(List<Card> items)
    {
        var parts = items.Select(c => c.Subtitle.Split('•', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(p => Me.Length == 0 || p != Me).ToList()).ToList();
        // 한 조각뿐인 카드(좋아요 표시한 음악 = '자동 재생목록')는 비교에서 빼고 그대로 둔다 — 그 하나 때문에 나머지 전부에 '재생목록 •' 이 남았다
        var multi = parts.Where(p => p.Count > 1).ToList();
        var first = multi.Count > 1 ? multi[0][0] : null;
        if (first != null && multi.All(p => p[0] == first)) foreach (var p in multi) p.RemoveAt(0);
        return items.Select((c, i) => c with { Subtitle = string.Join(" • ", parts[i]) });
    }

    /// <summary>부제에서 내 이름 조각을 뺀다 (내 재생목록마다 붙는 '잘익은청사과 •')</summary>
    internal static string WithoutMe(string subtitle) =>
        Me.Length == 0 || !subtitle.Contains(Me) ? subtitle
            : string.Join(" • ", subtitle.Split('•', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(p => p != Me));

    /// <summary>‹ › 는 셸프에 마우스를 올렸을 때만 (넘길 때만 필요한 버튼)</summary>
    internal static void RevealOnHover(Panel box, FrameworkElement arrows)
    {
        Anim.V(arrows).Opacity = 0;
        arrows.IsHitTestVisible = false;
        box.Background ??= new SolidColorBrush(Colors.Transparent);
        box.PointerEntered += (_, _) => { arrows.IsHitTestVisible = true; Anim.Opacity(arrows, 1, Anim.Fast); };
        box.PointerExited += (_, _) => { arrows.IsHitTestVisible = false; Anim.Opacity(arrows, 0, Anim.Medium); };
    }

    internal static FrameworkElement ShelfArrows(ScrollViewer sv)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, Right, 16) };
        IconButton Arrow(string icon, int dir)
        {
            var b = new IconButton(36) { Content = Theme.Icon(icon, 20, Colors.White, stroke: true, strokeWidth: 2) };
            b.Children.Insert(0, SmoothShape.Disc(36, Color.FromArgb(70, 255, 255, 255), outline: true));
            b.Click += () => sv.ChangeView(SnapTarget(sv, sv.HorizontalOffset + dir * sv.ViewportWidth * 0.8), null, null);
            return b;
        }
        var prev = Arrow(Icons.ChevronLeft, -1);
        var next = Arrow(Icons.ChevronRight, 1);
        panel.Children.Add(prev);
        panel.Children.Add(next);
        // 끝에 닿으면 서서히 흐려진다 (처음 자리를 잡을 때는 바로)
        void Fade(IconButton b, bool can)
        {
            if (b.Tag is bool was && was == can) return;
            if (b.Tag is bool && b.IsLoaded) Anim.Opacity(b, can ? 1 : 0.35f, 220);
            else Anim.V(b).Opacity = can ? 1 : 0.35f;
            b.Tag = can;
            b.IsHitTestVisible = can;
        }
        void Update()
        {
            var canPrev = sv.HorizontalOffset > 1;
            var canNext = sv.HorizontalOffset < sv.ScrollableWidth - 1;
            prev.Visibility = next.Visibility = sv.ScrollableWidth > 1 ? Visibility.Visible : Visibility.Collapsed;
            Fade(prev, canPrev);
            Fade(next, canNext);
        }
        sv.ViewChanged += (_, _) => Update();
        sv.SizeChanged += (_, _) => Update();
        if (sv.Content is FrameworkElement content) content.SizeChanged += (_, _) => Update();
        return panel;
    }

    /// <summary>빠른 선곡 줄의 호버 배경이 줄 밖으로 나가는 폭 — 줄 사이(16)의 절반이라 위아래 줄과 딱 맞닿는다</summary>
    internal const double QuickPad = 8;

    /// <summary>빠른 선곡 한 줄 (436×48) — 48px 둥근 아트 · 곡명 · 가수. 마우스를 올리면 곡 목록 줄(TrackRow)처럼 밝아진다</summary>
    /// <param name="side">호버 배경이 좌우로 나가는 폭</param>
    internal static FrameworkElement QuickRow(Track t, double width = 436, double side = QuickPad)
    {
        var g = new ClickGrid { Height = 48, Width = width, Background = new SolidColorBrush(Colors.Transparent) };
        StreamResolver.HoverPrefetch(g, () => t.VideoId);
        var hover = new Border { CornerRadius = new CornerRadius(14), Background = Theme.B(Theme.ChipHover), Margin = new Thickness(-side, -QuickPad, -side, -QuickPad) };
        Grid.SetColumnSpan(hover, 3);
        Anim.V(hover).Opacity = 0;
        g.Children.Add(hover);
        g.PointerEntered += (_, _) => Anim.Opacity(hover, 1, 160);
        g.PointerExited += (_, _) => Anim.Opacity(hover, 0, 240);
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var art = new Cover(t.Thumb, 48, 48, 86, Theme.RadiusThumb)
            { HorizontalAlignment = HorizontalAlignment.Left, CanDrag = true, Background = Theme.B(Colors.Transparent) };
        ArtDrop.Attach(art, () => t);
        art.FollowPlaying(t.VideoId);
        g.Children.Add(art);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Margin = new Thickness(8, 0, 0, 0) };
        if (t.Rank != null)
        {
            // 차트: 오르내림(▲ 초록 · ▼ 빨강 · • 그대로) + 순위
            g.ColumnDefinitions.Insert(1, new ColumnDefinition { Width = new GridLength(52) });
            var rank = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            var (mark, color) = t.Trend switch
            {
                "ARROW_DROP_UP" => ("▲", Color.FromArgb(255, 61, 220, 132)),
                "ARROW_DROP_DOWN" => ("▼", Color.FromArgb(255, 255, 82, 82)),
                _ => ("•", Theme.Secondary),
            };
            rank.Children.Add(Theme.Text(mark, 11, FontWeights.Bold, color));
            rank.Children.Add(Theme.Text(t.Rank, 15, FontWeights.Bold, Theme.OnSurface));
            Grid.SetColumn(rank, 1);
            g.Children.Add(rank);
        }
        text.Children.Add(Theme.Text(t.Title, 14, FontWeights.Bold, Theme.OnSurface));
        text.Children.Add(Theme.Text(t.Artist, 14, FontWeights.Normal, Theme.Secondary));
        Grid.SetColumn(text, t.Rank != null ? 2 : 1);
        g.Children.Add(text);
        Anim.Pressable(art);
        g.Tapped += (_, _) => _ = PlayerService.Instance.PlaySong(t);
        g.RightTapped += (_, e) => { e.Handled = true; TrackMenu.Show(g, t, null, e.GetPosition(null)); };
        return g;
    }
}

/// <summary>
/// 검색 결과 — 다른 화면처럼 왼쪽 여백 선에 붙인 860px 칸에
/// 필터 칩(노래 · 동영상 · 아티스트 · 앨범 …) / 고친 검색어 / 맨 위 결과 카드(재생 · 저장) / 갈래별 목록
/// </summary>
public sealed class SearchView : ScrollPage
{
    private readonly StackPanel _col = new() { MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left, Spacing = 0 };
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = 12 };
    private readonly StackPanel _results = new();
    private CancellationTokenSource? _cts;
    private string _query = "";
    private string? _filter;
    private bool _recovered;

    public SearchView()
    {
        Body.Padding = new Thickness(Left, 24, Right, 0);
        var chipScroll = ShelvesView.HorizontalRow(out var _);
        chipScroll.Content = _chips;
        chipScroll.Margin = new Thickness(0, 0, 0, 16);
        _col.Children.Add(chipScroll);
        _col.Children.Add(_results);
        Body.Children.Add(_col);
        Body.Children.Add(BottomSpace());
        SizeChanged += (_, _) => _col.Width = Math.Min(860, Math.Max(0, ActualWidth - Left - Right));
    }

    public void Search(string q)
    {
        _query = q;
        _filter = null;
        _recovered = false;
        Run();
    }

    private async void Run()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        // 고른 표시는 응답을 기다리지 않고 바로 옮긴다
        foreach (var (c, pill) in _pills) pill.Set(_filter != null && c.Params == _filter);
        _results.Children.Clear();
        var status = Theme.Text("", 15, FontWeights.SemiBold, Theme.Secondary);
        status.Margin = new Thickness(8, 8, 0, 0);
        _results.Children.Add(Skeleton.Search(chips: _chips.Children.Count == 0, filtered: _filter != null));
        try
        {
            var data = await InnerTube.Instance.Search(_query, _filter, cts.Token);
            if (cts.IsCancellationRequested) return;
            // 로그아웃 상태 검색엔 노래가 없다 — 세션을 살려서 다시 찾고, 안 되면 로그인을 먼저 보여 준다
            var loggedOut = InnerTube.Instance.LoggedOut;
            if (loggedOut && !_recovered)
            {
                _recovered = true;
                var back = await LoginWindow.Recover();
                if (cts.IsCancellationRequested) return;
                if (back) { Run(); return; }
            }
            Skeleton.Leave(_results);
            _results.Children.Clear();
            BuildChips(data.Chips);
            if (loggedOut)
            {
                var login = ShelvesView.LoginCard();
                login.Margin = new Thickness(0, 0, 0, 16);
                _results.Children.Add(login);
            }
            if (data.Corrected != null)
            {
                var c = Theme.Text($"수정된 검색어에 대한 결과: {data.Corrected}", 14, FontWeights.SemiBold, Theme.Secondary);
                c.Margin = new Thickness(8, 0, 0, 16);
                _results.Children.Add(c);
            }
            if (data.Top == null && data.Sections.Count == 0)
            {
                status.Text = $"'{_query}' 검색 결과 없음";
                _results.Children.Add(status);
                return;
            }
            var delay = 0;
            void Add(FrameworkElement el)
            {
                _results.Children.Add(el);
                Anim.Fill(el, delay);
                delay = Math.Min(delay + 30, 180);
            }
            if (data.Top != null) Add(TopCard(data.Top));
            foreach (var it in data.TopMore) Add(Row(it, data.TopMore));
            foreach (var sec in data.Sections)
            {
                if (sec.Title.Length > 0 && (_filter == null || data.Sections.Count > 1))
                {
                    var head = new Grid { Margin = new Thickness(8, 32, 0, 12) };
                    head.Children.Add(Theme.Text(sec.Title, Theme.Heading, FontWeights.ExtraBold, Theme.OnSurface));
                    // 갈래마다 '모두 보기' — 그 갈래의 필터 칩을 고른 것과 같다 (YT Music 검색)
                    if (_filter == null && data.Chips.FirstOrDefault(c => c.Text == sec.Title && c.Params != null) is { } chip)
                    {
                        var all = new Border
                        {
                            Height = 32,
                            CornerRadius = new CornerRadius(16),
                            Padding = new Thickness(14, 0, 14, 0),
                            BorderBrush = Theme.B(Color.FromArgb(70, 255, 255, 255)),
                            BorderThickness = new Thickness(1),
                            Background = new SolidColorBrush(Colors.Transparent),
                            HorizontalAlignment = HorizontalAlignment.Right,
                            Child = Theme.Text("모두 보기", 13, FontWeights.SemiBold, Theme.OnSurface),
                        };
                        ((TextBlock)all.Child).VerticalAlignment = VerticalAlignment.Center;
                        Anim.FadeBg(all);
                        all.PointerEntered += (_, _) => all.Background = Theme.B(Theme.ChipHover);
                        all.PointerExited += (_, _) => all.Background = new SolidColorBrush(Colors.Transparent);
                        Anim.Pressable(all);
                        all.Tapped += (_, _) => { _filter = chip.Params; Run(); };
                        head.Children.Add(all);
                    }
                    Add(head);
                }
                foreach (var it in sec.Items) Add(Row(it, sec.Items));
            }
            Scroller.ChangeView(null, 0, null, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Log.Error("검색 실패", e);
            if (cts.IsCancellationRequested) return;
            Skeleton.Leave(_results);
            _results.Children.Clear();
            _results.Children.Add(Notice.Retry(Notice.Say("검색 실패", e), Run, new Thickness(8, 8, 0, 0)));
        }
    }

    private readonly List<(Chip Chip, ChipPill Pill)> _pills = new();
    private string _pillsFor = "";

    /// <summary>필터 칩 — 고른 칩은 흰 바탕, 다시 누르면 필터 해제. 같은 검색어에서 칩 구성이 그대로면 줄을 다시 만들지 않는다</summary>
    private void BuildChips(List<Chip> chips)
    {
        // 걸러 낸 결과에 칩이 안 오면 해제할 수 있게 있던 줄을 둔다
        if (_pillsFor == _query && _filter != null && chips.Count == 0) return;
        if (_pillsFor == _query && chips.Select(c => c.Text).ToHashSet().SetEquals(_pills.Select(p => p.Chip.Text))) return;
        _pillsFor = _query;
        _pills.Clear();
        _chips.Children.Clear();
        foreach (var c in chips)
        {
            var pill = new ChipPill(c.Text, c.Selected || (_filter != null && c.Params == _filter), Theme.Selected);
            pill.Tapped += (_, _) =>
            {
                _filter = pill.On ? null : c.Params;
                Run();
            };
            _pills.Add((c, pill));
            _chips.Children.Add(pill);
        }
    }

    private static void Open(SearchItem it, List<SearchItem> siblings)
    {
        if (it.Track is { } t)
        {
            _ = PlayerService.Instance.PlaySong(t, fromSearch: true);
            return;
        }
        if (it.BrowseId != null) App.MainWin?.OpenBrowse(it.BrowseId);
    }

    /// <summary>검색 결과 → 메뉴 · 동작에 쓰는 카드</summary>
    private static Card CardOf(SearchItem it) =>
        new(it.Title, it.Subtitle, it.Thumb, false, it.Track?.VideoId, it.PlaylistId, it.BrowseId, it.PageType) { Menu = it.Menu };

    /// <summary>⋮ · 우클릭 메뉴 — 곡이면 곡 메뉴, 아니면 YT 가 준 카드 메뉴</summary>
    private static void ShowMenu(FrameworkElement at, SearchItem it, Point? pos)
    {
        if (it.Track is { } t) TrackMenu.Show(at, t with { Menu = t.Menu ?? it.Menu }, null, pos);
        else TrackMenu.ShowCard(at, CardOf(it), pos ?? at.TransformToVisual(null).TransformPoint(new Point(-220, 36)));
    }

    /// <summary>
    /// 맨 위 결과 — 100px 아트, 큰 제목, YT 가 준 버튼 그대로 (곡: 재생 · 저장 / 앨범: 재생 · 셔플 · 저장 /
    /// 아티스트: 셔플 · 믹스 · 구독 …), 첫 버튼은 흰 알약. 켜고 끄는 버튼(보관함 · 구독)은 누르면 글자가 바뀐다
    /// </summary>
    private FrameworkElement TopCard(SearchItem it)
    {
        var g = new Grid { Padding = new Thickness(20), ColumnSpacing = 16, RowSpacing = 16 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var art = new Cover(it.Thumb, 100, 100, 178, it.Round ? 50 : 10);
        if (it.Track != null) art.FollowPlaying(it.Track.VideoId);
        else if (!it.Round) art.FollowSource(it.PlaylistId, it.BrowseId);
        g.Children.Add(art);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
        var name = Theme.Text(it.Title, 24, FontWeights.ExtraBold, Theme.OnSurface);
        text.Children.Add(name);
        text.Children.Add(Theme.Text(it.Subtitle, 15, FontWeights.Normal, Theme.Secondary));
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        var more = new IconButton(40) { Content = Theme.Icon(Icons.More, 22, Colors.White), VerticalAlignment = VerticalAlignment.Top };
        Tip.Set(more, "작업 메뉴");
        more.Click += () => ShowMenu(more, it, null);
        Grid.SetColumn(more, 2);
        g.Children.Add(more);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        var card = CardOf(it);
        if (it.Buttons is { Count: > 0 } list)
        {
            for (var i = 0; i < list.Count && i < 4; i++) buttons.Children.Add(YtButton(list[i], i == 0, it, card));
        }
        else
        {
            buttons.Children.Add(Pill(it.Track != null ? "재생" : "열기", true, Icons.Play, out _, _ => Open(it, new())));
            if (it.Track is { } t)
                buttons.Children.Add(Pill("저장", false, Icons.PlaylistAddPath, out _, at => _ = TrackMenu.RunEndpoint(
                    new JsonObject { ["addToPlaylistEndpoint"] = new JsonObject { ["videoId"] = t.VideoId } }.ToJsonString(), "저장", at, card)));
        }
        Grid.SetRow(buttons, 1);
        Grid.SetColumnSpan(buttons, 3);
        g.Children.Add(buttons);
        var box = new Border
        {
            CornerRadius = new CornerRadius(Theme.RadiusCard),
            Background = Theme.B(Color.FromArgb(26, 255, 255, 255)),
            Child = g,
            Margin = new Thickness(0, 0, 0, 24),
        };
        if (it.Track is { } track) StreamResolver.HoverPrefetch(box, () => track.VideoId);
        box.Tapped += (_, _) => ArtFlight.Offer(art, name, () => Open(it, new()));
        box.RightTapped += (_, e) => { e.Handled = true; ShowMenu(box, it, e.GetPosition(null)); };
        return box;
    }

    /// <summary>YT 카드 버튼 하나 — 누르면 YT 가 준 동작 그대로. 곡 재생은 '검색에서 튼 곡'(자동재생 토글)으로</summary>
    private static FrameworkElement YtButton(YtMenuItem b, bool primary, SearchItem it, Card card)
    {
        var toggled = b.Toggle && b.Toggled;
        string TextOf() => toggled && !string.IsNullOrEmpty(b.ToggledText) ? b.ToggledText! : b.Text;
        string IconOf() => TrackMenu.IconOf(toggled ? b.ToggledIcon ?? b.Icon : b.Icon, TextOf());
        Action<string, string>? set = null;
        var pill = Pill(TextOf(), primary, IconOf(), out set, async at =>
        {
            var ep = toggled ? b.ToggledEndpoint ?? b.Endpoint : b.Endpoint;
            if (it.Track is { } t && ep != null && ep.Contains("\"watchEndpoint\"") && !ep.Contains("playlistId"))
            {
                _ = PlayerService.Instance.PlaySong(t, fromSearch: true);
                return;
            }
            var ok = await TrackMenu.RunEndpoint(ep, TextOf(), at, card);
            if (!ok)
            {
                if (ep == null) Toast.Show("지원하지 않는 버튼");
                return;
            }
            if (!b.Toggle) return;
            toggled = !toggled;
            set?.Invoke(TextOf(), IconOf());
        });
        return pill;
    }

    private static FrameworkElement Pill(string text, bool primary, string icon, out Action<string, string> set, Action<FrameworkElement> click)
    {
        var fg = primary ? Colors.Black : Colors.White;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var label = Theme.Text(text, 14, FontWeights.SemiBold, fg);
        label.VerticalAlignment = VerticalAlignment.Center;
        FrameworkElement MakeIcon(string i) => i == Icons.Play ? Theme.Icon(i, 18, fg) : Theme.Icon(i, 18, fg, stroke: true, strokeWidth: 1.8);
        row.Children.Add(MakeIcon(icon));
        row.Children.Add(label);
        var b = new Border
        {
            MinWidth = 112,
            Height = 36,
            Padding = new Thickness(18, 0, 20, 0),
            CornerRadius = new CornerRadius(18),
            Background = primary ? Theme.B(Colors.White) : new SolidColorBrush(Colors.Transparent),
            BorderBrush = primary ? null : Theme.B(Color.FromArgb(70, 255, 255, 255)),
            BorderThickness = new Thickness(primary ? 0 : 1),
            Child = row,
        };
        if (primary) SmoothShape.Pill(b, Colors.White);
        else
        {
            Anim.FadeBg(b);
            b.PointerEntered += (_, _) => b.Background = Theme.B(Theme.ChipHover);
            b.PointerExited += (_, _) => b.Background = new SolidColorBrush(Colors.Transparent);
        }
        set = (t, i) =>
        {
            label.Text = t;
            row.Children[0] = MakeIcon(i);
            Anim.Pop(row, 0, new Vector2(0.5f, 0.5f));
        };
        Anim.Pressable(b);
        b.Tapped += (_, e) => { e.Handled = true; click(b); };
        return b;
    }

    /// <summary>결과 한 줄 — 56px 아트(아티스트는 동그라미), 제목 Bold, '노래 • MC몽 • 2175만회 재생'</summary>
    private static FrameworkElement Row(SearchItem it, List<SearchItem> siblings)
    {
        var g = new ClickGrid { Height = 80, Background = new SolidColorBrush(Colors.Transparent) };
        var hover = new Border { CornerRadius = new CornerRadius(14), Background = Theme.B(Theme.ChipHover) };
        Anim.V(hover).Opacity = 0;
        g.Children.Add(hover);
        var inner = new Grid { Margin = new Thickness(8, 0, 8, 0), ColumnSpacing = 16 };
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var art = new Cover(it.Thumb, 56, 56, 100, it.Round ? 28 : 6) { VerticalAlignment = VerticalAlignment.Center };
        if (it.Track != null) art.FollowPlaying(it.Track.VideoId);
        else if (!it.Round) art.FollowSource(it.PlaylistId, it.BrowseId);
        inner.Children.Add(art);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
        var name = Theme.Text(it.Title, 15, FontWeights.Bold, Theme.OnSurface);
        text.Children.Add(name);
        text.Children.Add(Theme.Text(it.Subtitle, 14, FontWeights.Normal, Theme.Secondary));
        Grid.SetColumn(text, 1);
        inner.Children.Add(text);
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // 마우스를 올리면 오른쪽에 ⋮ (YT Music 검색 결과 줄)
        var more = new IconButton(40) { Content = Theme.Icon(Icons.More, 22, Colors.White), VerticalAlignment = VerticalAlignment.Center };
        Tip.Set(more, "작업 메뉴");
        more.Click += () => ShowMenu(more, it, null);
        Anim.V(more).Opacity = 0;
        more.IsHitTestVisible = false;
        Grid.SetColumn(more, 2);
        inner.Children.Add(more);
        // 곡이면 아트 위에 재생 덮개
        FrameworkElement? overlay = null;
        if (it.Track != null)
        {
            StreamResolver.HoverPrefetch(g, () => it.Track.VideoId);
            // 아트 자체를 어둡게 + 재생 아이콘 (둥근 덮개를 따로 얹으면 모서리가 깨져 보였다)
            overlay = Theme.Icon(Icons.Play, 22, Colors.White);
            Anim.V(overlay).Opacity = 0;
            art.Children.Add(overlay);
        }
        g.Children.Add(inner);
        g.PointerEntered += (_, _) =>
        {
            Anim.Opacity(hover, 1, 160);
            Anim.Opacity(more, 1, 160);
            more.IsHitTestVisible = true;
            if (overlay != null) { Anim.Opacity(overlay, 1, 160); art.Dim(true); }
        };
        g.PointerExited += (_, _) =>
        {
            Anim.Opacity(hover, 0, 240);
            Anim.Opacity(more, 0, 200);
            more.IsHitTestVisible = false;
            if (overlay != null) { Anim.Opacity(overlay, 0, 200); art.Dim(false); }
        };
        Anim.Pressable(art);
        g.Tapped += (_, _) => ArtFlight.Offer(art, name, () => Open(it, siblings));
        g.RightTapped += (_, e) =>
        {
            e.Handled = true;
            ShowMenu(g, it, e.GetPosition(null));
        };
        return g;
    }
}
