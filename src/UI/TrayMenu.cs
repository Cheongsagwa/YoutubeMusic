using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using OneMusic.Core;
using Windows.Graphics;

namespace OneMusic.UI;

/// <summary>
/// 트레이 아이콘 우클릭 — 앱과 같은 모양의 작은 창 (Win32 기본 메뉴는 앱과 너무 달라서).
/// 위: 앨범아트 · 곡명 · 가수 / 가운데: 반복 · 이전 · 재생 · 다음 · 셔플 (재생 바와 같은 아이콘) / 아래: 창 열기 · 종료.
/// 창은 한 번 만들어 두고 숨겼다 보였다 한다. 다른 곳을 누르면(창이 비활성) 숨는다
/// </summary>
public static class TrayMenu
{
    private const double W = 300, H = 318;
    private static Window? _win;
    private static Grid _root = null!;
    private static readonly PlayerService _p = PlayerService.Instance;
    private static ArtView _art = null!;
    private static Marquee _title = null!, _artist = null!;
    private static PlayPauseIcon _pp = null!;
    private static RepeatIcon _rep = null!;
    private static Grid _repeatIcon = null!;
    private static ShuffleIcon _shuf = null!;
    private static StackPanel _controls = null!;
    private static RepeatMode? _lastRepeat;
    private static readonly Grid _waveHost = new() { Height = 44, Margin = new Thickness(0, 2, 0, 0) };
    private static WaveSeekBar? _wave;
    private static TextBlock _pos = null!, _dur = null!;
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _tick;
    private static Color? _accent;

    /// <summary>앨범 색 — 재생 바 파도와 같은 색</summary>
    public static void SetAccent(Color c)
    {
        _accent = c;
        if (_wave != null) _wave.Color = c;
    }

    public static void Show(PointInt32 cursor)
    {
        try
        {
            if (_win == null) Create();
            _title.SetActive(true);
            _artist.SetActive(true);
            Refresh();
            AddWave();
            Place(cursor);
            _win!.AppWindow.Show();
            _win.Activate();
            // 메뉴처럼 살짝 커지며 나타난다
            Anim.V(_root).Opacity = 0;
            Anim.Opacity(_root, 1, 160);
        }
        catch (Exception e) { Log.Error("트레이 메뉴 열기 실패", e); }
    }

    public static void Hide()
    {
        try
        {
            _win?.AppWindow.Hide();
            _title?.SetActive(false);
            _artist?.SetActive(false);
            // 숨은 동안 파도가 매 프레임 그리지 않게 빼 둔다 (빠지면 Unloaded 에서 멈추고 캔버스도 정리된다)
            _waveHost.Children.Clear();
            _wave = null;
            _tick?.Stop();
        }
        catch { }
    }

    /// <summary>재생 바와 같은 파도 진행 바 — 열 때마다 새로 붙인다</summary>
    private static void AddWave()
    {
        _waveHost.Children.Clear();
        var w = _wave = new WaveSeekBar { HoverTip = false };
        w.Progress = () => _p.Duration > 0 ? _p.Position / _p.Duration : 0;
        w.IsPlaying = () => _p.IsPlaying;
        w.Duration = () => _p.Duration;
        w.Seek += f => _p.Seek(f * _p.Duration);
        if (_accent is { } c) w.Color = c;
        _waveHost.Children.Add(w);
        Tick();
        _tick?.Start();
    }

    /// <summary>시간 글자 — 끄는 중이면 그 자리 시간</summary>
    private static void Tick()
    {
        var dur = _p.Duration;
        var at = _wave?.DragFraction is { } f ? f * dur : _p.Position;
        _pos.Text = Fmt.Time(at);
        _dur.Text = Fmt.Time(dur);
    }

    /// <summary>앱이 끝날 때 — 숨긴 창이라도 남아 있으면 마지막 창이 아니라서 프로세스가 안 끝난다</summary>
    public static void Close()
    {
        var w = _win;
        _win = null;
        try { w?.Close(); } catch { }
    }

    private static void Create()
    {
        var win = _win = new Window { Title = "YouTube Music", SystemBackdrop = new Blur() };
        var aw = win.AppWindow;
        aw.IsShownInSwitchers = false; // Alt+Tab · 작업 표시줄에 안 보이게
        if (aw.Presenter is OverlappedPresenter op)
        {
            op.SetBorderAndTitleBar(true, false); // 윈11 둥근 모서리 · 그림자는 남기고 제목 줄만 없앤다
            op.IsResizable = false;
            op.IsMaximizable = false;
            op.IsMinimizable = false;
            op.IsAlwaysOnTop = true;
        }
        win.Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated) Hide(); };

        _root = new Grid
        {
            RequestedTheme = ElementTheme.Dark,
            Background = new SolidColorBrush(Colors.Transparent), // 블러가 보이게 — 색은 Blur 의 틴트가 낸다
            Padding = new Thickness(8),
        };
        _root.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape) Hide(); };
        var stack = new StackPanel();
        _root.Children.Add(stack);

        // ── 곡 ──
        var head = new Grid { Height = 48, Margin = new Thickness(8, 8, 8, 0), ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _art = new ArtView(10, 96) { Width = 48, Height = 48 };
        head.Children.Add(_art);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        _title = new Marquee(15, FontWeights.Bold, Theme.OnSurface);
        _artist = new Marquee(13, FontWeights.Normal, Theme.Secondary);
        info.Children.Add(_title);
        info.Children.Add(_artist);
        Grid.SetColumn(info, 1);
        head.Children.Add(info);
        stack.Children.Add(head);

        // ── 곡 컨트롤 (재생 바와 같은 아이콘 · 같은 움직임) ──
        _controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 6, Height = 56, Margin = new Thickness(0, 12, 0, 4) };
        var repeat = new IconButton(40);
        _rep = new RepeatIcon(22, Colors.White);
        _repeatIcon = new Grid();
        _repeatIcon.Children.Add(_rep);
        repeat.Content = _repeatIcon;
        repeat.Click += () => _p.CycleRepeat();
        var prevIcon = new SkipIcon(false, 24, Colors.White);
        var prev = new IconButton(44) { Content = prevIcon };
        prev.Click += () => { prevIcon.Swap(); _ = _p.Previous(); };
        var play = new IconButton(52) { HoverBrush = Theme.B(Colors.Transparent) };
        var circle = new Grid();
        circle.Children.Add(SmoothShape.Disc(52, Colors.White));
        _pp = new PlayPauseIcon(28, Colors.Black);
        circle.Children.Add(_pp);
        play.Content = circle;
        play.Click += () => _p.TogglePlay();
        var nextIcon = new SkipIcon(true, 24, Colors.White);
        var next = new IconButton(44) { Content = nextIcon };
        next.Click += () => { nextIcon.Swap(); _ = _p.Next(); };
        var shuffle = new IconButton(40);
        _shuf = new ShuffleIcon(22, Colors.White);
        shuffle.Content = _shuf;
        Anim.V(_shuf).Opacity = 0.55f;
        _shuf.ActiveChanged += on => Anim.Opacity(_shuf, on ? 1 : 0.55f, on ? Anim.Fast : Anim.Medium);
        shuffle.Click += () => { _p.Shuffle(); _shuf.Run(); };
        foreach (var b in new UIElement[] { repeat, prev, play, next, shuffle })
        {
            ((FrameworkElement)b).VerticalAlignment = VerticalAlignment.Center;
            _controls.Children.Add(b);
        }
        stack.Children.Add(_controls);

        // ── 진행 바 · 시간 (글자는 파도 양 끝 손잡이 자리에 맞춘다) ──
        stack.Children.Add(_waveHost);
        var times = new Grid { Margin = new Thickness(17, -4, 17, 0) };
        _pos = Theme.Text("0:00", 12, FontWeights.SemiBold, Theme.Secondary);
        _dur = Theme.Text("0:00", 12, FontWeights.SemiBold, Theme.Secondary);
        _dur.HorizontalAlignment = HorizontalAlignment.Right;
        times.Children.Add(_pos);
        times.Children.Add(_dur);
        stack.Children.Add(times);
        _tick = win.DispatcherQueue.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(200);
        _tick.Tick += (_, _) => Tick();

        stack.Children.Add(new XRect { Height = 1, Fill = Theme.B(Theme.Divider), Margin = new Thickness(16, 6, 16, 6) });
        stack.Children.Add(Row("창 열기", Icons.Fullscreen, () => { Hide(); TaskbarButtons.ShowMain(); }));
        stack.Children.Add(Row("종료", Icons.Close, () => { Hide(); App.MainWin?.Close(); }));

        win.Content = _root;

        _p.TrackChanged += Refresh;
        _p.StateChanged += Refresh;
        _p.RepeatChanged += Refresh;
    }

    /// <summary>앱 메뉴(OneMenu)의 줄과 같은 모양</summary>
    private static FrameworkElement Row(string text, string icon, Action click)
    {
        var g = new Grid { Height = 48, CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Colors.Transparent) };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 12, 0) };
        row.Children.Add(Theme.Icon(icon, 20, Colors.White, stroke: true, strokeWidth: 1.7));
        var t = Theme.Text(text, 15, FontWeights.SemiBold, Theme.OnSurface);
        t.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(t);
        g.Children.Add(row);
        Anim.FadeBg(g);
        g.PointerEntered += (_, _) => g.Background = Theme.B(Theme.ChipHover);
        g.PointerExited += (_, _) => g.Background = new SolidColorBrush(Colors.Transparent);
        Anim.Pressable(g, 0.96f);
        g.Tapped += (_, e) =>
        {
            e.Handled = true;
            try { click(); }
            catch (Exception ex) { Log.Error("트레이 메뉴 동작 실패", ex); }
        };
        return g;
    }

    private static void Refresh()
    {
        if (_win == null) return;
        var t = _p.Current;
        _title.Text = t?.Title ?? "재생 중인 곡 없음";
        _artist.Text = t?.Artist ?? "";
        _art.Show(t?.Thumb);
        _pp.Set(_p.IsPlaying, _win.AppWindow.IsVisible);
        // 곡이 없으면 컨트롤은 흐리게 · 누를 수 없게
        _controls.Opacity = _waveHost.Opacity = t == null ? 0.4 : 1;
        _controls.IsHitTestVisible = _waveHost.IsHitTestVisible = t != null;
        var mode = _p.Repeat;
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
        int w = (int)Math.Round(W * scale), h = (int)Math.Round(H * scale), gap = (int)Math.Round(12 * scale);
        var x = Math.Clamp(cursor.X - w / 2, work.X + gap, work.X + work.Width - w - gap);
        // 작업 표시줄(작업 영역 밖)을 눌렀으면 작업 영역 바로 위에, 아니면 누른 자리 위에
        var y = cursor.Y >= work.Y + work.Height ? work.Y + work.Height - h - gap : cursor.Y - h;
        y = Math.Clamp(y, work.Y + gap, work.Y + work.Height - h - gap);
        _win!.AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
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
