using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using OneMusic.Core;
using Windows.Graphics;

namespace OneMusic.UI;

/// <summary>
/// 트레이 아이콘 우클릭 — 앱과 같은 모양의 작은 창 (Win32 기본 메뉴는 앱과 너무 달라서).
/// 위: 앨범아트 · 곡명 · 가수 (누르면 앱 창) + 종료 / 가운데: 시간 · 진행 바 / 아래: 반복 · 이전 · 재생 · 다음 · 셔플. 곡이 없으면 위쪽만.
/// 창은 한 번 만들어 두고 숨겼다 보였다 한다. 다른 곳을 누르면(창이 비활성) 숨는다
/// </summary>
public static class TrayMenu
{
    private const double W = 320, Pad = 16, HeadH = 56, WaveH = 44, ControlsH = 52, Gap = 6;
    /// <summary>창 안쪽 높이 — 곡이 없으면 곡 정보 줄만</summary>
    internal static double HeightFor(bool playing) => Pad * 2 + HeadH + (playing ? Gap + WaveH + Gap + ControlsH : 0);
    private static PointInt32 _at;
    private static Window? _win;
    private static RoundGlass? _glass;
    private static Grid _root = null!;
    private static readonly PlayerService _p = PlayerService.Instance;
    private static ArtView _art = null!;
    private static Marquee _title = null!, _artist = null!;
    private static PlayPauseIcon _pp = null!;
    private static RepeatIcon _rep = null!;
    private static Grid _repeatIcon = null!;
    private static ShuffleIcon _shuf = null!;
    private static Grid _controls = null!, _seek = null!;
    private static bool? _hadTrack;
    private static RepeatMode? _lastRepeat;
    private static readonly Grid _waveHost = new() { Height = WaveH };
    private static WaveSeekBar? _wave;
    private static TextBlock _pos = null!, _dur = null!;
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _tick;
    private static Color? _accent;
    private static bool _showing;

    /// <summary>앨범 색 — 재생 바 파도와 같은 색</summary>
    public static void SetAccent(Color c)
    {
        _accent = c;
        if (_showing && _wave != null) _wave.Color = c;
    }

    public static void Show(PointInt32 cursor)
    {
        try
        {
            if (_win == null) Create();
            _showing = true;
            _at = cursor;
            RenderLoop.SetTrayVisible(true);
            _title.SetActive(true);
            _artist.SetActive(true);
            Refresh();
            if (_accent is { } c) _wave!.Color = c;
            _wave!.SetActive(true);
            Tick();
            _tick!.Start();
            Place(cursor);
            _win!.AppWindow.Show();
            _win.Activate();
            // 메뉴처럼 살짝 커지며 나타난다
            Anim.Appear(_root, 0, 7);
        }
        catch (Exception e) { Hide(); Log.Error("트레이 메뉴 열기 실패", e); }
    }

    public static void Hide()
    {
        try
        {
            if (!_showing) return;
            _showing = false;
            _win?.AppWindow.Hide();
            _title?.SetActive(false);
            _artist?.SetActive(false);
            _wave?.SetActive(false);
            _tick?.Stop();
        }
        catch { }
        finally { RenderLoop.SetTrayVisible(false); }
    }

    private static void CreateWave()
    {
        var w = _wave = new WaveSeekBar { Clock = RenderLoop.Tray, HoverTip = false };
        w.Progress = () => _p.Duration > 0 ? _p.Position / _p.Duration : 0;
        w.IsPlaying = () => _p.IsPlaying;
        w.Duration = () => _p.Duration;
        w.Seek += f => _p.Seek(f * _p.Duration);
        w.SetActive(false);
        _waveHost.Children.Add(w);
    }

    /// <summary>시간 글자 — 끄는 중이면 그 자리 시간</summary>
    private static void Tick()
    {
        var dur = _p.Duration;
        var at = _wave?.DragFraction is { } f ? f * dur : _p.Position;
        var position = Fmt.Time(at);
        var duration = Fmt.Time(dur);
        if (_pos.Text != position) _pos.Text = position;
        if (_dur.Text != duration) _dur.Text = duration;
    }

    /// <summary>앱이 끝날 때 — 숨긴 창이라도 남아 있으면 마지막 창이 아니라서 프로세스가 안 끝난다</summary>
    public static void Close()
    {
        var w = _win;
        if (w == null) return;
        Hide();
        _p.TrackChanged -= Refresh;
        _p.StateChanged -= Refresh;
        _p.RepeatChanged -= Refresh;
        _win = null;
        try { w?.Close(); } catch { }
    }

    private static void Create()
    {
        var win = _win = new Window { Title = "YouTube Music" };
        var aw = win.AppWindow;
        aw.IsShownInSwitchers = false; // Alt+Tab · 작업 표시줄에 안 보이게
        if (aw.Presenter is OverlappedPresenter op)
        {
            // 윈도우 11: 앱 유리를 직접 그려 둥글기까지 앱과 같게. 그 전: 윈도우 아크릴과 창틀을 쓴다
            op.SetBorderAndTitleBar(!RoundGlass.Supported, false);
            op.IsResizable = false;
            op.IsMaximizable = false;
            op.IsMinimizable = false;
            op.IsAlwaysOnTop = true;
        }
        win.Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated) Hide(); };

        _root = Build();
        _root.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) Hide(); };
        _tick = win.DispatcherQueue.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(200);
        _tick.Tick += (_, _) => Tick();
        if (RoundGlass.Supported)
        {
            RoundGlass.Prepare(WinRT.Interop.WindowNative.GetWindowHandle(win));
            win.SystemBackdrop = _glass = new RoundGlass();
            var edge = new Border { CornerRadius = new CornerRadius(Theme.RadiusFloat), BorderThickness = new Thickness(1), BorderBrush = Theme.B(Color.FromArgb(24, 255, 255, 255)), IsHitTestVisible = false };
            win.Content = new Grid { Children = { _root, edge } };
        }
        else
        {
            win.SystemBackdrop = new Blur();
            win.Content = _root;
        }

        _p.TrackChanged += Refresh;
        _p.StateChanged += Refresh;
        _p.RepeatChanged += Refresh;
    }

    /// <summary>창의 내용 — 크기는 HeightFor 와 맞춘다</summary>
    internal static Grid Build()
    {
        var root = new Grid
        {
            RequestedTheme = ElementTheme.Dark,
            Background = new SolidColorBrush(Colors.Transparent), // 블러가 보이게 — 색은 Blur 의 틴트가 낸다
            Padding = new Thickness(Pad),
        };
        var stack = new StackPanel { Spacing = Gap };
        root.Children.Add(stack);

        // ── 곡 정보 (누르면 앱 창) · 종료 ──
        var top = new Grid { Height = HeadH, ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // 밝아지는 칸은 그림보다 6 넓다 — 그림 12 + 6 = 18 로 모서리가 나란하다
        var open = new Grid { Margin = new Thickness(-6), Padding = new Thickness(6), CornerRadius = new CornerRadius(18), ColumnSpacing = 12, Background = new SolidColorBrush(Colors.Transparent) };
        open.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        open.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _art = new ArtView(12, 112) { Clock = RenderLoop.Tray, Width = HeadH, Height = HeadH };
        open.Children.Add(_art);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        _title = new Marquee(15, FontWeights.Bold, Theme.OnSurface) { Clock = RenderLoop.Tray };
        _artist = new Marquee(13, FontWeights.Normal, Theme.Secondary) { Clock = RenderLoop.Tray };
        info.Children.Add(_title);
        info.Children.Add(_artist);
        Grid.SetColumn(info, 1);
        open.Children.Add(info);
        Anim.FadeBg(open);
        Anim.Hand(open);
        open.PointerEntered += (_, _) => open.Background = Theme.B(Theme.ChipHover);
        open.PointerExited += (_, _) => open.Background = new SolidColorBrush(Colors.Transparent);
        Anim.Pressable(open, 0.97f);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, "창 열기");
        open.Tapped += (_, e) => { e.Handled = true; Hide(); TaskbarButtons.ShowMain(); };
        top.Children.Add(open);
        var quit = new IconButton(36) { Content = Theme.Icon(Icons.Power, 20, Colors.White, stroke: true, strokeWidth: 1.7), VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(quit, "종료");
        quit.Click += () => { Hide(); App.MainWin?.Close(); };
        Grid.SetColumn(quit, 1);
        top.Children.Add(quit);
        stack.Children.Add(top);

        // ── 시간 · 진행 바 ──
        _seek = new Grid { Height = WaveH };
        _seek.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _seek.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _seek.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _pos = Theme.Text("0:00", 12, FontWeights.SemiBold, Theme.Secondary);
        _dur = Theme.Text("0:00", 12, FontWeights.SemiBold, Theme.Secondary);
        foreach (var t in new[] { _pos, _dur })
        {
            // 숫자 폭을 같게 해서 초가 바뀔 때 막대가 흔들리지 않게
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
            t.VerticalAlignment = VerticalAlignment.Center;
            _seek.Children.Add(t);
        }
        Grid.SetColumn(_dur, 2);
        CreateWave();
        (_waveHost.Parent as Panel)?.Children.Remove(_waveHost);
        Grid.SetColumn(_waveHost, 1);
        _seek.Children.Add(_waveHost);
        stack.Children.Add(_seek);

        // ── 곡 컨트롤 (재생 바와 같은 아이콘 · 같은 움직임) — 양 끝 아이콘이 위 줄의 글자 끝에 맞는다 ──
        _controls = new Grid { Height = ControlsH, Margin = new Thickness(-9, 0, -9, 0) };
        var repeat = new IconButton(40);
        _rep = new RepeatIcon(22, Colors.White) { Clock = RenderLoop.Tray };
        _repeatIcon = new Grid();
        _repeatIcon.Children.Add(_rep);
        repeat.Content = _repeatIcon;
        repeat.Click += () => _p.CycleRepeat();
        var prevIcon = new SkipIcon(false, 24, Colors.White) { Clock = RenderLoop.Tray };
        var prev = new IconButton(44) { Content = prevIcon };
        prev.Click += () => { prevIcon.Swap(); _ = _p.Previous(); };
        var play = new IconButton(52) { HoverBrush = Theme.B(Colors.Transparent) };
        var circle = new Grid();
        circle.Children.Add(SmoothShape.Disc(52, Colors.White));
        _pp = new PlayPauseIcon(28, Colors.Black) { Clock = RenderLoop.Tray };
        circle.Children.Add(_pp);
        play.Content = circle;
        play.Click += () => _p.TogglePlay();
        var nextIcon = new SkipIcon(true, 24, Colors.White) { Clock = RenderLoop.Tray };
        var next = new IconButton(44) { Content = nextIcon };
        next.Click += () => { nextIcon.Swap(); _ = _p.Next(); };
        var shuffle = new IconButton(40);
        _shuf = new ShuffleIcon(22, Colors.White) { Clock = RenderLoop.Tray };
        shuffle.Content = _shuf;
        Anim.V(_shuf).Opacity = 0.55f;
        _shuf.ActiveChanged += on => Anim.Opacity(_shuf, on ? 1 : 0.55f, on ? Anim.Fast : Anim.Medium);
        shuffle.Click += () => { _p.Shuffle(); _shuf.Run(); };
        var buttons = new[] { repeat, prev, play, next, shuffle };
        for (var i = 0; i < buttons.Length; i++)
        {
            // 버튼 사이만 늘어나게 — 버튼 칸은 제 크기, 사이 칸이 남는 폭을 나눠 갖는다
            if (i > 0) _controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _controls.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            buttons[i].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(buttons[i], i * 2);
            _controls.Children.Add(buttons[i]);
        }
        stack.Children.Add(_controls);
        return root;
    }

    private static void Refresh()
    {
        if (!_showing || _win == null) return;
        var t = _p.Current;
        _title.Text = t?.Title ?? "재생 중인 곡 없음";
        _artist.Text = t?.Artist ?? "";
        _art.Show(t?.Thumb);
        _pp.Set(_p.IsPlaying, _win.AppWindow.IsVisible);
        _artist.Visibility = t == null ? Visibility.Collapsed : Visibility.Visible;
        // 곡이 없으면 누를 게 없는 진행 바 · 컨트롤은 치우고 창도 줄인다
        if (_hadTrack != (t != null))
        {
            _hadTrack = t != null;
            _seek.Visibility = _controls.Visibility = t == null ? Visibility.Collapsed : Visibility.Visible;
            Place(_at);
        }
        var mode = _p.Repeat;
        if (mode == _lastRepeat) return;
        Anim.Opacity(_repeatIcon, mode == RepeatMode.Off ? 0.55f : 1f, 240);
        if (_lastRepeat != null && _lastRepeat != mode) _rep.Spin();
        _rep.SetOne(mode == RepeatMode.One, _lastRepeat != null);
        _lastRepeat = mode;
    }

    /// <summary>누른 자리 위 — 작업 표시줄 위로 띄우고 화면 밖으로 안 나가게</summary>
    private static void Place(PointInt32 cursor)
    {
        var work = AvoidTaskbar(DisplayArea.GetFromPoint(cursor, DisplayAreaFallback.Nearest).WorkArea);
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win!);
        var scale = TaskbarButtons.Dpi(hwnd) / 96.0;
        // 창 테두리만큼 더해서 안쪽이 딱 W × HeightFor 가 되게
        var aw = _win!.AppWindow;
        int w = (int)Math.Round(W * scale) + aw.Size.Width - aw.ClientSize.Width, h = (int)Math.Round(HeightFor(_hadTrack == true) * scale) + aw.Size.Height - aw.ClientSize.Height, gap = (int)Math.Round(12 * scale);
        var x = Math.Clamp(cursor.X - w / 2, work.X + gap, work.X + work.Width - w - gap);
        // 작업 표시줄(작업 영역 밖)을 눌렀으면 작업 영역 바로 위에, 아니면 누른 자리 위에
        var y = cursor.Y >= work.Y + work.Height ? work.Y + work.Height - h - gap : cursor.Y - h;
        y = Math.Clamp(y, work.Y + gap, work.Y + work.Height - h - gap);
        _glass?.Resize(w, h, (float)(Theme.RadiusFloat * scale));
        aw.MoveAndResize(new RectInt32(x, y, w, h));
    }

    /// <summary>
    /// 작업 표시줄 자동 숨김이면 WorkArea 가 화면 전체라 팝업이 작업 표시줄 위에 겹친다 →
    /// 작업 표시줄 자리를 직접 받아 그 변(아래 · 위 · 왼 · 오른)만큼 뺀다
    /// </summary>
    private static RectInt32 AvoidTaskbar(RectInt32 work)
    {
        try
        {
            var d = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>() };
            if (SHAppBarMessage(ABM_GETTASKBARPOS, ref d) == 0) return work;
            var r = d.rc;
            int left = work.X, top = work.Y, right = work.X + work.Width, bottom = work.Y + work.Height;
            // 이 화면에 걸친 작업 표시줄만
            if (r.right <= left || r.left >= right || r.bottom <= top || r.top >= bottom) return work;
            switch (d.uEdge)
            {
                case 3: bottom = Math.Min(bottom, r.top); break;
                case 1: top = Math.Max(top, r.bottom); break;
                case 0: left = Math.Max(left, r.right); break;
                case 2: right = Math.Min(right, r.left); break;
            }
            return right - left < 100 || bottom - top < 100 ? work : new RectInt32(left, top, right - left, bottom - top);
        }
        catch { return work; }
    }

    private const uint ABM_GETTASKBARPOS = 5;
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int left, top, right, bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA { public uint cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public IntPtr lParam; }
    [DllImport("shell32.dll")] private static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);

    /// <summary>
    /// 창 뒤(바탕 화면 · 다른 창)를 흐리게 — 앱 유리(Theme.Glass: 틴트 40,40,44)보다 더 비치게 (사용자 요청).
    /// 기본 DesktopAcrylicBackdrop 은 창이 비활성이면 불투명한 색으로 바뀌는데, 이 창은 잠깐 떠 있는 메뉴라 늘 켜 둔다
    /// </summary>
    private sealed class Blur : Microsoft.UI.Xaml.Media.SystemBackdrop
    {
        private DesktopAcrylicController? _ctl;
        private readonly SystemBackdropConfiguration _config = new() { IsInputActive = true, Theme = SystemBackdropTheme.Dark }; // 붙잡아 둔다

        protected override void OnTargetConnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target, XamlRoot root)
        {
            base.OnTargetConnected(target, root);
            _ctl = new DesktopAcrylicController
            {
                Kind = DesktopAcrylicKind.Thin,
                TintColor = Color.FromArgb(255, 40, 40, 44),
                TintOpacity = 0.25f,
                LuminosityOpacity = 0.45f,
                FallbackColor = Color.FromArgb(255, 36, 36, 40),
            };
            _ctl.AddSystemBackdropTarget(target);
            _ctl.SetSystemBackdropConfiguration(_config);
        }

        protected override void OnTargetDisconnected(Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target)
        {
            base.OnTargetDisconnected(target);
            _ctl?.RemoveSystemBackdropTarget(target);
            _ctl?.Dispose();
            _ctl = null;
        }
    }
}
