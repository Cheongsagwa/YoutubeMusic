using Microsoft.UI.Input;
using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>One UI 알약 탭 — 둥근 트랙 안에서 고른 탭만 알약으로 채워지고, 알약이 스프링으로 미끄러진다</summary>
public sealed class PillTabs : Grid
{
    private readonly Border _pill = new() { CornerRadius = new CornerRadius(18), Background = Theme.B(Theme.Selected), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Grid _items = new();
    private readonly List<TextBlock> _labels = new();
    public int Selected { get; private set; }
    public event Action<int>? Changed;
    /// <summary>탭을 우클릭 (가사 탭 = 출처 고르기)</summary>
    public new event Action<int>? RightTapped;

    public PillTabs(params string[] names)
    {
        Height = 44;
        Padding = new Thickness(4);
        CornerRadius = new CornerRadius(22);
        Background = Theme.B(Theme.Chip);
        Children.Add(_pill);
        Children.Add(_items);
        for (var i = 0; i < names.Length; i++)
        {
            _items.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = Theme.Text(names[i], 15, FontWeights.SemiBold, Theme.Secondary);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.VerticalAlignment = VerticalAlignment.Center;
            var hit = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
            hit.Children.Add(label);
            var idx = i;
            Anim.Hand(hit);
            hit.Tapped += (_, _) => Select(idx);
            hit.RightTapped += (_, e) => { e.Handled = true; RightTapped?.Invoke(idx); };
            hit.PointerPressed += (_, _) => Anim.Scale(label, 0.94f, 0.9f, 30);
            hit.PointerReleased += (_, _) => Anim.Scale(label, 1f);
            hit.PointerExited += (_, _) => Anim.Scale(label, 1f);
            Grid.SetColumn(hit, i);
            _items.Children.Add(hit);
            _labels.Add(label);
        }
        SizeChanged += (_, _) => Place(false);
        Loaded += (_, _) => Place(false);
        Select(0, false);
    }

    public void Select(int i, bool notify = true)
    {
        Selected = i;
        for (var k = 0; k < _labels.Count; k++)
        {
            _labels[k].Foreground = Theme.B(k == i ? Theme.OnSurface : Theme.Secondary);
            _labels[k].FontWeight = k == i ? FontWeights.Bold : FontWeights.SemiBold;
        }
        Place(true);
        if (notify) Changed?.Invoke(i);
    }

    private void Place(bool animate)
    {
        if (_labels.Count == 0 || ActualWidth <= 0) return;
        var w = (ActualWidth - 8) / _labels.Count;
        _pill.Width = w;
        var to = new Vector3((float)(w * Selected), 0, 0);
        if (animate) Anim.Translate(_pill, to, 0.75f, 55);
        else Anim.SetTranslation(_pill, to);
    }
}

/// <summary>
/// 재생 화면 (pear-desktop One UI 테마의 재생 화면과 같은 배치) — 아래에서 스프링으로 올라온다.
/// 왼쪽: 노래/동영상 전환 + 큰 앨범아트 / 오른쪽: 450px 유리 패널 [다음 트랙 | 가사 | 댓글 | 관련 항목]
/// </summary>
public sealed class PlayerView : Grid
{
    private readonly PlayerService _p = PlayerService.Instance;
    private readonly Border _art = new() { CornerRadius = new CornerRadius(Theme.RadiusCard) };
    private readonly ArtView _artView = new((float)Theme.RadiusCard, 670);
    private readonly MediaPlayerElement _videoView = new() { AreTransportControlsEnabled = false, Stretch = Stretch.UniformToFill };
    private readonly Grid _artBox = new() { Width = 670, Height = 648, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _artHolder = new();
    private readonly Grid _artStack = new();
    /// <summary>아트 위 전체 화면 버튼 (뮤직비디오일 때만)</summary>
    private IconButton _fsButton = null!;
    /// <summary>전체 화면일 때 창 전체를 덮는 검은 판 (영상을 여기로 옮겨 붙인다)</summary>
    private Grid? _fsHost;
    private bool _portrait, _arranged;
    /// <summary>아트 칸 비율의 세로 (가로 670 기준) — 노래 648, 영상 · 16:9 썸네일 377</summary>
    private double _artH = 648;
    /// <summary>아트 뒤 번지는 빛 (pear ambient-mode)</summary>
    private readonly AmbientGlow _glow = new();
    /// <summary>아트의 그림자만 드리우는 받침 — 그림이 날아오는 동안 그림과 따로 서서히 짙어지게</summary>
    private readonly Border _artShadow = new()
    {
        IsHitTestVisible = false, CornerRadius = new CornerRadius(Theme.RadiusCard),
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Shadow = new ThemeShadow(), Translation = new Vector3(0, 0, 40),
    };
    private bool _haloShown = true;
    private readonly PillTabs _tabs = new("다음 트랙", "가사", "댓글", "관련 항목");
    private readonly StackPanel _queue = new();
    private readonly ScrollViewer _queueScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
    private readonly WheelMotion _queueMotion;
    private readonly Grid _queueTab = new();
    private readonly TextBlock _source = Theme.Text("", 16, FontWeights.Bold, Theme.OnSurface);
    private readonly OneToggle _autoplay;
    private Grid _autoRow = null!;
    private Grid _queueHead = null!;
    private readonly LyricsView _lyrics = new();
    private readonly Grid _lyricsTab = new();
    private readonly LyricsSourceBar _sourceBar = new();
    private readonly CommentsView _comments = new();
    private readonly ScrollViewer _related = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
    private readonly Grid _relatedTab;
    private readonly StackPanel _relatedList = new() { Spacing = 8 };
    private string? _relatedFor;
    private readonly List<TrackRow> _rows = new();
    /// <summary>곡마다 한 번 만든 줄을 다시 쓴다 (칩을 바꾸거나 곡을 넣을 때마다 수백 줄을 새로 만들지 않게)</summary>
    private readonly Dictionary<Track, TrackRow> _rowCache = new(ReferenceEqualityComparer.Instance);
    private bool _queueDirty;
    private readonly DispatcherQueueTimer _fillTimer;
    private int _seenFrom, _seenTo = -1;
    private readonly Grid _panel;
    private readonly Grid _left = new();
    public bool IsOpen { get; private set; }

    public PlayerView()
    {
        Background = new SolidColorBrush(Colors.Transparent);
        Padding = new Thickness(56, 54, 56, Theme.BarHeight + Theme.FloatGap * 2 + 28);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(450) });
        ColumnSpacing = 56;
        // 세로 모니터에서는 위에 아트, 아래에 패널 (Arrange)
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });
        SizeChanged += (_, e) =>
        {
            if (e.PreviousSize.Width > 0) StopArt();
            Arrange();
        };

        // ── 왼쪽: 노래/동영상 + 앨범아트 ──
        var left = _left;
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var av = new AvToggle { Margin = new Thickness(0, 0, 0, 24) };
        left.Children.Add(av);
        // 뮤직비디오는 아트 자리에서 화면으로 (재생기 하나를 그대로 붙인다)
        var artStack = _artStack;
        artStack.Children.Add(_artView);
        _videoView.SetMediaPlayer(_p.Media);
        _videoView.Visibility = Visibility.Collapsed;
        _videoView.DoubleTapped += (_, _) => ToggleFullScreen();
        artStack.Children.Add(_videoView);
        artStack.Children.Add(HoverChrome(_art, false, out _fsButton));
        _fsButton.Visibility = Visibility.Collapsed;
        _art.Child = artStack;
        EnablePullDown();
        _p.VideoChanged += OnVideo;
        _artBox.Children.Add(_glow);
        _artBox.Children.Add(_artShadow);
        _artBox.Children.Add(_art);
        // 창 크기에 맞춰 아트 칸을 키우고 줄인다 (비율 유지). Viewbox 로 늘리면 읽어 둔 그림이 그대로 확대돼 흐려져서 칸 크기를 직접 바꾼다
        var artHolder = _artHolder;
        artHolder.Children.Add(_artBox);
        artHolder.SizeChanged += (_, _) => FitArt();
        Grid.SetRow(artHolder, 1);
        left.Children.Add(artHolder);
        Children.Add(left);

        // ── 오른쪽: 유리 패널 ──
        _panel = new Grid
        {
            CornerRadius = new CornerRadius(32),
            Background = Theme.Glass(0.32, Color.FromArgb(255, 30, 30, 34)),
            Padding = new Thickness(12),
        };
        _panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _panel.Children.Add(_tabs);
        var content = new Grid { Margin = new Thickness(0, 8, 0, 0) };

        // 다음 트랙: 출처 머리 + 자동재생 + 목록
        _queueTab.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _queueTab.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _queueTab.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // 자동재생 줄이 없으면 목록과의 간격을 [저장] 위쪽 간격(탭과 20)과 같게
        var head = _queueHead = new Grid { Margin = new Thickness(8, 12, 8, 8) };
        var headText = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 96, 0) };
        // 출처 이름만 — '재생 중인 트랙 출처' 같은 설명 글씨 없이 자리로 알 수 있다
        headText.Children.Add(_source);
        head.Children.Add(headText);
        var save = new Border { Height = 32, CornerRadius = new CornerRadius(16), Background = Theme.B(Theme.Chip), Padding = new Thickness(12, 0, 14, 0), HorizontalAlignment = HorizontalAlignment.Right };
        var saveRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        saveRow.Children.Add(Theme.Icon(20, Colors.White, Icons.PlaylistAdd));
        var saveText = Theme.Text("저장", 14, FontWeights.SemiBold, Theme.OnSurface);
        saveText.VerticalAlignment = VerticalAlignment.Center;
        saveRow.Children.Add(saveText);
        save.Child = saveRow;
        Tip.Set(save, "재생목록에 저장");
        save.Tapped += (_, _) => SaveQueue(save);
        Anim.Pressable(save);
        head.Children.Add(save);
        _queueTab.Children.Add(head);
        var autoRow = _autoRow = new Grid { Height = 52, Margin = new Thickness(8, 0, 8, 4), Padding = new Thickness(8, 0, 2, 0), Background = new SolidColorBrush(Colors.Transparent) };
        autoRow.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(260) };
        var autoText = Theme.Text("자동재생", 14, FontWeights.Bold, Theme.OnSurface);
        autoText.VerticalAlignment = VerticalAlignment.Center;
        autoRow.Children.Add(autoText);
        _autoplay = new OneToggle(_p.Autoplay) { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _autoplay.Toggled += on => _p.Autoplay = on;
        autoRow.Children.Add(_autoplay);
        // 줄 아무 데나 눌러도 켜고 끈다
        Anim.Hand(autoRow);
        autoRow.Tapped += (_, _) =>
        {
            var on = !_p.Autoplay;
            _autoplay.Set(on, true);
            _p.Autoplay = on;
        };
        Grid.SetRow(autoRow, 1);
        _queueTab.Children.Add(autoRow);
        _queueScroll.Content = _queue;
        _queueMotion = new WheelMotion(_queueScroll);
        _queueScroll.ViewChanged += (_, _) => FillSeen();
        _queueScroll.SizeChanged += (_, _) => FillSeen();
        _fillTimer = DispatcherQueue.CreateTimer();
        _fillTimer.Interval = TimeSpan.FromMilliseconds(16);
        _fillTimer.Tick += (_, _) => FillNear();
        var queueViewport = EdgeMask.PanelViewport(_queueScroll);
        Grid.SetRow(queueViewport, 2);
        _queueTab.Children.Add(queueViewport);
        content.Children.Add(_queueTab);

        // 가사 탭: 출처 고르기 카드 + 가사
        _lyricsTab.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _lyricsTab.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // 출처 카드는 평소엔 숨겨 둔다 — '가사' 탭을 우클릭하면 펼치고(다시 우클릭하면 접힘), 마우스가 떠나고 3초 뒤 접힌다
        _lyricsTab.Children.Add(_sourceBar.Host);
        _tabs.RightTapped += i => { if (i != 1) return; if (_tabs.Selected != 1) _tabs.Select(1); _sourceBar.Toggle(); };
        Grid.SetRow(_lyrics, 1);
        _lyricsTab.Children.Add(_lyrics);
        content.Children.Add(_lyricsTab);
        content.Children.Add(_comments);
        _related.Content = _relatedList;
        _ = new WheelMotion(_related);
        _relatedTab = EdgeMask.PanelViewport(_related);
        content.Children.Add(_relatedTab);
        Grid.SetRow(content, 1);
        _panel.Children.Add(content);
        Grid.SetColumn(_panel, 1);
        Children.Add(_panel);
        ShowTab(0);
        _tabs.Changed += ShowTab;

        _p.TrackChanged += OnTrack;
        _p.QueueChanged += BuildQueue;
        if (_p.PlayingVideo) OnVideo();
        OnTrack();
        BuildQueue();
        Visibility = Visibility.Collapsed;
    }

    private int _lastTab, _transition;
    private Vector3 _homeOffset, _homeScale = Vector3.One;
    private bool _pulling;
    private void EnablePullDown()
    {
        Point start = default;
        double distance = 0;
        long when = 0;
        _art.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(null);
            if (!IsOpen || _p.PlayingVideo || !point.Properties.IsLeftButtonPressed) return;
            start = point.Position;
            distance = 0;
            when = Environment.TickCount64;
            _pulling = _art.CapturePointer(e.Pointer);
            if (_pulling) StopArt();
        };
        _art.PointerMoved += (_, e) =>
        {
            if (!_pulling) return;
            distance = Math.Max(0, e.GetCurrentPoint(null).Position.Y - start.Y);
            _pulled = distance * 0.8;
            Anim.SetTranslation(this, new Vector3(0, (float)_pulled, 0));
            Anim.V(this).Opacity = (float)Math.Max(0.55, 1 - distance / Math.Max(1, ActualHeight));
        };
        void Finish(bool cancel)
        {
            if (!_pulling) return;
            _pulling = false;
            if (!IsOpen) return;
            if (!cancel && (distance > Math.Clamp(ActualHeight * 0.18, 72, 150) ||
                (distance > 42 && distance / Math.Max(1, Environment.TickCount64 - when) > 0.65)))
                App.MainWin?.ClosePlayer();
            else
            {
                _pulled = 0;
                Anim.TranslateTo(this, Vector3.Zero, 360);
                Anim.Opacity(this, 1, 220);
            }
        }
        _art.PointerReleased += (_, e) => { Finish(false); _art.ReleasePointerCapture(e.Pointer); };
        _art.PointerCaptureLost += (_, _) => Finish(true);
    }

    private double _pulled;
    private int _artGen;
    private ArtView? _lender;
    internal const int OpenMs = 760, CloseMs = 600;
    internal bool ArtFlying => _lender != null;

    /// <summary>
    /// 재생 바의 앨범아트가 바 위로 떠올라 재생 화면의 큰 그림 자리로 간다 (닫을 때는 반대로, 도중에 되돌리면 그 자리에서).
    /// 화면은 투명한 데서 떠오르므로 그림을 화면에 붙여 움직이면 거의 다 가서야 보인다 → 그림만 따로 맨 위에서 움직인다
    /// </summary>
    private bool FlyArt(bool opening)
    {
        if (App.MainWin is not { } w || !Anim.Enabled || _p.PlayingVideo) return false;
        var (fly, bar) = (w.PlayerArt, w.Bar.Art);
        if (bar.Visibility != Visibility.Visible || bar.ActualWidth < 1 || _artBox.ActualWidth < 1 || bar.XamlRoot != XamlRoot || fly.Layer.XamlRoot != XamlRoot) return false;
        var small = fly.PoseOf(bar, 12);
        var big = fly.PoseOf(_artBox, Theme.RadiusCard);
        var from = fly.Now ?? (opening ? small : big with { At = new Rect(big.At.X, big.At.Y + _pulled, big.At.Width, big.At.Height) });
        StopArt();
        var url = _p.Current?.Thumb;
        _lender = _artView;
        var image = _artView.Lend(url);
        if (image == null) { _lender = bar; image = bar.Lend(url); }
        if (image == null) return false;
        var v = Anim.V(_artBox);
        v.StopAnimation("Scale");
        v.Scale = Vector3.One;
        Anim.SetTranslation(_artBox, Vector3.Zero);
        var a = Anim.V(_art);
        a.StopAnimation("Opacity");
        a.Opacity = 0;
        FadeHalo(opening);
        var b = Anim.V(bar);
        b.StopAnimation("Opacity");
        b.Opacity = 0;
        fly.Fly(image, null, from, opening ? big : small, opening ? OpenMs : CloseMs);
        LandArt(opening, _artGen);
        return true;
    }

    private async void LandArt(bool opening, int gen)
    {
        if (opening)
        {
            // 날아온 그림이 거의 앉으면 그 밑에서 진짜 그림이 먼저 떠오른다 (일찍 켜면 움직이는 그림 가장자리로 비친다)
            await Task.Delay(OpenMs - 160);
            if (gen != _artGen) return;
            Anim.Opacity(_art, 1, 180);
            await Task.Delay(200);
        }
        else await Task.Delay(CloseMs + 20);
        if (gen == _artGen) StopArt(140);
    }

    /// <summary>날던 그림을 치우고 양쪽 그림을 되돌린다 — 재생 화면이 열려 있는 동안 재생 바 쪽은 비워 둔다 (곡 · 영상 · 창 크기가 바뀌거나 끌어내릴 때도)</summary>
    private async void StopArt(int fade = 0)
    {
        _artGen++;
        if (_lender is not { } lender) return;
        _lender = null;
        var bar = App.MainWin?.Bar;
        foreach (var el in new UIElement?[] { _art, bar?.Art })
        {
            if (el == null) continue;
            var v = Anim.V(el);
            v.StopAnimation("Opacity");
            v.Opacity = el == bar?.Art && bar.ArtAway ? 0 : 1;
        }
        if (!_haloShown) ShowHalo();
        App.MainWin?.PlayerArt.Remove(fade);
        if (fade > 0) await Task.Delay(fade + 40);
        if (_lender != lender) lender.GiveBack();
    }

    /// <summary>그림자와 번지는 빛 — 그림이 자리에 가까워질 때부터 천천히 나타나고(앉는 순간 한꺼번에 켜지면 튄다), 떠날 때는 바로 걷힌다</summary>
    private void FadeHalo(bool show)
    {
        _haloShown = show;
        foreach (var el in new UIElement[] { _glow, _artShadow })
        {
            var v = Anim.V(el);
            var c = v.Compositor;
            if (show) { v.StopAnimation("Opacity"); v.Opacity = 0; }
            var a = c.CreateScalarKeyFrameAnimation();
            a.InsertKeyFrame(1, show ? 1 : 0, c.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0), new Vector2(0.55f, 1)));
            a.Duration = TimeSpan.FromMilliseconds(show ? 620 : 140);
            if (show) a.DelayTime = TimeSpan.FromMilliseconds(140);
            v.StartAnimation("Opacity", a);
        }
    }

    private void ShowHalo()
    {
        _haloShown = true;
        foreach (var el in new UIElement[] { _glow, _artShadow })
        {
            var v = Anim.V(el);
            v.StopAnimation("Opacity");
            v.Opacity = 1;
        }
    }

    private void ConnectArt(bool opening, bool fresh)
    {
        bool flew = FlyArt(opening);
        _pulled = 0;
        if (flew) return;
        StopArt();
        var art = App.MainWin?.Bar.Art;
        if (!opening && !_p.PlayingVideo && art?.Visibility == Visibility.Visible && art.XamlRoot == XamlRoot &&
            _artBox.ActualWidth > 0 && _artBox.ActualHeight > 0 && art.ActualWidth > 0)
        {
            // 창 크기가 달라졌을 때 닫히는 위치를 다시 계산한다.
            var at = art.TransformToVisual(_artHolder).TransformPoint(new Point());
            _homeOffset = new Vector3((float)(at.X - (_artHolder.ActualWidth - _artBox.ActualWidth)/2),
                (float)(at.Y - (_artHolder.ActualHeight - _artBox.ActualHeight)/2), 0);
            _homeScale = new Vector3((float)(art.ActualWidth / _artBox.ActualWidth),
                (float)(art.ActualHeight / _artBox.ActualHeight), 1);
        }
        var v = Anim.V(_artBox);
        v.CenterPoint = Vector3.Zero;
        if (fresh && opening)
        {
            _homeOffset = Vector3.Zero;
            _homeScale = Vector3.One;
            if (Anim.Enabled && !_p.PlayingVideo && art?.Visibility == Visibility.Visible &&
                art.ActualWidth > 0 && _artBox.ActualWidth > 0 && _artBox.ActualHeight > 0 && art.XamlRoot == XamlRoot)
            {
                var origin = art.TransformToVisual(_artBox).TransformPoint(new Point(0,0));
                _homeOffset = new Vector3((float)origin.X, (float)origin.Y, 0);
                _homeScale = new Vector3((float)(art.ActualWidth / _artBox.ActualWidth),
                    (float)(art.ActualHeight / _artBox.ActualHeight), 1);
            }
            v.Scale = _homeScale;
            Anim.SetTranslation(_artBox, _homeOffset);
        }
        int ms = opening ? OpenMs : CloseMs;
        v.StartAnimation("Scale", Anim.ScaleAnim(v.Compositor, opening ? Vector3.One : _homeScale, ms));
        Anim.TranslateTo(_artBox, opening ? Vector3.Zero : _homeOffset, ms);
    }

    private void ShowTab(int i)
    {
        var views = new FrameworkElement[] { _queueTab, _lyricsTab, _comments, _relatedTab };
        for (var k = 0; k < views.Length; k++) views[k].Visibility = k == i ? Visibility.Visible : Visibility.Collapsed;
        _lyrics.Active = i == 1 && IsOpen;
        // 닫힌 채로 바꾸면 화면이 열리는 움직임만 보이게 탭은 바로 바꾼다
        if (_lastTab != i && Anim.Enabled && IsOpen)
        {
            Anim.SetTranslation(views[i], new Vector3(Math.Sign(i - _lastTab) * 32, 0, 0));
            Anim.V(views[i]).Opacity = 0;
            Anim.Slide(views[i], Vector3.Zero, 300);
            Anim.Opacity(views[i], 1, 190);
        }
        _lastTab = i;
        if (i == 2) _comments.Load(_p.Current?.VideoId);
        if (i == 3) LoadRelated();
    }

    internal bool OnLyrics => _tabs.Selected == 1;
    public void ShowLyricsTab() { if (!OnLyrics) _tabs.Select(1); }
    public void SelectTab(int i) => _tabs.Select(i);

    public void Open()
    {
        if (IsOpen) return;
        ++_transition;
        IsOpen = true;
        _openedAt = Environment.TickCount64;
        IsHitTestVisible = true;
        bool fresh = Visibility != Visibility.Visible;
        _artView.Settle();
        Visibility = Visibility.Visible;
        if (fresh)
        {
            Anim.V(this).Opacity = 0;
            Anim.SetTranslation(this, Vector3.Zero);
            UpdateLayout();
            FitArt();
            UpdateLayout();
            Anim.Rise(_panel, 40, 420);
        }
        ConnectArt(true, fresh);
        Anim.Slide(this, Vector3.Zero, 300);
        Anim.Opacity(this, 1, 230);
        _lyrics.Active = _tabs.Selected == 1;
        _jumping = fresh;
        if (_queueDirty) BuildQueue();
        else FillSeen();
        if (_tabs.Selected == 2) _comments.Load(_p.Current?.VideoId);
        if (_tabs.Selected == 3) LoadRelated();
        ScrollToCurrent(fresh);
        // 영상 화면(스왑체인)은 부모의 이동 · 투명도를 안 따라서 화면이 다 올라온 뒤에 보인다
        if (_p.PlayingVideo && _fsHost == null)
        {
            _videoView.Visibility = Visibility.Visible;
            Anim.Appear(_videoView, 380, 0);
        }
    }

    public async void Close()
    {
        if (!IsOpen) return;
        int generation = ++_transition;
        IsOpen = false;
        _pulling = false;
        _art.ReleasePointerCaptures();
        IsHitTestVisible = false;
        _lyrics.Active = false;
        // 영상 화면은 내려가는 애니메이션을 안 따라가고 잔상으로 남는다 → 바로 숨김 (Open 에서 다시)
        if (_fsHost == null) _videoView.Visibility = Visibility.Collapsed;
        ConnectArt(false, false);
        Anim.Slide(this, Vector3.Zero, 340);
        Anim.Opacity(this, 0, 340);
        await Task.Delay(Anim.D(340));
        if (generation == _transition && !IsOpen)
        {
            Visibility = Visibility.Collapsed;
            Anim.V(_artBox).Scale = Vector3.One;
            Anim.SetTranslation(_artBox, Vector3.Zero);
        }
    }

    private void OnVideo()
    {
        StopArt();
        var video = _p.PlayingVideo;
        _videoView.Visibility = video && (IsOpen || _fsHost != null) ? Visibility.Visible : Visibility.Collapsed;
        _fsButton.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        if (video) Anim.Appear(_videoView, 0, 0);
        else if (_fsHost != null) ToggleFullScreen();
        var wide = video || _p.Current?.Thumb?.Contains("ytimg.com") == true;
        MorphArt(wide ? 377 : 648);
    }

    /// <summary>창이 세로로 길면(세로 모니터) 2행: 위 아트 · 아래 패널. 가로면 2열: 왼쪽 아트 · 오른쪽 450px 패널</summary>
    private void Arrange()
    {
        if (ActualWidth <= 0) return;
        // Avoid swapping both panes repeatedly as a near-square window crosses the breakpoint.
        var portrait = ActualHeight > ActualWidth + (!_arranged ? 0 : _portrait ? -22 : 22);
        bool animate = _arranged && IsOpen && Anim.Enabled && !_p.PlayingVideo;
        if (portrait == _portrait && _arranged) return;
        _portrait = portrait;
        _arranged = true;
        ColumnDefinitions[1].Width = new GridLength(portrait ? 0 : 450);
        ColumnSpacing = portrait ? 0 : 56;
        RowDefinitions[0].Height = new GridLength(portrait ? 0.85 : 1, GridUnitType.Star);
        RowDefinitions[1].Height = portrait ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        RowSpacing = portrait ? 32 : 0;
        Grid.SetColumn(_panel, portrait ? 0 : 1);
        Grid.SetRow(_panel, portrait ? 1 : 0);
        if (animate)
        {
            Anim.Appear(_panel, 0, portrait ? 18 : -12);
            Anim.Appear(_left, 0, portrait ? -10 : 10);
        }
    }

    /// <summary>
    /// 아트 · 영상 위에 마우스를 올리면 오른쪽 위에 전체 화면 버튼 — 밝은 그림에서도 보이게 버튼 뒤에만 반투명 동그라미.
    /// exit = 전체 화면 안에서 쓰는 것 (나가기 버튼, 모서리 없음)
    /// </summary>
    private Grid HoverChrome(FrameworkElement host, bool exit, out IconButton button)
    {
        var chrome = new Grid();
        var btn = button = new IconButton(44)
        {
            Content = Theme.Icon(exit ? Icons.FullscreenExit : Icons.Fullscreen, 24, Colors.White, true),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = exit ? new Thickness(0, 24, 24, 0) : new Thickness(0, 12, 12, 0),
            IsHitTestVisible = false,
        };
        Tip.Set(btn, exit ? "전체 화면 종료 (Esc)" : "전체 화면");
        btn.Click += ToggleFullScreen;
        // 버튼 안에 넣어 버튼과 같이 숨는다 (노래일 땐 전체 화면이 없다)
        btn.Children.Insert(0, new Border { CornerRadius = new CornerRadius(22), Background = Theme.B(Color.FromArgb(120, 0, 0, 0)) });
        chrome.Children.Add(btn);
        Anim.V(chrome).Opacity = 0;
        host.PointerEntered += (_, _) => { Anim.Opacity(chrome, 1, 180); btn.IsHitTestVisible = true; };
        host.PointerExited += (_, _) => { Anim.Opacity(chrome, 0, 280); btn.IsHitTestVisible = false; };
        return chrome;
    }

    public bool IsFullScreen => _fsHost != null;

    /// <summary>뮤직비디오 전체 화면 ↔ 원래대로 — 영상(MediaPlayerElement)을 창 전체를 덮는 판으로 옮겨 붙이고 창도 전체 화면으로</summary>
    public void ToggleFullScreen()
    {
        if (App.MainWin is not { } w) return;
        if (_fsHost == null)
        {
            if (!_p.PlayingVideo) return;
            _artStack.Children.Remove(_videoView);
            var host = _fsHost = new Grid { Background = Theme.B(Colors.Black) };
            // 전체 화면은 잘리지 않게 다 보이도록, 카드 안에선 칸을 꽉 채워 검은 테두리가 없게
            _videoView.Stretch = Stretch.Uniform;
            host.Children.Add(_videoView);
            host.Children.Add(HoverChrome(host, true, out _));
            w.Root.Children.Add(host);
            w.AppWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen);
            Anim.Appear(host, 0, 0);
        }
        else
        {
            var host = _fsHost;
            _fsHost = null;
            host.Children.Remove(_videoView);
            _videoView.Stretch = Stretch.UniformToFill;
            w.Root.Children.Remove(host);
            _artStack.Children.Insert(1, _videoView);
            w.AppWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped);
        }
    }

    /// <summary>노래(정사각) ↔ 뮤직비디오(16:9) 로 바뀔 때 아트 칸이 뚝 바뀌지 않고 스프링으로 늘었다 줄었다</summary>
    private void MorphArt(double h)
    {
        if (Math.Abs(h - _artH) < 0.5) return;
        if (!IsOpen || !Anim.Enabled) { _artH = h; FitArt(); return; }
        var from = _artH;
        Tween.Run(_artBox, 520, Tween.Out, k => { _artH = from + (h - from) * k; FitArt(); });
    }

    private void FitArt()
    {
        var w = _artHolder.ActualWidth;
        var h = _artHolder.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var s = Math.Min(w / 670, h / _artH);
        _artBox.Width = Math.Floor(670 * s);
        _artBox.Height = Math.Floor(_artH * s);
    }

    private int _artIndex;
    private void OnTrack()
    {
        StopArt();
        var t = _p.Current;
        // 뮤직비디오(동영상 썸네일)는 16:9, 노래는 정사각형에 가깝게 (pear 와 같은 670×648)
        // 뮤직비디오 · 동영상(16:9 썸네일)은 자르지 않고 16:9 그대로 (pear 와 같게), 노래는 670×648. 둘 다 세로 가운데
        var wide = _p.PlayingVideo || t?.Thumb?.Contains("ytimg.com") == true;
        MorphArt(wide ? 377 : 648);
        _artView.Show(t?.Thumb, Math.Sign(_p.Index - _artIndex));
        _artIndex = _p.Index;
        _glow.Show(t?.Thumb);
        if (!IsOpen) { _queueDirty = true; return; }
        for (var i = 0; i < _rows.Count; i++) _rows[i].SetCurrent(i == _p.Index);
        if (_tabs.Selected == 3) LoadRelated();
        if (_tabs.Selected == 2) _comments.Load(t?.VideoId);
        ScrollToCurrent();
    }

    /// <summary>
    /// 다음 트랙 목록 — 고른 곡들, 그 아래 '자동재생 사용 중' + 칩 줄 + 자동재생 곡들 (YT Music 과 같은 배치).
    /// 자동재생을 끄면 아래 구간은 숨긴다
    /// </summary>
    private void BuildQueue()
    {
        BuildRows();
        if (IsOpen) FillSeen();
    }

    /// <summary>
    /// 보이는 줄만 바로 채운다 — 줄 하나에 4 ms 남짓이라, 수백 곡을 한꺼번에 만들면 재생 화면이 1초 가까이 늦게 열렸다.
    /// 둘레의 줄은 FillNear 가 한 프레임에 하나씩 미리 채운다
    /// </summary>
    /// <param name="offset">스크롤이 곧 갈 자리 (없으면 지금 자리)</param>
    private void FillSeen(double? offset = null)
    {
        if (!IsOpen) return;
        var page = (int)(Math.Max(_queueScroll.ViewportHeight, 700) / RowStep) + 1;
        // 목록 위에 칩 · 제목 줄이 있을 수 있어 앞으로 넉넉히
        var first = _jumping ? _p.Index - 2 : (int)((offset ?? _queueScroll.VerticalOffset) / RowStep) - 4;
        (_seenFrom, _seenTo) = (first, first + page + 5);
        for (var i = Math.Max(0, _seenFrom); i <= Math.Min(_rows.Count - 1, _seenTo); i++) _rows[i].Fill();
        if (!_fillTimer.IsRunning && NextNear() != null) _fillTimer.Start();
    }

    private const int RowStep = 70, Near = 24;
    private TrackRow? NextNear()
    {
        for (var d = 1; d <= Near; d++)
            foreach (var i in new[] { _seenTo + d, _seenFrom - d })
                if (i >= 0 && i < _rows.Count && !_rows[i].Filled) return _rows[i];
        return null;
    }

    private void FillNear()
    {
        // 화면이 열리는 움직임이 끝난 뒤에
        if (IsOpen && Environment.TickCount64 - _openedAt < OpenMs) return;
        if (IsOpen && NextNear() is { } row) row.Fill();
        else _fillTimer.Stop();
    }

    /// <summary>화면을 열고 지금 곡 자리로 가기 전 — 스크롤 자리 대신 지금 곡 둘레를 채운다</summary>
    private bool _jumping;
    private long _openedAt;
    private void BuildRows()
    {
        // 닫혀 있으면 열 때 한 번에 (재생 화면 밖에서 목록이 바뀔 때마다 그리지 않게)
        if (!IsOpen)
        {
            _queueDirty = true;
            return;
        }
        bool animateRows = Anim.Enabled && !_queueDirty && _tabs.Selected == 0 &&
            _rows.Count > 0 && _dragSibs.Count == 0 && _gesture == 0 && _queueScroll.ViewportHeight > 0;
        int first = Math.Max(0, (int)(_queueScroll.VerticalOffset / 70) - 4);
        int last = first + (int)(_queueScroll.ViewportHeight / 70) + 9;
        bool stale = _queueDirty;
        _queueDirty = false;
        _source.Text = _p.QueueTitle ?? (_p.Current != null ? $"{_p.Current.Title} 믹스" : "");
        bool repeating = _p.Repeat != RepeatMode.Off;
        _autoRow.Opacity = repeating ? 0.55 : 1;
        _autoplay.Set(_p.Autoplay, !stale);
        bool wasRepeating = _shownRepeat;
        _shownRepeat = repeating;
        if (!stale && (FoldAutoplay() || repeating && !wasRepeating && FoldChips())) return;
        // 접히는 중인 자동재생 구간에 든 줄까지 모두 떼어 놓는다 (다시 쓰는 줄이라 다른 칸에 붙어 있으면 못 넣는다)
        foreach (var r in _rowCache.Values.Concat(_rows)) (r.Parent as Panel)?.Children.Remove(r);
        _autoSection = null;
        _topChips = null;
        _queue.Children.Clear();
        _rows.Clear();
        var q = _p.Queue;
        var autoStart = Math.Min(_p.AutoStart, q.Count);
        // 추천 곡을 받는 동안: 곧 바뀔 곡(지금 곡 뒤) 자리에 스켈레톤
        var waitFrom = repeating || !_p.AutoLoading ? int.MaxValue : Math.Max(_p.Index + 1, _p.ShowAutoplayToggle ? autoStart : 0);
        void AddWait(Panel into)
        {
            if (waitFrom == int.MaxValue) return;
            // 바뀔 곡이 있던 만큼(화면을 채울 만큼까지) 자리를 잡아 보던 위치가 튀지 않게
            int fill = Math.Max(5, (int)(_queueScroll.ViewportHeight / 70) + 1);
            into.Children.Add(Skeleton.Tracks(Math.Clamp(q.Count - waitFrom, 5, fill)));
        }
        void AddRows(int from, int to, Panel into)
        {
            for (var i = from; i < Math.Min(to, waitFrom); i++)
            {
                // 지금 곡은 보이는 모습 그대로 (이어 준 영상으로 볼 땐 영상 제목 · 채널 · 썸네일)
                var row = Row(i == _p.Index && _p.Current is { } cur ? cur : q[i]);
                row.Divider = i < to - 1 && i != _p.Index && i + 1 != _p.Index;
                if (animateRows && i >= first && i <= last)
                {
                    if (row.QueueIndex is int old && old != i)
                    {
                        Anim.SetTranslation(row, new Vector3(0, Math.Clamp(old - i, -2, 2) * 70, 0));
                        Anim.Slide(row, Vector3.Zero, 320);
                    }
                    else if (row.QueueIndex == null) Anim.Appear(row, 0, 10);
                }
                row.QueueIndex = i;
                row.SetCurrent(i == _p.Index);
                _rows.Add(row);
                into.Children.Add(row);
            }
        }
        // 목록에서 빠진 곡의 줄은 버린다
        if (_rowCache.Count > q.Count + 32)
        {
            var keep = new HashSet<Track>(q, ReferenceEqualityComparer.Instance);
            foreach (var k in _rowCache.Keys.Where(k => !keep.Contains(k)).ToList()) _rowCache.Remove(k);
        }
        // 검색에서 튼 곡이 아니면: 알고리즘 칩이 맨 위, 목록은 하나로 (자동재생 토글 없음)
        _autoRow.Visibility = _p.ShowAutoplayToggle ? Visibility.Visible : Visibility.Collapsed;
        _queueHead.Margin = new Thickness(8, 12, 8, _p.ShowAutoplayToggle ? 8 : 20);
        if (repeating)
        {
            _shownAutoplay = false;
            var loop = new StackPanel { Spacing = 2 };
            AddRows(0, _p.QueueEnd, loop);
            _queue.Children.Add(loop);
            return;
        }
        if (!_p.ShowAutoplayToggle)
        {
            if (_p.AutoChips.Count > 0)
            {
                _queue.Children.Add(_topChips = BuildAutoChips());
                if (wasRepeating && !stale) Fold.Grow(_topChips);
            }
            var all = new StackPanel { Spacing = 2 };
            AddRows(0, q.Count, all);
            AddWait(all);
            _queue.Children.Add(all);
            return;
        }
        var user = new StackPanel { Spacing = 2 };
        AddRows(0, autoStart, user);
        _queue.Children.Add(user);

        var autoOn = _p.Autoplay;
        var justOn = autoOn && _shownAutoplay == false;
        _shownAutoplay = autoOn;
        if (!autoOn) return;
        var section = new StackPanel { Spacing = 2 };
        // 자동재생을 막 켰으면 그 구간이 떠오르며 나타난다
        if (justOn) Anim.Rise(section, 0, 520);
        var label = Theme.Text("자동재생 사용 중", 14, FontWeights.Bold, Theme.Secondary);
        label.Margin = new Thickness(16, 24, 8, 12);
        section.Children.Add(label);
        if (_p.AutoChips.Count > 0) section.Children.Add(BuildAutoChips());
        var autoRows = new StackPanel { Spacing = 2 };
        AddRows(autoStart, q.Count, autoRows);
        AddWait(autoRows);
        section.Children.Add(autoRows);
        _queue.Children.Add(section);
        _autoSection = section;
        _autoSectionQueue = q;
    }

    private StackPanel? _autoSection;
    private List<Track>? _autoSectionQueue;

    /// <summary>자동재생을 껐거나 반복을 켰으면 목록을 다시 그리지 않고 그 구간만 흐려지며 접는다 (켤 때 떠오르는 것과 짝)</summary>
    private bool FoldAutoplay()
    {
        if (_autoSection is not { } section || _p.Autoplay || !_p.ShowAutoplayToggle || _shownAutoplay != true ||
            !Anim.Enabled || !section.IsLoaded || !ReferenceEquals(_autoSectionQueue, _p.Queue)) return false;
        _autoSection = null;
        _shownAutoplay = false;
        _rows.RemoveAll(r => section.Children.OfType<Panel>().Any(p => p.Children.Contains(r)));
        Fold.Remove(section);
        return true;
    }

    private bool _shownRepeat;
    /// <summary>목록 맨 위의 칩 줄 (자동재생 토글이 없는 라디오 · 믹스)</summary>
    private FrameworkElement? _topChips;

    /// <summary>라디오에서 반복을 켜면 곡은 그대로고 맨 위 칩 줄만 빠진다 — 그 줄만 접는다</summary>
    private bool FoldChips()
    {
        if (_topChips is not { IsLoaded: true } chips || _p.ShowAutoplayToggle || !Anim.Enabled || _rows.Count != _p.QueueEnd) return false;
        for (var i = 0; i < _rows.Count; i++)
            if (_rows[i].QueueIndex != i || i != _p.Index && !ReferenceEquals(_rows[i].Track, _p.Queue[i])) return false;
        _topChips = null;
        _shownAutoplay = false;
        Fold.Remove(chips);
        return true;
    }

    private ScrollViewer? _chipScroll;
    private bool? _shownAutoplay;

    /// <summary>자동재생 칩 줄 — 36px 알약, 고르면 흰 칩 · 검은 글씨, 휠로 옆으로 넘김 (pear 의 OneUiChip)</summary>
    private FrameworkElement BuildAutoChips()
    {
        var offset = _chipScroll?.HorizontalOffset ?? 0;
        var sv = ShelvesView.HorizontalRow(out var row, pixelFade: false);
        _chipScroll = sv;
        row.Spacing = 8;
        row.Padding = new Thickness(8, _p.ShowAutoplayToggle ? 0 : 14, 8, 12);
        // 칩 줄 위에서는 Shift 없이도 휠로 옆으로
        sv.PointerWheelChanged += (_, e) =>
        {
            var props = e.GetCurrentPoint(sv).Properties;
            if (props.IsHorizontalMouseWheel || sv.ScrollableWidth <= 0) return;
            sv.ChangeView(sv.HorizontalOffset - props.MouseWheelDelta, null, null);
            e.Handled = true;
        };
        for (var i = 0; i < _p.AutoChips.Count; i++)
        {
            var c = _p.AutoChips[i];
            var idx = i;
            var chip = new ChipPill(c.Text, c.Selected, Theme.Selected, 14);
            chip.Tapped += (_, _) => { if (!c.Selected) _ = _p.SelectChip(idx); };
            row.Children.Add(chip);
        }
        sv.Loaded += (_, _) => sv.ChangeView(offset, null, null, true);
        return sv;
    }

    /// <summary>곡의 줄 (처음이면 만들고, 있으면 다시 쓴다)</summary>
    private TrackRow Row(Track t)
    {
        if (_rowCache.TryGetValue(t, out var row)) return row;
        row = new TrackRow(t, later: true);
        row.Click += r => { if (!_justDragged && r.QueueIndex is { } i) _ = _p.PlayAt(i); };
        EnableDrag(row);
        _rowCache[t] = row;
        return row;
    }

    // ── 다음 트랙 줄 끌기 ──
    // 위아래: 잡은 줄이 떠올라 손을 따라가고 다른 줄들이 비켜선다 (놓으면 그 자리로, 휴대폰 앱처럼).
    // 옆으로: 줄이 밀려나며 뒤에 휴지통 — 줄 너비의 1/3 넘게 밀고 놓으면 목록에서 뺀다 (지금 곡은 안 밀린다).
    // 예전엔 Windows 끌어 놓기(반투명 그림 + 흰 줄)를 써서 웹 같았다
    private TrackRow? _dragRow;
    private int _gesture; // 0 없음 · 1 방향 보는 중 · 2 위아래 · 3 옆으로
    private Point _gStart;
    private List<TrackRow> _dragSibs = new();
    private int _dragFrom, _dragTo;
    private double _dragStep, _dragY;
    private bool _justDragged;

    private void EnableDrag(TrackRow row)
    {
        row.PointerPressed += (_, e) =>
        {
            _justDragged = false;
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed || row.QueueIndex == null || _gesture >= 2) return;
            _dragRow = row;
            _gesture = 1;
            _gStart = e.GetCurrentPoint(_queue).Position;
        };
        row.PointerMoved += (_, e) =>
        {
            if (_dragRow != row || _gesture == 0) return;
            var pt = e.GetCurrentPoint(_queue);
            if (!pt.Properties.IsLeftButtonPressed && _gesture == 1) { _gesture = 0; return; }
            double dx = pt.Position.X - _gStart.X, dy = pt.Position.Y - _gStart.Y;
            if (_gesture == 1)
            {
                if (Math.Abs(dx) < 6 && Math.Abs(dy) < 6) return;
                if (Math.Abs(dy) >= Math.Abs(dx)) BeginReorder(row);
                else if (row.QueueIndex != _p.Index) _gesture = 3;
                else { _gesture = 0; return; }
                row.CapturePointer(e.Pointer);
            }
            if (_gesture == 2)
            {
                Reorder(dy);
                // 목록 끝 가까이 끌면 그쪽으로 굴린다
                var y = e.GetCurrentPoint(_queueScroll).Position.Y;
                if (y < 48) _queueScroll.ChangeView(null, _queueScroll.VerticalOffset - 14, null, true);
                else if (y > _queueScroll.ActualHeight - 48) _queueScroll.ChangeView(null, _queueScroll.VerticalOffset + 14, null, true);
            }
            else row.Swipe(dx, Math.Abs(dx) > row.ActualWidth / 3);
            e.Handled = true;
        };
        row.PointerReleased += (_, e) =>
        {
            if (_dragRow != row) return;
            var x = e.GetCurrentPoint(_queue).Position.X - _gStart.X;
            EndGesture(x);
            row.ReleasePointerCapture(e.Pointer);
        };
        row.PointerCaptureLost += (_, _) => { if (_dragRow == row && _gesture >= 2) EndGesture(0); };
    }

    private void BeginReorder(TrackRow row)
    {
        _gesture = 2;
        var panel = (Panel)row.Parent;
        _dragSibs = panel.Children.OfType<TrackRow>().ToList();
        _dragFrom = _dragTo = _dragSibs.IndexOf(row);
        _dragStep = row.ActualHeight + ((panel as StackPanel)?.Spacing ?? 0);
        _dragY = 0;
        Canvas.SetZIndex(row, 10);
        row.Lift(true);
    }

    private void Reorder(double dy)
    {
        var row = _dragRow!;
        // 목록 위 · 아래 끝 밖으로는 반 칸까지만
        dy = Math.Clamp(dy, -(_dragFrom + 0.5) * _dragStep, (_dragSibs.Count - 1 - _dragFrom + 0.5) * _dragStep);
        _dragY = dy;
        Anim.SetTranslation(row, new Vector3(0, (float)dy, 0));
        var to = Math.Clamp(_dragFrom + (int)Math.Round(dy / _dragStep), 0, _dragSibs.Count - 1);
        if (to == _dragTo) return;
        int old = _dragTo;
        _dragTo = to;
        // Only rows crossed since the previous pointer update change position.
        for (var i = Math.Min(old, to); i <= Math.Max(old, to); i++)
        {
            if (i == _dragFrom) continue;
            var shift = i > _dragFrom && i <= to ? -_dragStep : i < _dragFrom && i >= to ? _dragStep : 0;
            Anim.TranslateTo(_dragSibs[i], new Vector3(0, (float)shift, 0), 240);
        }
    }

    private void EndGesture(double dx)
    {
        var row = _dragRow;
        var g = _gesture;
        _gesture = 0;
        _dragRow = null;
        if (row == null || g < 2) return;
        _justDragged = true;
        if (g == 2)
        {
            for (int i = Math.Min(_dragFrom, _dragTo); i <= Math.Max(_dragFrom, _dragTo); ++i)
                if (i != _dragFrom) Anim.SetTranslation(_dragSibs[i], Vector3.Zero);
            var from = row.QueueIndex;
            var to = _dragSibs[_dragTo].QueueIndex;
            // 목록을 다시 그리면 잡은 줄은 새 자리에 놓인다 → 지금 보이는 자리에서 그 자리로 미끄러져 내려앉게
            Anim.SetTranslation(row, new Vector3(0, (float)(_dragY - (_dragTo - _dragFrom) * _dragStep), 0));
            if (from is { } f && to is { } t && f != t) _p.MoveQueue(f, t);
            Anim.TranslateTo(row, Vector3.Zero, 260);
            row.Lift(false);
            Canvas.SetZIndex(row, 0);
            _dragSibs.Clear();
            return;
        }
        if (Math.Abs(dx) > row.ActualWidth / 3 && row.QueueIndex is { } qi && qi != _p.Index) RemoveBySwipe(row, qi, Math.Sign(dx));
        else row.SwipeBack();
    }

    private async void RemoveBySwipe(TrackRow row, int index, int dir)
    {
        row.SwipeOut(dir);
        await Task.Delay(Anim.D(200));
        if (row.QueueIndex != index || _p.Queue.ElementAtOrDefault(index)?.VideoId != row.Track.VideoId)
        { row.SwipeReset(); return; }
        _p.RemoveFromQueue(index);
        row.SwipeReset();
    }

    /// <summary>다음 트랙 '저장' — 지금 목록(자동재생 구간 빼고)을 새 재생목록으로 또는 내 재생목록에</summary>
    private async void SaveQueue(FrameworkElement at)
    {
        var ids = _p.Queue.Take(_p.Repeat != RepeatMode.Off ? _p.QueueEnd : _p.ShowAutoplayToggle ? _p.AutoStart : _p.Queue.Count).Select(t => t.VideoId).Distinct().ToList();
        if (ids.Count == 0) return;
        if (!Auth.IsLoggedIn) { Toast.NeedLogin(); return; }
        List<(string Title, string PlaylistId, bool Contains)> lists;
        try { lists = await InnerTube.Instance.MyPlaylists(ids[0]); }
        catch (Exception e) { Log.Warn($"재생목록 목록 실패: {e.Message}"); lists = new(); }
        var m = new OneMenu();
        m.Header($"재생목록에 저장 · {ids.Count}곡");
        m.Item("새 재생목록", Icons.QueueAdd, async () =>
        {
            await NewPlaylistDialog.Create(ids, _p.QueueTitle);
        });
        if (lists.Count > 0) m.Separator();
        foreach (var (title, id, _) in lists.Take(30))
            m.Item(title, Icons.PlaylistAddPath, async () =>
            {
                var ok = await InnerTube.Instance.AddVideosToPlaylist(id, ids);
                Toast.Show(ok ? $"'{title}'에 {ids.Count}곡 저장됨" : "저장 실패");
            });
        m.Show(at);
    }

    /// <summary>관련 항목 — 지금 곡의 '관련' 페이지 셸프들을 패널 안에 세로로</summary>
    private async void LoadRelated()
    {
        var id = _p.Current?.VideoId;
        if (id == null || id == _relatedFor) return;
        _relatedFor = id;
        _relatedList.Children.Clear();
        _relatedList.Children.Add(Skeleton.Related());
        try
        {
            var page = await InnerTube.Instance.RelatedId(id);
            if (_relatedFor != id) return;
            var shelves = page == null ? new() : await InnerTube.Instance.BrowseShelves(page);
            if (_relatedFor != id) return;
            Skeleton.Leave(_relatedList);
            _relatedList.Children.Clear();
            _related.ChangeView(null, 0, null, true);
            if (shelves.Count == 0)
            {
                var none = Theme.Text("관련 항목 없음", 15, FontWeights.SemiBold, Theme.Secondary);
                none.Margin = new Thickness(8, 16, 8, 8);
                _relatedList.Children.Add(none);
                return;
            }
            // pear 관련 항목: 셸프 제목 + ‹ ›, 곡은 4줄 × 2칸씩 넘기는 격자, 나머지는 카드(플레이리스트는 동그라미)
            foreach (var s in shelves.Take(8))
            {
                var head = new Grid { Margin = new Thickness(4, 16, 0, 8) };
                head.Children.Add(Theme.Text(s.Title, 22, FontWeights.ExtraBold, Theme.OnSurface));
                var sv = ShelvesView.HorizontalRow(out var row, pixelFade: false);
                row.Spacing = 16;
                row.Padding = new Thickness(4, 0, 4, 4);
                if (s.Tracks != null && s.Tracks.Count == s.Items.Count)
                {
                    // 호버 배경이 줄보다 넓은 만큼 위로 넓힌다 (아트 자리는 그대로). 좌우는 여백이 4뿐이라 그만큼만
                    const double pad = ShelvesView.QuickPad;
                    sv.Margin = new Thickness(0, -pad, 0, 4 - pad);
                    row.Padding = new Thickness(4, pad, 4, pad);
                    for (var k = 0; k < s.Tracks.Count; k += 4)
                    {
                        var col = new StackPanel { Width = 196, Spacing = 16 };
                        foreach (var t in s.Tracks.Skip(k).Take(4)) col.Children.Add(ShelvesView.QuickRow(t, 196, side: 4));
                        row.Children.Add(col);
                    }
                }
                else
                {
                    foreach (var c in s.Items)
                    {
                        var round = c.PageType is "MUSIC_PAGE_TYPE_PLAYLIST" or "MUSIC_PAGE_TYPE_ARTIST" || c.BrowseId?.StartsWith("VL") == true;
                        var card = new CardView(c, 160, square: true, round: round);
                        card.Click += cc => Play.Card(cc, s);
                        row.Children.Add(card);
                    }
                }
                var arrows = ShelvesView.ShelfArrows(sv);
                arrows.Margin = new Thickness(0, 0, 4, 0);
                arrows.VerticalAlignment = VerticalAlignment.Center;
                head.Children.Add(arrows);
                var box = new StackPanel();
                box.Children.Add(head);
                box.Children.Add(sv);
                ShelvesView.RevealOnHover(box, arrows);
                _relatedList.Children.Add(box);
                Anim.Fill(box, Math.Min((_relatedList.Children.Count - 1) * 45, 180));
            }
            _relatedList.Children.Add(new Border { Height = 16 });
        }
        catch (Exception e)
        {
            Log.Warn($"관련 항목 실패: {e.Message}");
            if (_relatedFor != id) return;
            _relatedFor = null; // 탭을 다시 열면 다시 불러온다
            Skeleton.Leave(_relatedList);
            _relatedList.Children.Clear();
            _relatedList.Children.Add(Notice.Retry(Notice.Say("관련 항목을 불러오지 못함", e), LoadRelated, new Thickness(8, 16, 8, 8)));
        }
    }

    /// <param name="jump">화면을 여는 중 — 지나온 줄을 다 거치지 않고 바로 그 자리에서 시작한다</param>
    private void ScrollToCurrent(bool jump = false)
    {
        if (_p.Index < 0 || _p.Index >= _rows.Count) { _jumping = false; FillSeen(); return; }
        _queueMotion.Stop();
        var row = _rows[_p.Index];
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                _queue.UpdateLayout();
                var pt = row.TransformToVisual(_queue).TransformPoint(new Point(0, 0));
                // 칩 줄(약 62px) 바로 아래 첫 곡이면 pt.Y - 60 이 2px 쯤 → 맨 위인데 위쪽 흐림이 켜졌다. 그만큼 가까우면 맨 위로
                var y = pt.Y - 60;
                y = y < 24 ? 0 : y;
                _queueScroll.ChangeView(null, y, null, jump);
                _jumping = false;
                if (jump) FillSeen(Math.Min(y, _queueScroll.ScrollableHeight));
            }
            catch { /* 아직 배치 전 */ }
            finally { _jumping = false; }
        });
    }
}
