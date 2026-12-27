using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using OneMusic.Core;
using System.Numerics;

namespace OneMusic.UI;

/// <summary>
/// 지금 곡의 가사 상태 (재생 바 가사 한 줄 · 재생 화면 가사가 함께 쓴다).
/// 자동: LyricsService.Order 순서로 처음 찾은 시간 있는 가사, 어디에도 없으면 글자만 있는 가사. ‹ › 로 출처를 직접 고르면 그 출처만
/// </summary>
public sealed class LyricsState
{
    public static LyricsState Instance { get; } = new();
    public List<LyricLine>? Lines { get; private set; }
    /// <summary>시간 정보가 있는 가사인지 (없으면 따라 흐르지 않고 글자만)</summary>
    public bool Synced { get; private set; }
    public bool Loading { get; private set; }
    public string? ForVideo { get; private set; }
    /// <summary>지금 보이는(또는 찾는) 출처</summary>
    public LyricsSource Source { get; private set; } = LyricsService.Enabled(Settings.Current.LyricsSource) ? Settings.Current.LyricsSource : LyricsSource.LRCLib;
    /// <summary>출처별로 찾았는지 (null = 아직 모름)</summary>
    public Dictionary<LyricsSource, bool> Found { get; } = new();
    public event Action? Changed;
    private CancellationTokenSource? _cts;
    private Track? _track;

    public void Load(Track? t)
    {
        _track = t;
        Found.Clear();
        Run(null);
    }

    /// <summary>‹ › 로 출처를 직접 고름</summary>
    public void Choose(LyricsSource source) => Run(source);

    /// <summary>☆ — 앞으로 이 출처를 먼저 찾는다</summary>
    public void SetPreferred(LyricsSource source)
    {
        Settings.Current.LyricsSource = source;
        Settings.Current.Save();
        Changed?.Invoke();
    }

    private async void Run(LyricsSource? only)
    {
        _cts?.Cancel();
        var t = _track;
        Lines = null;
        Synced = false;
        ForVideo = t?.VideoId;
        Loading = t != null;
        Source = only ?? Settings.Current.LyricsSource;
        Changed?.Invoke();
        if (t == null) return;
        var cts = _cts = new CancellationTokenSource();
        try
        {
            // 글자만 있는 가사는 잡아 두고, 뒤 출처에 시간 있는 가사가 있는지 더 본다
            (LyricsSource Src, LyricsResult Result)? plain = null;
            foreach (var src in only is { } o ? new[] { o } : LyricsService.Order(Settings.Current.LyricsSource, t))
            {
                // Genius 는 글자 가사뿐이라 이미 있으면 볼 필요가 없다
                if (plain != null && src == LyricsSource.Genius) continue;
                Source = src;
                Changed?.Invoke();
                var r = await LyricsService.Instance.Get(t, src, cts.Token);
                if (cts.IsCancellationRequested) return;
                Found[src] = r != null;
                if (r == null) continue;
                if (!r.Synced && only == null && !(src == LyricsSource.Genius && src == Settings.Current.LyricsSource))
                {
                    plain ??= (src, r);
                    continue;
                }
                Lines = r.Lines;
                Synced = r.Synced;
                break;
            }
            if (Lines == null && plain is { } p)
            {
                Source = p.Src;
                Lines = p.Result.Lines;
            }
            if (Lines == null && only == null) Source = Settings.Current.LyricsSource;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) { Log.Warn($"가사 실패: {e.Message}"); }
        Loading = false;
        Changed?.Invoke();
    }

    /// <summary>지금 시간에 부르는 줄 번호 (-1 = 아직 시작 전 · 시간 없는 가사)</summary>
    public int IndexAt(double seconds)
    {
        var lines = Lines;
        if (lines == null || !Synced) return -1;
        var ms = seconds * 1000;
        int lo = 0, hi = lines.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (lines[mid].TimeMs <= ms) lo = mid + 1;
            else hi = mid;
        }
        return lo - 1;
    }
}

/// <summary>
/// 재생 화면의 실시간 가사 — Win2D 로 직접 그린다. pear synced-lyrics 'fancy' + One UI 테마(21 · 50) 값 그대로:
///  · 글자 22px, 줄 사이 여유(위아래 8 + 2), 지금 줄이 화면 가운데에 오도록 부드럽게 스크롤
///  · 다른 줄: Bold(700) · 투명도 0.3 · 크기 0.96 (왼쪽 기준) / 지금 줄: ExtraBold(800) · 1 · 1 — 440ms 로 바뀜
///  · 지금 줄은 앨범 색 빛(text-shadow 24px)이 줄 길이 동안 사그라든다 (번진 빛은 줄마다 한 번만 그림)
///  · 마우스를 올린 줄은 둥근 옅은 바탕, 누르면 그 위치로 이동. 위 · 아래 끝은 흐려진다
///  · 시간 없는 가사(YT Music 글자 가사 등)는 전부 밝게, 휠로 넘긴다
/// </summary>
public sealed partial class LyricsView : Grid
{
    private const float FontSize = 22;
    private const float LineGap = 20;
    private const float FadeTop = 44, FadeBottom = 56;
    private const float Inset = 12;

    /// <summary>빛 색 (앨범 색) — MainWindow 가 곡이 바뀔 때 넣는다</summary>
    public static Color Glow { get; set; } = Colors.White;

    private readonly CanvasControl _canvas = new();
    private readonly TextBlock _empty;
    private FrameworkElement? _loadingLines;
    private float _scroll, _scrollTarget;
    private const float ScrollMs = 520;
    private float _lineScroll, _tweenFrom, _tweenTo, _wheel;
    private long _tweenAt;
    private float _userOffset; // 휠로 직접 굴린 양 (몇 초 뒤 제자리로)
    private bool _manual;
    private readonly IconButton _resume = Pill();
    private int _wordLine = -1, _wordIndex = -1;
    private Rect[] _wordBounds = [];
    private void Follow()
    {
        if (_manual)
        {
            _lineScroll = _tweenFrom = _tweenTo = _scroll;
            _wheel = 0;
        }
        _manual = false;
        _userOffset = 0;
        _resume.Visibility = Visibility.Collapsed;
        Wake();
    }
    private readonly List<(float Top, float Height)> _layout = new();
    /// <summary>줄마다 글자 배치를 한 번만 만들어 둔다 (지금 줄 굵게 · 나머지) — 매 프레임 새로 만들지 않게</summary>
    private readonly List<(CanvasTextLayout On, CanvasTextLayout? Off, CanvasTextLayout? Sub, float SubY)> _text = new();
    private CanvasRenderTarget? _glowBmp;
    private CanvasTextLayout? _glowFor;
    private Color _glowColor;
    private static readonly CanvasTextFormat FmtOn = Format(FontSize, FontWeights.ExtraBold), FmtOff = Format(FontSize, FontWeights.Bold);
    // 번역을 켜면: 원문은 작게, 그 아래 한국어 (YouTube Music 앱과 같은 비율)
    private static readonly CanvasTextFormat SplitOn = Format(SplitSize, FontWeights.ExtraBold), SplitOff = Format(SplitSize, FontWeights.Bold), FmtSub = Format(15, FontWeights.SemiBold);
    private const float SplitSize = 16, SplitGap = 24, SubGap = 2;
    private bool _loaded, _looping, _sleeping;
    private float _layoutWidth = -1, _layoutDpi;
    private List<LyricLine>? _layoutLines;
    private readonly float[] _glow = new float[4096];
    private long _last;
    private bool _active;
    private int _current = -1;
    private long _currentAt;
    private int _hover = -1;

    public LyricsView()
    {
        Background = new SolidColorBrush(Colors.Transparent);
        _canvas.Draw += OnDraw;
        Children.Add(_canvas);
        _empty = Theme.Text("", 16, FontWeights.SemiBold, Theme.Secondary);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(_empty);
        var resume = Theme.Text("현재 가사로", 14, FontWeights.SemiBold, Colors.White);
        resume.Margin = PillInset;
        resume.VerticalAlignment = VerticalAlignment.Center;
        _resume.Content = resume;
        _resume.Background = SmoothShape.Glass(_resume, 0.16, 24);
        BuildTranslateButton();
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
        };
        actions.Children.Add(_resume);
        actions.Children.Add(_translate);
        Children.Add(actions);
        _translate.Click += ToggleTranslation;
        _resume.Click += Follow;
        LyricsState.Instance.Changed += OnLyricsChanged;
        PlayerService.Instance.StateChanged += Wake;
        _canvas.CreateResources += (_, _) => ClearText();
        Loaded += (_, _) => { _loaded = true; SyncLoop(); OnLyricsChanged(); };
        Unloaded += (_, _) => { CancelTranslation(); _loaded = false; SyncLoop(); };
        Tapped += OnTapped;
        PointerMoved += (_, e) =>
        {
            var h = LineAt((float)e.GetCurrentPoint(this).Position.Y);
            if (h == _hover) return;
            _hover = h;
            Wake();
        };
        PointerExited += (_, _) => { _hover = -1; Wake(); };
        PointerWheelChanged += (_, e) =>
        {
            _userOffset -= e.GetCurrentPoint(this).Properties.MouseWheelDelta * 0.6f;
            if (LyricsState.Instance.Synced && !_manual)
            {
                _manual = true;
                _resume.Visibility = Visibility.Visible;
                Anim.Appear(_resume, 0, 6);
            }
            e.Handled = true;
            Wake();
        };
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand);
    }

    /// <summary>탭이 보일 때만 그린다</summary>
    public bool Active
    {
        get => _active;
        set
        {
            _active = value;
            _sleeping = false;
            SyncLoop();
            if (value) _canvas.Invalidate();
        }
    }

    /// <summary>
    /// 매 프레임 그리기는 가사 탭이 보일 때만, 그리고 멈춘 채 다 가라앉으면 쉰다
    /// (프레임 구독만 있어도 앱 전체가 1초에 60번 다시 그려져서)
    /// </summary>
    private void SyncLoop()
    {
        var want = _loaded && _active && !_sleeping;
        if (want == _looping) return;
        _looping = want;
        if (want)
        {
            _last = 0;
            RenderLoop.Main.Rendering += OnFrame;
        }
        else RenderLoop.Main.Rendering -= OnFrame;
    }

    private void Wake()
    {
        _sleeping = false;
        SyncLoop();
    }

    private void ClearText()
    {
        DropGhosts();
        foreach (var (on, off, sub, _) in _text)
        {
            on.Dispose();
            off?.Dispose();
            sub?.Dispose();
        }
        _text.Clear();
        _wordLine = _wordIndex = -1;
        _wordBounds = [];
        _glowBmp?.Dispose();
        _glowBmp = null;
        _glowFor = null;
        _layoutLines = null;
    }

    private void OnLyricsChanged()
    {
        var s = LyricsState.Instance;
        ResetTranslation(s.Lines);
        if (s.Loading && _loadingLines == null) Children.Add(_loadingLines = Skeleton.Lyrics(Inset));
        else if (!s.Loading && _loadingLines != null)
        {
            Skeleton.Leave(this, _loadingLines);
            _loadingLines = null;
        }
        _empty.Text = s.Loading ? "" : s.Lines == null ? (s.ForVideo == null ? "" : "이 출처에서 가사를 찾지 못함") : "";
        _layoutLines = null;
        Follow();
        _current = -1;
        _wheel = 0;
        if (!s.Synced) _scroll = _lineScroll = _tweenFrom = _tweenTo = -8;
        Array.Clear(_glow);
        Wake();
        _canvas.Invalidate();
    }

    private static CanvasTextFormat Format(float size, Windows.UI.Text.FontWeight weight) => new()
    {
        FontFamily = Win2DFont.Family,
        FontSize = size,
        FontWeight = weight,
        WordWrapping = CanvasWordWrapping.WholeWord,
        LineSpacingMode = CanvasLineSpacingMode.Proportional,
        LineSpacing = 1.3f,
    };

    private void EnsureLayout(ICanvasResourceCreatorWithDpi sender, float width)
    {
        var lines = LyricsState.Instance.Lines;
        if (lines == _layoutLines && _translated == _layoutSplit && sender.Dpi == _layoutDpi && Math.Abs(width - _layoutWidth) < 0.5f) return;
        // 번역을 켜고 끌 때: 보던 줄은 제자리에 두고, 나머지 줄은 지금 보이는 자리에서 새 자리로 미끄러진다
        int anchor = -1;
        float[] before = [];
        if (lines != null && lines == _layoutLines && _translated != _layoutSplit && _layout.Count == lines.Count)
        {
            anchor = _manual || !LyricsState.Instance.Synced ? Nearest((float)ActualHeight / 2) : _current;
            before = _layout.Select((row, i) => row.Top - _scroll + Shift(i)).ToArray();
        }
        float center = anchor >= 0 && anchor < _layout.Count ? _layout[anchor].Top + _layout[anchor].Height / 2 : 0;
        bool morph = before.Length > 0 && Anim.Enabled;
        var ghosts = morph ? TakeGhosts() : [];
        _layoutDpi = sender.Dpi;
        ClearText();
        _ghosts = ghosts;
        _layoutLines = lines;
        _layoutWidth = width;
        _layoutSplit = _translated;
        _shift = [];
        _layout.Clear();
        if (lines == null) return;
        var y = 0f;
        for (var i = 0; i < lines.Count; i++)
        {
            var text = lines[i].Text;
            var tl = new CanvasTextLayout(sender, string.IsNullOrEmpty(text) ? "♪" : text, _layoutSplit ? SplitOn : FmtOn, width, 9999);
            var h = (float)tl.LayoutBounds.Height;
            CanvasTextLayout? sub = null;
            var subY = h + SubGap;
            // 원래 한국어인 줄 · 간주(♪)는 번역이 원문과 같다 → 한 번만
            if (_layoutSplit && _korean![i].Text.Trim() is { Length: > 0 } korean && korean != text.Trim())
            {
                sub = new CanvasTextLayout(sender, korean, FmtSub, width, 9999);
                h = subY + (float)sub.LayoutBounds.Height;
            }
            _layout.Add((y, h));
            _text.Add((tl, null, sub, subY));
            y += h + (_layoutSplit ? SplitGap : LineGap);
        }
        RestoreAnchor(anchor, center);
        if (!morph) return;
        MarkReflow();
        _shift = before.Select((from, i) => from - (_layout[i].Top - _scroll)).ToArray();
        _shiftAt = Anim.Now;
        Wake();
    }

    private void OnFrame(object? sender, object e)
    {
        if (!_active || LyricsState.Instance.Lines == null)
        {
            _sleeping = true;
            SyncLoop();
            return;
        }
        var now = Anim.Now;
        // 화면 주사율 그대로 돈다 — 15ms 로 거르면 60Hz 에서 프레임이 들쭉날쭉 빠졌다
        if (now == _last) return;
        var dt = _last == 0 ? 0.016f : Math.Min((now - _last) / 1000f, 0.1f);
        _last = now;
        var synced = LyricsState.Instance.Synced;
        // 시간 없는 가사는 휠로 굴린 자리에 그대로 둔다
        if (_manual && _layout.Count > 0)
            _userOffset = Math.Clamp(_userOffset, -_lineScroll - 8,
                Math.Max(-8, _layout[^1].Top + _layout[^1].Height - (float)ActualHeight + 72) - _lineScroll);
        if (!synced) _userOffset = Math.Clamp(_userOffset, 0, Math.Max(0, (_layout.Count > 0 ? _layout[^1].Top + _layout[^1].Height : 0) - (float)ActualHeight + 80));
        var p = PlayerService.Instance;
        var idx = LyricsState.Instance.IndexAt(p.Position + 0.15);
        if (idx != _current) { _current = idx; _currentAt = now; }
        if (idx >= 0 && idx < _layout.Count)
        {
            var (top, h) = _layout[idx];
            // 지금 줄이 가운데에 (pear: scrollToIndex align center)
            _scrollTarget = top + h / 2 - (float)ActualHeight / 2;
        }
        else _scrollTarget = synced ? -(float)ActualHeight / 2 + 40 : -8;
        // 줄 넘김은 정해진 시간(ScrollMs) 동안 ease-in-out 으로 딱 끝난다.
        // 예전 지수 감쇠(τ 0.14)는 꼬리가 길어서, 스크롤이 끝난 듯한 뒤에도 나머지 줄이 0.5초쯤 서브픽셀로 기어가며 떨려 보였다
        if (_manual)
        {
            _tweenFrom = _tweenTo = _scrollTarget = _lineScroll;
        }
        var delta = _scrollTarget - _tweenTo;
        if (MathF.Abs(delta) >= 2) { _tweenFrom = _lineScroll; _tweenTo = _scrollTarget; _tweenAt = now; }
        else if (delta != 0) { _tweenFrom += delta; _tweenTo += delta; } // 창 크기 바뀜 등 작은 변화는 그대로 따라감
        var tt = !Anim.Enabled || _manual ? 1 : Math.Clamp((now - _tweenAt) / ScrollMs, 0, 1);
        var ease = tt < 0.5f ? 4 * tt * tt * tt : 1 - MathF.Pow(-2 * tt + 2, 3) / 2;
        _lineScroll = _tweenFrom + (_tweenTo - _tweenFrom) * ease;
        // 휠은 따로 부드럽게
        _wheel += (_userOffset - _wheel) * (1 - MathF.Exp(-dt / 0.1f));
        if (MathF.Abs(_userOffset - _wheel) < 0.1f) _wheel = _userOffset;
        _scroll = _lineScroll + _wheel;
        // 줄 상태 전환 440ms (ease) ≈ 시간 상수 0.11초
        var settled = now - _shiftAt >= ShiftMs && tt >= 1 && _wheel == _userOffset && (_manual || !synced || MathF.Abs(_userOffset) < 0.3f);
        for (var i = 0; i < _layout.Count && i < _glow.Length; i++)
        {
            var want = i == idx || !synced ? 1f : 0f;
            _glow[i] += (want - _glow[i]) * (1 - MathF.Exp(-dt / 0.11f));
            if (MathF.Abs(want - _glow[i]) > 0.003f) settled = false;
        }
        _canvas.Invalidate();
        // 멈춰 있고(또는 시간 없는 가사) 스크롤 · 빛이 다 끝났으면 쉰다 — 재생 · 마우스 · 휠 · 가사 바뀜에 깬다
        if (settled && (!p.IsPlaying || !synced) && now - _currentAt > 6500)
        {
            _sleeping = true;
            SyncLoop();
        }
    }

    private const int ShiftMs = 520;
    private bool _layoutSplit;
    private float[] _shift = []; // 번역을 켜고 끈 순간 줄마다 옛 자리까지의 거리
    private long _shiftAt;

    // 쉬다가 막 깨면 _last 가 0 이다 — 그대로 쓰면 끝난 전환이 처음 자리로 되돌아가 보인다
    private float Shift(int index) => index >= _shift.Length ? 0
        : _shift[index] * (1 - MorphProgress());

    private int Nearest(float y)
    {
        var best = -1;
        var distance = float.MaxValue;
        for (var i = 0; i < _layout.Count; i++)
        {
            var d = MathF.Abs(RowY(_layout[i].Top, i) + _layout[i].Height / 2 - y);
            if (d < distance) (best, distance) = (i, d);
        }
        return best;
    }

    private float RowY(float top, int index)
    {
        float y = top - _scroll + Shift(index);
        if (_manual || !Anim.Enabled || _current < 0) return y;
        var delta = _tweenTo - _tweenFrom;
        if (Math.Abs(delta) > 180) return y;
        float t = Math.Clamp((_last - _tweenAt) / ScrollMs, 0, 1);
        return y + Math.Clamp(delta * 0.07f, -5, 5) * Math.Clamp(index - _current, -2, 2) * MathF.Sin(t * MathF.PI);
    }

    private int LineAt(float y)
    {
        for (var i = 0; i < _layout.Count; i++)
        {
            var (top, lh) = _layout[i];
            var actual = RowY(top, i);
            if (y >= actual - LineGap / 2 && y <= actual + lh + LineGap / 2) return i;
        }
        return -1;
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var lines = LyricsState.Instance.Lines;
        if (lines == null) return;
        var w = (float)ActualWidth - Inset * 2 - 8;
        var h = (float)ActualHeight;
        if (w <= 0) return;
        EnsureLayout(sender, w);
        Render(sender, args.DrawingSession, w, h);
    }

    private void Render(ICanvasResourceCreatorWithDpi sender, CanvasDrawingSession ds, float w, float h)
    {
        if (LyricsState.Instance.Lines is not { } lines) return;
        if (_ghosts.Length > 0 && MorphMs() >= ShiftMs) DropGhosts();
        bool morph = _ghosts.Length > 0;
        float moved = MorphProgress(), size = VisualSize(), subShown = SubShown(), swap = Smooth(MorphMs() / 260f);
        float pixels = sender.Dpi / 96f;
        var synced = LyricsState.Instance.Synced;
        var now = Anim.Now;
        for (var i = 0; i < _layout.Count; i++)
        {
            var (top, lh) = _layout[i];
            // 번역을 켜고 끄는 동안엔 줄 높이도 글자와 함께 바뀐다
            if (morph) lh = _ghosts[i].Height + (lh - _ghosts[i].Height) * moved;
            var y = RowY(top, i);
            if (y > h + 24) break;
            if (y + lh < -24) continue;
            // 위 · 아래 끝에서는 흐려진다
            // 줄 전체가 칸 안에 들어와야 진해진다 — 위는 줄 윗변, 아래는 줄 아랫변 기준 (아래 끝에서 글자가 반쯤 잘려 보이던 것)
            var edge = Math.Clamp(Math.Min((y + 8) / FadeTop, (h - (y + lh) - 4) / FadeBottom), 0, 1);
            edge = edge * edge * (3 - 2 * edge);
            if (edge <= 0.01f) continue;
            var g = i < _glow.Length ? _glow[i] : (i == _current || !synced ? 1f : 0f);
            var text = string.IsNullOrEmpty(lines[i].Text) ? "♪" : lines[i].Text;
            var isCurrent = synced && i == _current;

            // 마우스를 올린 줄: 둥근(16) 옅은 바탕
            if (i == _hover && synced)
                ds.FillRoundedRectangle(4, y - 8, w + Inset * 2 - 8, lh + 16, 16, 16, Color.FromArgb((byte)(15 * edge), 255, 255, 255));

            var dim = synced && !_manual ? Math.Clamp(0.55f - Math.Abs(i - _current) * 0.07f, 0.26f, 0.48f) : 0.58f;
            var alpha = (dim + (1 - dim) * g) * edge;
            var glowAmt = 0f;
            if (isCurrent)
            {
                var dur = Math.Clamp(LineDuration(lines, i), 600, 6000);
                var t = (now - _currentAt) / (float)dur;
                glowAmt = Math.Clamp(1 - t, 0, 1);
            }
            var (on, off, sub, subY) = _text[i];
            if (!(isCurrent || !synced) && off == null)
            {
                off = new CanvasTextLayout(sender, text, _layoutSplit ? SplitOff : FmtOff, w, 9999);
                _text[i] = (on, off, sub, subY);
            }
            var tl = isCurrent || !synced ? on : off!;
            // 글자 크기를 변환 행렬로 축소하지 않고 굵기와 밝기로 현재 줄을 표시한다.
            float x = MathF.Round(Inset * pixels) / pixels;
            // 글자 크기가 바뀌는 동안엔 픽셀에 맞추지 않는다 (한 픽셀씩 떨려 보인다)
            if (!morph) y = MathF.Round(y * pixels) / pixels;
            var highlight = isCurrent ? AlbumColor.Mix(Colors.White, Glow, 0.36) : Colors.White;
            tl.Options = morph ? CanvasDrawTextOptions.NoPixelSnap : CanvasDrawTextOptions.Default;
            if (morph)
            {
                var ghost = _ghosts[i];
                if (ghost.Reflow)
                {
                    // 줄바꿈이 달라지는 줄은 글자를 이어서 줄일 수 없어 겹쳐 바꾼다
                    var old = isCurrent || !synced ? ghost.On : ghost.Off ?? ghost.On;
                    old.Options = CanvasDrawTextOptions.NoPixelSnap;
                    ds.Transform = Matrix3x2.CreateScale(size / ghost.Size, new Vector2(x, y));
                    ds.DrawTextLayout(old, x, y, highlight.WithAlpha(alpha * (1 - swap)));
                    ds.Transform = Matrix3x2.Identity;
                }
                if (ghost.Sub is { } leaving && sub == null && subShown > 0.01f)
                {
                    var fading = (dim * 0.6f + (0.74f - dim * 0.6f) * g) * edge * subShown;
                    leaving.Options = CanvasDrawTextOptions.NoPixelSnap;
                    ds.DrawTextLayout(leaving, x, y + ghost.SubY + ((float)tl.LayoutBounds.Height + SubGap - ghost.SubY) * moved, highlight.WithAlpha(fading));
                }
                if (sub != null) subY = ghost.TextHeight + SubGap + (subY - ghost.TextHeight - SubGap) * moved;
            }
            if (sub != null)
            {
                // 번역은 원문보다 한 단계 옅게. 지금 줄은 같은 강조색으로
                var subAlpha = (dim * 0.6f + (0.74f - dim * 0.6f) * g) * edge * subShown;
                sub.Options = morph ? CanvasDrawTextOptions.NoPixelSnap : CanvasDrawTextOptions.Default;
                ds.DrawTextLayout(sub, x, morph ? y + subY : MathF.Round((y + subY) * pixels) / pixels, highlight.WithAlpha(subAlpha));
            }
            if (morph)
            {
                float scale = size / (_layoutSplit ? SplitSize : FontSize);
                if (_ghosts[i].Reflow)
                {
                    scale = Math.Min(scale, Math.Max(1, w / Math.Max(1, (float)tl.LayoutBounds.Width)));
                    alpha *= swap;
                    glowAmt *= swap;
                }
                ds.Transform = Matrix3x2.CreateScale(scale, new Vector2(x, y));
            }
            if (glowAmt > 0.01f && Glow.A > 0)
            {
                // 앨범 색 빛 (text-shadow 0 0 1.5rem, 70%) — 줄 길이 동안 0 으로
                // 번진 빛은 줄이 바뀔 때 한 번만 그려 두고, 프레임마다 투명도만 바꾼다 (매 프레임 블러 → 프레임 끊김)
                var bmp = GlowBitmap(sender, tl);
                ds.DrawImage(bmp, x - GlowPad, y - GlowPad, bmp.Bounds, glowAmt * edge);
            }
            var words = lines[i].Words;
            if (isCurrent && words.Length > 0)
            {
                double ms = PlayerService.Instance.Position * 1000;
                int active = words.Length - 1;
                while (active >= 0 && words[active].TimeMs > ms) active--;
                if (_wordLine != i || _wordIndex != active)
                {
                    _wordLine = i;
                    _wordIndex = active;
                    _wordBounds = active < 0 ? [] : tl.GetCharacterRegions(words[active].Start, words[active].Length)
                        .Select(r => r.LayoutBounds).ToArray();
                }
                ds.DrawTextLayout(tl, x, y, Colors.White.WithAlpha(alpha * 0.55));
                foreach (var bounds in _wordBounds)
                    using (ds.CreateLayer(1f, new Rect(x + bounds.X, y + bounds.Y, bounds.Width, bounds.Height)))
                        ds.DrawTextLayout(tl, x, y, highlight.WithAlpha(alpha));
            }
            else ds.DrawTextLayout(tl, x, y, highlight.WithAlpha(alpha));
            if (morph) ds.Transform = Matrix3x2.Identity;
        }
    }

    private const float GlowPad = 36; // 블러 12 의 번짐(≈3σ)이 잘리지 않을 여백

    private CanvasRenderTarget GlowBitmap(ICanvasResourceCreatorWithDpi sender, CanvasTextLayout tl)
    {
        if (_glowBmp != null && _glowFor == tl && _glowColor == Glow) return _glowBmp;
        _glowBmp?.Dispose();
        var b = tl.LayoutBounds;
        var bmp = new CanvasRenderTarget(sender, (float)b.Right + GlowPad * 2, (float)b.Bottom + GlowPad * 2);
        using (var cl = new CanvasCommandList(sender))
        {
            using (var cds = cl.CreateDrawingSession())
                cds.DrawTextLayout(tl, GlowPad, GlowPad, Color.FromArgb(178, Glow.R, Glow.G, Glow.B));
            using var blur = new GaussianBlurEffect { Source = cl, BlurAmount = 12, BorderMode = EffectBorderMode.Soft };
            using var bds = bmp.CreateDrawingSession();
            bds.Clear(Colors.Transparent);
            bds.DrawImage(blur);
        }
        _glowBmp = bmp;
        _glowFor = tl;
        _glowColor = Glow;
        return bmp;
    }

    private static int LineDuration(List<LyricLine> lines, int i) =>
        i + 1 < lines.Count ? lines[i + 1].TimeMs - lines[i].TimeMs : 2000;

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        var lines = LyricsState.Instance.Lines;
        if (lines == null || !LyricsState.Instance.Synced) return;
        var i = LineAt((float)e.GetPosition(this).Y);
        if (i < 0) return;
        PlayerService.Instance.Seek(lines[i].TimeMs / 1000.0 + 0.01);
        Follow();
    }
}

/// <summary>
/// 가사 출처 고르기 (pear synced-lyrics 와 같은 모양) — 유리 카드 안에 ‹ [✓ 출처 이름 ☆] ›, 아래 점(지금 몇 번째).
/// ✓ = 이 출처에서 찾음, ☆ 누르면 앞으로 먼저 찾을 출처(★)
/// </summary>
public sealed class LyricsSourceBar : Grid
{
    private static readonly (LyricsSource Src, string Name)[] Sources =
        new (LyricsSource Src, string Name)[] { (LyricsSource.LRCLib, "LRCLib"), (LyricsSource.YTMusic, "YTMusic"), (LyricsSource.Genie, "지니"), (LyricsSource.NetEase, "NetEase"), (LyricsSource.Musixmatch, "MusixMatch"), (LyricsSource.Genius, "Genius") }
            .Where(x => LyricsService.Enabled(x.Src)).ToArray();
    private readonly StackPanel _center = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };

    /// <summary>바깥 칸 — 이 높이를 0 ↔ 84 로 접었다 폈다 한다 (카드는 그 안에서 잘린다)</summary>
    public Grid Host { get; } = new() { Height = 0, VerticalAlignment = VerticalAlignment.Top };
    private const double FullHeight = 84;
    private readonly DispatcherQueueTimer _hideTimer;
    private bool _pointerIn, _shown;

    /// <summary>펼쳐져 있으면 접고, 접혀 있으면 펼친다 ('가사' 탭 우클릭)</summary>
    public void Toggle()
    {
        if (_shown) { _hideTimer.Stop(); _shown = false; AnimateHost(0, 0); }
        else Peek();
    }

    /// <summary>펼치고 3초 뒤 접는다 (마우스가 카드 위에 있는 동안은 안 접힌다)</summary>
    public void Peek()
    {
        if (!_shown)
        {
            _shown = true;
            AnimateHost(FullHeight, 1);
        }
        _hideTimer.Stop();
        if (!_pointerIn) _hideTimer.Start();
    }

    private void HideNow()
    {
        if (!_shown || _pointerIn) return;
        _shown = false;
        AnimateHost(0, 0);
    }

    private void AnimateHost(double height, double opacity)
    {
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        var h = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = height,
            Duration = TimeSpan.FromMilliseconds(Anim.D(360)),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.ExponentialEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut, Exponent = 5 },
            EnableDependentAnimation = true,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(h, Host);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(h, "Height");
        sb.Children.Add(h);
        sb.Begin();
        Anim.Opacity(this, (float)opacity, Anim.Fast);
    }

    public LyricsSourceBar()
    {
        Host.Children.Add(this);
        Anim.V(this).Opacity = 0; // 처음엔 접힌 채로
        VerticalAlignment = VerticalAlignment.Top;
        _hideTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _hideTimer.Interval = TimeSpan.FromSeconds(3);
        _hideTimer.IsRepeating = false;
        _hideTimer.Tick += (_, _) => HideNow();
        PointerEntered += (_, _) => { _pointerIn = true; _hideTimer.Stop(); };
        PointerExited += (_, _) => { _pointerIn = false; _hideTimer.Stop(); _hideTimer.Start(); };
        Height = 70;
        // pear 21: 가사 출처 카드 — 칩 색, 16px 둥근 모서리, 테두리 없음
        CornerRadius = new CornerRadius(16);
        Background = Theme.B(Theme.Chip);
        Margin = new Thickness(0, 6, 0, 8);
        var prev = new IconButton(36) { Content = Theme.Icon(Icons.ChevronLeft, 20, Colors.White, stroke: true, strokeWidth: 2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(24, 0, 0, 0) };
        var next = new IconButton(36) { Content = Theme.Icon(Icons.ChevronRight, 20, Colors.White, stroke: true, strokeWidth: 2), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 24, 0) };
        prev.Click += () => Step(-1);
        next.Click += () => Step(1);
        Children.Add(prev);
        Children.Add(next);
        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 8 };
        mid.Children.Add(_center);
        mid.Children.Add(_dots);
        Children.Add(mid);
        LyricsState.Instance.Changed += Update;
        Update();
    }

    private static int IndexOf(LyricsSource s) => Math.Max(0, Array.FindIndex(Sources, x => x.Src == s));

    private void Step(int d)
    {
        var i = (IndexOf(LyricsState.Instance.Source) + d + Sources.Length) % Sources.Length;
        Anim.Appear(_center, 0, 0);
        LyricsState.Instance.Choose(Sources[i].Src);
    }

    private void Update()
    {
        if (_shown) Peek(); // 펼쳐 둔 동안 출처를 바꾸면 접히는 시간을 다시 센다 (곡이 바뀐다고 펼치지는 않는다)
        var s = LyricsState.Instance;
        var i = IndexOf(s.Source);
        _center.Children.Clear();
        if (s.Found.TryGetValue(s.Source, out var found) && found)
        {
            // ✓ 흰 동그라미 안 체크
            var g = new Grid { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(SmoothShape.Disc(18, Colors.White));
            g.Children.Add(Theme.Icon(Icons.Check, 14, Colors.Black, stroke: true, strokeWidth: 2.6));
            _center.Children.Add(g);
        }
        var name = Theme.Text(Sources[i].Name, 15, FontWeights.SemiBold, Theme.OnSurface);
        name.VerticalAlignment = VerticalAlignment.Center;
        _center.Children.Add(name);
        var preferred = Settings.Current.LyricsSource == s.Source;
        var star = new IconButton(28) { Content = Theme.Icon(Icons.Star, 20, Colors.White, stroke: !preferred, strokeWidth: 1.6) };
        Tip.Set(star, preferred ? "기본 가사 출처" : "기본 가사 출처로 정하기");
        var src = s.Source;
        star.Click += () => LyricsState.Instance.SetPreferred(src);
        _center.Children.Add(star);
        _dots.Children.Clear();
        for (var k = 0; k < Sources.Length; k++)
            _dots.Children.Add(SmoothShape.Disc(5, k == i ? Colors.White : Color.FromArgb(90, 255, 255, 255)));
    }
}
