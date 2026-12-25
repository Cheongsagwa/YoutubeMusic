using Microsoft.UI.Xaml.Media.Animation;
using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>
/// 화면 아래 떠 있는 유리 재생 바 (pear-desktop One UI 테마의 플로팅 바).
/// 왼쪽: 이전 · 재생 · 다음 · 시간 / 가운데: 앨범아트 · 곡명 · 가수 · 가사 한 줄 / 오른쪽: 볼륨 · 반복 · 셔플 · 재생 화면 열기
/// 위 가장자리를 따라 파도 재생 바.
/// </summary>
public sealed class FloatingBar : Grid
{
    private readonly PlayerService _p = PlayerService.Instance;
    private readonly WaveSeekBar _wave = new();
    private readonly TextBlock _time = CreateTimeLabel();

    internal static TextBlock CreateTimeLabel()
    {
        var label = Theme.Text("0:00 / 0:00", 15, FontWeights.SemiBold, Theme.Secondary);
        label.TextLineBounds = TextLineBounds.Tight;
        label.MinWidth = 108;
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
        label.TextTrimming = TextTrimming.None;
        return label;
    }

    private readonly ArtView _art = new(12, 104) { Width = 52, Height = 52, PreserveAspect = true, VerticalAlignment = VerticalAlignment.Center };
    private double _imageAspect = 1;
    private double _displayAspect = 1;
    private bool _active = true;
    private readonly IconButton _more = new(40)
    {
        Content = Theme.Icon(Icons.More, 22, Colors.White),
        Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
    };
    internal ArtView Art => _art;
    private readonly Marquee _title = new(18, FontWeights.Bold, Theme.OnSurface);
    private readonly Marquee _artist = new(15, FontWeights.Normal, Theme.Secondary);
    private readonly Border _lyric = new() { Height = 36, Width = 0, CornerRadius = new CornerRadius(18), Background = Theme.B(Theme.Chip), Margin = new Thickness(0) };
    private readonly Marquee _lyricText = new(14, FontWeights.Bold, Theme.OnSurface);
    private readonly Grid _playIcon = new();
    private readonly PlayPauseIcon _pp = new(28, Colors.Black);
    /// <summary>곡을 불러오는 동안 재생 버튼 흰 원 안의 검은 로딩 (pear 37)</summary>
    private readonly ProgressRing _spin = new() { Width = 26, Height = 26, IsActive = false, Foreground = Theme.B(Colors.Black), IsHitTestVisible = false };
    private bool _spinning;
    // 오른쪽 아이콘(볼륨 · 반복 · 셔플 · 미니 플레이어)은 새로 그린 한 벌 — 24px(배율 1), 굵기 2 · 곧은 변은 정수 좌표라 번지지 않고,
    // 모두 가로 16~18 · 세로 14 · 가운데 (12,12) 로 크기가 같다 (BarIcons.cs)
    private readonly VolumeIcon _vol = new(24, Colors.White);
    private readonly RepeatIcon _rep = new(24, Colors.White);
    private readonly ShuffleIcon _shuf = new(24, Colors.White);
    private FrameworkElement _openGlyph = null!;
    private RepeatMode? _lastRepeat;
    private readonly IconButton _volume = new(36), _repeat = new(36), _shuffle = new(36);
    private readonly Grid _volumeIcon = new();
    private readonly Grid _repeatIcon = new();
    private readonly MiniSlider _volSlider = new() { Width = 112 };
    private readonly Border _volumeFlyout = new() { CornerRadius = new CornerRadius(20), Padding = new Thickness(12,6,12,6),
        Background = Theme.BarGlass(), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        Visibility = Visibility.Collapsed };
    private int _previousIndex = -1;
    private bool _lyricOpen;
    private StackPanel _info = null!;
    private ColumnDefinition _midCol = null!;
    private double _lyricWidth = -1;

    /// <summary>하단 아트 칸 자체를 영상 또는 썸네일의 원래 가로세로비로 전환한다.</summary>
    private void RefreshAspect()
    {
        var session = _p.Media.PlaybackSession;
        double aspect = _p.PlayingVideo && !_p.Loading && session.NaturalVideoWidth > 0 && session.NaturalVideoHeight > 0
            ? (double)session.NaturalVideoWidth / session.NaturalVideoHeight : _imageAspect;
        if (Math.Abs(aspect - _displayAspect) < 0.001) return;
        _displayAspect = aspect;
        var w = _art.Width;
        var h = _art.Height;
        var oldInfo = _info.Width;
        var oldLyrics = Math.Max(0, _lyricWidth);
        bool morph = _active && IsLoaded && Anim.Enabled && _art.Visibility == Visibility.Visible && _art.ActualWidth > 0;
        // 최종 레이아웃을 한 번만 적용한다. 중간 크기마다 마스크를 다시 만들지 않는다.
        Fit(false);
        if (!morph || _art.Visibility != Visibility.Visible || (w == _art.Width && h == _art.Height)) return;
        double dw = w - _art.Width;
        double di = oldInfo - _info.Width;
        double dl = oldLyrics - _lyricWidth + (oldLyrics > 0 ? 12 : 0) - (_lyricWidth > 0 ? 12 : 0);
        // 앨범아트를 비운 동안엔 곡 정보 칸이 그 자리까지 차지한다 (di 에 들어 있다)
        double start = -((ArtAway ? 0 : dw) + di + dl) / 2;
        Anim.V(_info).Clip = null;
        void SlideFrom(UIElement el, double dx)
        {
            if (Math.Abs(dx) < 0.1) return;
            Anim.SetTranslation(el, new Vector3((float)dx, 0, 0));
            Anim.Slide(el, Vector3.Zero, 420);
        }
        var v = Anim.V(_art);
        v.CenterPoint = new Vector3(0, (float)_art.Height / 2, 0);
        v.Scale = new Vector3((float)(w / _art.Width), (float)(h / _art.Height), 1);
        v.StartAnimation("Scale", Anim.ScaleAnim(v.Compositor, Vector3.One, 420));
        SlideFrom(_art, start);
        if (!ArtAway) start += dw;
        SlideFrom(_info, start);
        SlideFrom(_more, start + di);
        if (oldLyrics > 0 && _lyricWidth > 0) SlideFrom(_lyric, start + di);
    }

    private const double InfoGap = 14;
    /// <summary>재생 화면이 열려 앨범아트가 큰 그림 자리로 간 상태 — 곡 이름 · 가수 칸이 그 자리까지 넓어진다</summary>
    internal bool ArtAway { get; private set; }
    private double ArtSlot => _art.Visibility == Visibility.Visible ? _art.Width + InfoGap : 0;
    private double _infoWidth = 240, _slideFrom;
    private long _slideAt;
    private int _slideMs = 1;

    /// <summary>
    /// 앨범아트의 자리는 그대로 두고(닫을 때 그림이 돌아올 곳) 폭만 0 으로 쳐서 곡 정보가 그 위까지 차지하게 한다.
    /// 그만큼 곡 정보가 넓어져 묶음 전체 폭이 같으므로 앨범아트 · ⋮ · 가사는 움직이지 않는다
    /// </summary>
    private void PlaceInfo()
    {
        var slot = ArtAway ? ArtSlot : 0;
        _art.Margin = new Thickness(0, 0, slot > 0 ? -_art.Width : 0, 0);
        _info.Margin = new Thickness(slot > 0 ? 0 : InfoGap, 0, 0, 0);
        _info.Width = _infoWidth + slot;
    }

    /// <param name="flying">앨범아트가 화면 사이를 날고 있나 — 그러면 보이고 숨기는 건 날리는 쪽이 맡는다</param>
    internal void SetArtAway(bool away, bool flying, int ms)
    {
        if (ArtAway == away) return;
        ArtAway = away;
        _art.IsHitTestVisible = !away;
        PlaceInfo();
        if (away || !flying) Anim.Opacity(_art, away ? 0 : 1, away ? 160 : 260);
        // 옮기는 도중에 되돌리면 지금 보이는 자리에서 이어 간다
        var now = _slideFrom * (1 - Anim.SpringAt(1, (Anim.Now - _slideAt) / (double)_slideMs));
        var from = now + (away ? ArtSlot : -ArtSlot);
        if (!Anim.Enabled || !IsLoaded) from = 0;
        (_slideFrom, _slideAt, _slideMs) = (from, Anim.Now, ms);
        Anim.SetTranslation(_info, new Vector3((float)from, 0, 0));
        // 넓어진 칸이 오른쪽에서 밀려오는 동안 ⋮ 위로 넘치지 않게, 밀린 만큼 오른쪽 끝을 자른다
        var v = Anim.V(_info);
        var clip = v.Compositor.CreateInsetClip(-20, -20, 0, -20);
        var right = v.Compositor.CreateExpressionAnimation("Max(0, info.Translation.X)");
        right.SetReferenceParameter("info", v);
        clip.StartAnimation("RightInset", right);
        v.Clip = clip;
        if (from != 0) Anim.Slide(_info, Vector3.Zero, ms);
    }

    private void Fit(bool animate)
    {
        var avail = _midCol.ActualWidth;
        if (avail <= 0) return;
        const double gap = InfoGap, more = 48, lyricGap = 12;
        var (art, height) = ArtLayout.Fit(_displayAspect, avail);
        _art.Visibility = art > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (art > 0) { _art.Width = art; _art.Height = height; }
        var infoW = _infoWidth = Math.Clamp(avail - art - gap - more, 0, 240);
        PlaceInfo();
        var room = avail - art - gap - infoW - more - lyricGap;
        var lyric = _lyricOpen && room >= 140 ? Math.Min(300, room) : 0;
        if (Math.Abs(lyric - _lyricWidth) < 0.5) return;
        bool changeVisibility = _lyricWidth < 0 || (_lyricWidth > 0) != (lyric > 0);
        _lyricWidth = lyric;
        _lyric.Margin = new Thickness(lyric > 0 ? lyricGap : 0, 0, 0, 0);
        _lyricStoryboard?.Stop();
        _lyricStoryboard = null;
        if (animate && Anim.Enabled) AnimateWidth(_lyric, lyric, lyric > 0 ? 1 : 0);
        else
        {
            _lyric.Width = lyric;
            _lyric.Opacity = lyric > 0 ? 1 : 0;
        }
        if (changeVisibility) Anim.Opacity(_lyric, lyric > 0 ? 1 : 0, 300);
    }
    private bool _volHover;
    private DispatcherQueueTimer? _volCloseTimer;
    private string? _shownLine;
    private bool _wasPlaying;
    private long? _busySince;
    public event Action? OpenPlayer;
    /// <summary>가사 한 줄을 눌렀을 때 — 재생 화면의 가사 탭으로</summary>
    public event Action? OpenLyrics;
    private readonly DispatcherQueueTimer _tick; // 필드로 붙잡아 둬야 GC 에 수거되지 않는다

    public FloatingBar()
    {
        Height = Theme.BarHeight;
        CornerRadius = new CornerRadius(Theme.RadiusFloat);
        Background = Theme.BarGlass();
        BorderBrush = Theme.B(Color.FromArgb(20, 255, 255, 255));
        BorderThickness = new Thickness(1);
        // 그림자는 MainWindow 가 따로 까는 받침(Anim.ShadowFor)이 드리운다 — 바에 직접 ThemeShadow + Translation Z 를 주면
        // 바가 히트 테스트에서 빠져 클릭이 뒤 화면으로 통과했다

        // 파도 재생 바 — 위 가장자리 (좌우 28px 안쪽)
        _wave.VerticalAlignment = VerticalAlignment.Top;
        _wave.Margin = new Thickness(28 - 17, -9, 28 - 17, 0);
        _wave.Progress = () => _p.Duration > 0 ? _p.Position / _p.Duration : 0;
        _wave.IsPlaying = () => _p.IsPlaying;
        _wave.Duration = () => _p.Duration;
        _wave.Seek += f => _p.Seek(f * _p.Duration);
        Children.Add(_wave);

        // 파도 선과 바 바닥 사이 한가운데 (위 · 아래 여백 같게 — 전엔 아래로 붙어 위 17 · 아래 8 이었다)
        var row = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Height = 64, Margin = new Thickness(14, 0, 22, 6) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Children.Add(row);

        // ── 왼쪽 ──
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
        // 아이콘은 pear bar-icons.ts 처럼 모양이 이어지며 바뀐다 (BarIcons.cs)
        var prevIcon = new SkipIcon(false, 24, Colors.White);
        var prev = new IconButton(44) { Content = prevIcon };
        prev.Click += () => { prevIcon.Swap(); _ = _p.Previous(); };
        var play = new IconButton(52);
        play.HoverBrush = Theme.B(Colors.Transparent);
        var circle = SmoothShape.Disc(52, Colors.White);
        _playIcon.Children.Add(circle);
        _playIcon.Children.Add(_pp);
        Anim.V(_spin).Opacity = 0;
        _playIcon.Children.Add(_spin);
        play.Content = _playIcon;
        play.Margin = new Thickness(4, 0, 4, 0);
        play.Click += () => _p.TogglePlay();
        var nextIcon = new SkipIcon(true, 24, Colors.White);
        var next = new IconButton(44) { Content = nextIcon };
        next.Click += () => { nextIcon.Swap(); _ = _p.Next(); };
        _time.SizeChanged += (_, _) => Fit(false);
        _time.Margin = new Thickness(12, 0, 0, 0);
        _time.VerticalAlignment = VerticalAlignment.Center;
        left.Children.Add(prev);
        left.Children.Add(play);
        left.Children.Add(next);
        left.Children.Add(_time);
        Grid.SetColumn(left, 0);
        row.Children.Add(left);

        // ── 가운데 ──
        var mid = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Anim.Pressable(_art);
        _art.CanDrag = true;
        ArtDrop.Attach(_art, () => _p.Current);
        var info = _info = new StackPanel { Width = 240, Margin = new Thickness(InfoGap, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        info.Children.Add(_title);
        info.Children.Add(_artist);
        // 가수 이름을 누르면 아티스트 화면 — 글자 오른쪽 빈 곳은 바의 나머지처럼 재생 화면을 연다
        _artist.HandOnText();
        _artist.Tapped += (_, e) =>
        {
            if (_p.Current?.ArtistId is not { } id || e.GetPosition(_artist).X > _artist.TextWidth) return;
            e.Handled = true;
            App.MainWin?.OpenBrowse(id);
        };
        info.Background = new SolidColorBrush(Colors.Transparent);
        _lyricText.Margin = new Thickness(16, 0, 16, 0);
        _lyricText.VerticalAlignment = VerticalAlignment.Center;
        _lyric.Child = _lyricText;
        _lyric.VerticalAlignment = VerticalAlignment.Center;
        Anim.V(_lyric).Opacity = 0;
        Anim.FadeBg(_lyric);
        Anim.Pressable(_lyric);
        _lyric.PointerEntered += (_, _) => _lyric.Background = Theme.B(Theme.ChipHover);
        _lyric.PointerExited += (_, _) => _lyric.Background = Theme.B(Theme.Chip);
        _lyric.Tapped += (_, e) => { e.Handled = true; OpenLyrics?.Invoke(); };
        mid.Children.Add(_art);
        mid.Children.Add(info);
        // 곡 이름 옆 ⋮ (pear 재생 바) — 곡 메뉴
        var more = _more;
        more.Click += () => { if (_p.Current is { } cur) TrackMenu.Show(more, cur, _p.Index, null, fromBar: true); };
        mid.Children.Add(more);
        mid.Children.Add(_lyric);
        Grid.SetColumn(mid, 1);
        row.Children.Add(mid);
        _midCol = row.ColumnDefinitions[1];
        // 창이 좁아지면 가사 칸 → 곡 정보 칸 → 앨범아트 순서로 줄여서 가운데 묶음이 잘리지 않게
        row.SizeChanged += (_, _) => Fit(false);

        // ── 오른쪽 ──
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 12 };
        _volSlider.VerticalAlignment = VerticalAlignment.Center;
        _volSlider.Value = _p.Volume;
        _volSlider.ValueChanged += v => _p.Volume = v;
        _volSlider.DragEnded += () => { if (!_volHover) SetVolumeOpen(false); };
        _volumeIcon.Children.Add(_vol);
        _volume.Content = _volumeIcon;
        _volume.Click += () => _p.Muted = !_p.Muted;
        // 볼륨: 스피커 아이콘이나 슬라이더 위에 있을 때만 펼친다 (사이 틈에서 닫히지 않게 조금 기다림)
        foreach (var el in new FrameworkElement[] { _volume, _volSlider })
        {
            el.PointerEntered += (_, _) => SetVolumeOpen(true);
            el.PointerExited += (_, _) => SetVolumeOpen(false);
        }
        // 볼륨 아이콘 · 슬라이더 위에서 휠을 굴리면 2% 씩 (pear precise-volume)
        foreach (var el in new FrameworkElement[] { _volume, _volSlider })
            el.PointerWheelChanged += (_, e) =>
            {
                var d = e.GetCurrentPoint(el).Properties.MouseWheelDelta;
                _p.Volume = Math.Clamp(_p.Volume + Math.Sign(d) * 0.02, 0, 1);
                Toast.ShowVolume(_p.Volume);
                e.Handled = true;
            };
        _repeatIcon.Children.Add(_rep);
        _repeat.Content = _repeatIcon;
        _repeat.Click += () => _p.CycleRepeat();
        _shuffle.Content = _shuf;
        Anim.V(_shuf).Opacity = 0.55f;
        // 섞는 동안만 밝게 (pear: '한 번 섞기' 라서 켜짐 상태가 없다)
        _shuf.ActiveChanged += on => Anim.Opacity(_shuf, on ? 1 : 0.55f, on ? Anim.Fast : Anim.Medium);
        _shuffle.Click += () =>
        {
            _p.Shuffle();
            _shuf.Run();
        };
        Tip.Set(_shuffle, "셔플");
        Tip.Set(_repeat, "반복");
        Tip.Set(_volume, "음소거");
        Tip.Set(prev, "이전");
        Tip.Set(next, "다음");
        var open = new IconButton(36);
        open.HoverBrush = Theme.B(Colors.Transparent);
        var openGrid = new Grid();
        openGrid.Children.Add(SmoothShape.Disc(36, Colors.White));
        _openGlyph = Theme.Icon(Icons.ChevronUp, 20, Colors.Black, stroke: true, strokeWidth: 2.2);
        openGrid.Children.Add(_openGlyph);
        open.Content = openGrid;
        Tip.Set(open, "재생 화면 열기");
        open.Click += () => OpenPlayer?.Invoke();
        // 미니 플레이어 (pear picture-in-picture)
        var pip = new IconButton(36) { Content = new PipIcon(24, Colors.White) };
        Tip.Set(pip, "미니 플레이어");
        // 셔플 · 반복처럼 쓰지 않을 때는 회색(흰색 55%) — 미니 플레이어를 켜면 이 바는 숨는다
        Anim.V((UIElement)pip.Content).Opacity = 0.55f;
        pip.Click += () => App.MainWin?.ToggleMini();
        _volumeFlyout.Child = _volSlider;
        _volumeFlyout.PointerEntered += (_, _) => SetVolumeOpen(true);
        _volumeFlyout.PointerExited += (_, _) => SetVolumeOpen(false);
        _volSlider.PointerCaptureLost += (_, _) => { if (!_volHover) SetVolumeOpen(false); };
        SizeChanged += (_, _) => HideVolume();
        Unloaded += (_, _) => HideVolume();
        right.Children.Add(_volume);
        right.Children.Add(_repeat);
        right.Children.Add(_shuffle);
        right.Children.Add(pip);
        right.Children.Add(open);
        Grid.SetColumn(right, 2);
        row.Children.Add(right);

        // 바 어디를 눌러도 재생 화면 (버튼 · 가수 이름 · 파도 바 · 볼륨 슬라이더는 각자 처리하고 Handled 로 막는다)
        Tapped += (_, e) => { if (!e.Handled) OpenPlayer?.Invoke(); };
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand);

        _art.AspectChanged += ratio => { _imageAspect = ratio; RefreshAspect(); };
        _p.VideoChanged += RefreshAspect;
        _p.Media.PlaybackSession.NaturalVideoSizeChanged += (_, _) => DispatcherQueue.TryEnqueue(RefreshAspect);
        _p.TrackChanged += OnTrack;
        _p.StateChanged += OnState;
        _p.VolumeChanged += OnVolume;
        _p.RepeatChanged += OnRepeat;
        LyricsState.Instance.Changed += () => _shownLine = null;
        OnVolume();
        OnRepeat();
        OnTrack();

        _tick = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(150);
        _tick.Tick += (_, _) => Tick();
        Loaded += (_, _) => { if (_active) RenderLoop.Main.Watch(_tick); };
        Unloaded += (_, _) => RenderLoop.Main.Unwatch(_tick);
    }

    internal void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        _wave.SetActive(active);
        _title.SetActive(active);
        _artist.SetActive(active);
        _lyricText.SetActive(active);
        if (active)
        {
            _art.Show(_p.Current?.Thumb);
            Tick();
            if (IsLoaded) RenderLoop.Main.Watch(_tick);
        }
        else
        {
            RenderLoop.Main.Unwatch(_tick);
            _art.Settle();
            HideVolume();
        }
    }

    public void SetAccent(Color c) => _wave.Color = c;
    public Task<string> TipTest() => Tip.Test(_shuffle, "셔플");

    /// <summary>재생 화면이 열리면 열기 버튼의 화살표가 부드럽게 180° 돈다 (pear 27)</summary>
    public void SetPlayerOpen(bool open, bool flying)
    {
        SetArtAway(open, flying, open ? PlayerView.OpenMs : PlayerView.CloseMs);
        var v = Anim.V(_openGlyph);
        v.CenterPoint = new Vector3((float)_openGlyph.ActualWidth / 2, (float)_openGlyph.ActualHeight / 2, 0);
        var c = v.Compositor;
        var a = c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1f, open ? 180f : 0f, Anim.Smooth(c));
        a.Duration = TimeSpan.FromMilliseconds(Anim.Medium);
        v.StartAnimation("RotationAngleInDegrees", a);
    }

    private void OnTrack()
    {
        var t = _p.Current;
        int dir = _previousIndex < 0 || _p.Index >= _previousIndex ? 1 : -1;
        _previousIndex = _p.Index;
        void Change(Marquee line, string text, double size, Windows.UI.Text.FontWeight weight, Color color)
        {
            if (line.Text == text) return;
            if (_active && line.IsLoaded && line.ActualWidth > 0 && Anim.Enabled)
            {
                var old = Theme.Text(line.Text, size, weight, color);
                old.IsHitTestVisible = false;
                var pos = line.TransformToVisual(this).TransformPoint(new Point());
                old.Margin = new Thickness(pos.X, pos.Y, 0, 0);
                old.HorizontalAlignment = HorizontalAlignment.Left;
                old.VerticalAlignment = VerticalAlignment.Top;
                old.Width = line.ActualWidth;
                Children.Add(old);
                Anim.Slide(old, new Vector3(0, -dir * 8, 0), 175);
                Anim.Opacity(old, 0, 150);
                DispatcherQueue.TryEnqueue(async () => { await Task.Delay(190); Children.Remove(old); });
                Anim.Appear(line, 0, dir * 9);
            }
            line.Text = text;
        }
        Change(_title, t?.Title ?? "재생 중인 곡 없음", 18, FontWeights.Bold, Theme.OnSurface);
        Change(_artist, t?.Artist ?? "", 15, FontWeights.Normal, Theme.Secondary);
        if (_active || t == null) _art.Show(t?.Thumb, dir);
        _shownLine = null;
    }

    private void OnState()
    {
        if (_p.PlayingVideo) RefreshAspect();
        var playing = _p.IsPlaying || (_p.IsBuffering && _wasPlaying);
        if (playing == _wasPlaying) return;
        _wasPlaying = playing;
        // 재생 ↔ 일시정지: 막대 둘이 합쳐지며 삼각형이 되고, 삼각형이 갈라지며 막대가 된다
        _pp.Set(playing, _active && Anim.Enabled);
    }

    private bool? _lastMuted;
    private void OnVolume()
    {
        var muted = _p.Muted;
        _vol.SetLevel(muted ? 0 : _p.Volume, _active && IsLoaded);
        if (_lastMuted != muted)
        {
            _lastMuted = muted;
            Anim.Opacity(_volumeIcon, muted ? 0.55f : 1f, 240);
        }
        if (!_volSlider.Dragging) _volSlider.Value = _p.Volume;
    }

    private void OnRepeat()
    {
        var mode = _p.Repeat;
        Anim.Opacity(_repeatIcon, mode == RepeatMode.Off ? 0.55f : 1f, 240);
        // 모드가 바뀌면 화살표가 둘레를 한 바퀴 돌고, 한 곡 반복이면 가운데 1
        if (_lastRepeat != null && _lastRepeat != mode) _rep.Spin();
        _rep.SetOne(mode == RepeatMode.One, _lastRepeat != null);
        _lastRepeat = mode;
    }

    private bool _volumeClosing;
    private int _volumeMotion;
    private async void DismissVolume()
    {
        if (_volumeFlyout.Visibility != Visibility.Visible) return;
        if (!Anim.Enabled) { HideVolume(); return; }
        _volumeClosing = true;
        int generation = ++_volumeMotion;
        var v = Anim.V(_volumeFlyout);
        Anim.PopupFade(v, 0, 140);
        Anim.Slide(_volumeFlyout, new Vector3(0, 5, 0), 160);
        await Task.Delay(150);
        if (generation == _volumeMotion && !_volHover && !_volSlider.Dragging) HideVolume();
    }

    internal void HideVolume()
    {
        ++_volumeMotion;
        _volumeClosing = false;
        _volHover = false;
        _volCloseTimer?.Stop();
        _volumeFlyout.Visibility = Visibility.Collapsed;
    }

    private void SetVolumeOpen(bool open)
    {
        _volHover = open;
        if (_volCloseTimer == null)
        {
            _volCloseTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _volCloseTimer.Interval = TimeSpan.FromMilliseconds(260);
            _volCloseTimer.IsRepeating = false;
            _volCloseTimer.Tick += (_, _) => { if (!_volHover && !_volSlider.Dragging) DismissVolume(); };
        }
        _volCloseTimer.Stop();
        if (!open) { _volCloseTimer.Start(); return; }
        ++_volumeMotion;
        if (_volumeFlyout.Visibility == Visibility.Visible)
        {
            if (!_volumeClosing) return;
            _volumeClosing = false;
            Anim.Opacity(_volumeFlyout, 1, 160);
            Anim.Slide(_volumeFlyout, Vector3.Zero, 200);
            return;
        }
        if (App.MainWin?.Root is not { } root) return;
        if (_volumeFlyout.Parent == null) root.Children.Add(_volumeFlyout);
        var p = _volume.TransformToVisual(root).TransformPoint(new Point(18,0));
        _volumeFlyout.Margin = new Thickness(Math.Clamp(p.X - 68, 8, Math.Max(8, root.ActualWidth - 144)), Math.Max(0, p.Y - 53), 0, 0);
        _volumeFlyout.Visibility = Visibility.Visible;
        Anim.Appear(_volumeFlyout, 0, 6);
    }

    /// <summary>폭을 부드럽게 바꾼다 (레이아웃이 함께 움직여서 옆 요소들도 자연스럽게 비켜 감)</summary>
    private Storyboard? _lyricStoryboard;
    private void AnimateWidth(FrameworkElement el, double to, double opacity)
    {
        var sb = _lyricStoryboard = new Storyboard();
        var a = new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(420),
            EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 },
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(a, el);
        Storyboard.SetTargetProperty(a, "Width");
        sb.Children.Add(a);
        var o = new DoubleAnimation
        {
            To = opacity, Duration = TimeSpan.FromMilliseconds(260),
            EasingFunction = new CubicEase { EasingMode = opacity > 0 ? EasingMode.EaseOut : EasingMode.EaseIn },
        };
        Storyboard.SetTarget(o, el);
        Storyboard.SetTargetProperty(o, "Opacity");
        sb.Children.Add(o);
        sb.Begin();
    }

    private void Tick()
    {
        var duration = _p.Duration;
        var position = _p.Position;
        var at = _wave.DragFraction is { } f ? duration * f : position;
        var time = $"{Fmt.Time(at)} / {Fmt.Time(duration)}";
        if (time != _time.Text) _time.Text = time;
        // 불러오는 중이면 재생 아이콘 대신 로딩 (0.3초 넘게 걸릴 때만 — 바로 열리는 곡은 깜빡이지 않게)
        var busy = _p.Current != null && _p.IsBuffering;
        if (busy != _spinning)
        {
            if (busy) _busySince ??= Environment.TickCount64;
            if (!busy || Environment.TickCount64 - _busySince > 300)
            {
                _spinning = busy;
                _spin.IsActive = busy;
                Anim.Opacity(_spin, busy ? 1 : 0, Anim.Fast);
                Anim.Opacity(_pp, busy ? 0 : 1, Anim.Fast);
            }
        }
        if (!busy) _busySince = null;
        if (_p.IsPlaying != _wasPlaying && !_p.IsBuffering) OnState();

        // 가사 한 줄
        var lines = LyricsState.Instance.Lines;
        // 시간 정보가 있는 가사일 때만 (pear: 없으면 아무것도 띄우지 않는다), 첫 줄이 나오기 전(전주)에도 비워 두지 않고 접는다
        int idx = lines is { Count: > 0 } && LyricsState.Instance.Synced ? LyricsState.Instance.IndexAt(position + 0.15) : -1;
        bool has = idx >= 0;
        if (has != _lyricOpen)
        {
            _lyricOpen = has;
            _lyricWidth = -1;
            Fit(true);
        }
        if (has)
        {
            var line = lines![idx].Text;
            if (string.IsNullOrWhiteSpace(line)) line = "♪";
            if (line != _shownLine)
            {
                _shownLine = line;
                _lyricText.Text = line;
                Anim.Appear(_lyricText, 0, 8);
            }
        }
    }
}
