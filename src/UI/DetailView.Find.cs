using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>재생목록 화면의 곡 찾기 · 순서 바꾸기 — 보이는 순서만 바꾸고, 재생도 그 순서로 한다</summary>
public sealed partial class DetailView
{
    private const double FindWidth = 240, FindSize = 36;
    private int _order;
    private string _find = "";
    private bool _loadingAll;
    private TextBlock? _none;
    private Grid? _findBox;
    private TextBox? _findText;
    private DispatcherQueueTimer? _findTimer;

    private List<TrackRow> Sorted() => TrackFind.Sort(_rows, _order, r => r.Track);

    /// <summary>곡 목록 카드 위 오른쪽 — [순서 ⌄] [돋보기]</summary>
    private FrameworkElement FindBar()
    {
        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Height = FindSize,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -24, 0, 0), // 카드 위 빈 자리에 (카드 윗변 24 에서 12 위)
        };
        bar.Children.Add(ShelvesView.SortPill(TrackFind.Orders, () => _order, i =>
        {
            if (_order == i) return;
            _order = i;
            Arrange(true);
            if (_trackList != null) Anim.Fill(_trackList);
            LoadRest();
        }));

        var clear = new SolidColorBrush(Colors.Transparent);
        var box = _findBox = new Grid { Width = FindSize, Height = FindSize, CornerRadius = new CornerRadius(FindSize / 2), Background = Theme.B(Theme.Chip) };
        var text = _findText = new TextBox
        {
            FontFamily = Theme.Font, FontSize = 14, Background = clear, BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(32, 0, 34, 0), Visibility = Visibility.Collapsed,
        };
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
            text.Resources[key] = clear;
        text.Resources["TextControlForegroundFocused"] = Theme.B(Colors.White);
        // 입력 칸의 기본 지우기(X)는 끈다 — 닫기 X 와 둘이 된다
        text.Resources["TextControlButtonForeground"] = clear;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(text, "곡 찾기");
        var close = new IconButton(28) { Content = Theme.Icon(Icons.Close, 16, Colors.White, stroke: true), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 4, 0), Visibility = Visibility.Collapsed };
        Tip.Set(close, "닫기");
        var open = new IconButton(FindSize) { Content = Theme.Icon(Icons.Search, 18, Colors.White, stroke: true), HorizontalAlignment = HorizontalAlignment.Left };
        Tip.Set(open, "곡 찾기");
        box.Children.Add(text);
        box.Children.Add(close);
        box.Children.Add(open);

        void Show(bool on)
        {
            text.Visibility = close.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on) { Anim.Fill(close, 120); text.Focus(FocusState.Programmatic); }
            else { text.Text = ""; Find(""); }
            double from = box.Width, to = on ? FindWidth : FindSize;
            if (Anim.Enabled) Tween.Run(box, 320, Tween.Out, k => box.Width = from + (to - from) * k);
            else box.Width = to;
        }
        open.Click += () => { if (text.Visibility == Visibility.Visible) text.Focus(FocusState.Programmatic); else Show(true); };
        close.Click += () => Show(false);
        text.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape) return;
            e.Handled = true;
            Show(false);
        };
        text.TextChanged += (_, _) =>
        {
            if (_findTimer == null)
            {
                _findTimer = DispatcherQueue.CreateTimer();
                _findTimer.Interval = TimeSpan.FromMilliseconds(120);
                _findTimer.IsRepeating = false;
                _findTimer.Tick += (_, _) => Find(text.Text);
            }
            _findTimer.Stop();
            _findTimer.Start();
        };
        bar.Children.Add(box);
        return bar;
    }

    private void Find(string words)
    {
        _findTimer?.Stop();
        var next = TrackFind.Clean(words);
        if (next == _find) return;
        _find = next;
        Arrange(false);
        LoadRest();
    }

    /// <summary>고른 순서로 줄을 다시 놓고(order) 찾는 말에 맞는 줄만 보인다</summary>
    private void Arrange(bool order)
    {
        if (_trackList is not { } list) return;
        var sorted = Sorted();
        if (order && !list.Children.OfType<TrackRow>().SequenceEqual(sorted))
        {
            list.Children.Clear();
            foreach (var r in sorted) list.Children.Add(r);
            if (_sentinel != null && _pager?.HasMore == true) list.Children.Add(_sentinel);
        }
        TrackRow? last = null;
        foreach (var r in sorted)
        {
            var on = TrackFind.Match(r.Track, _find);
            r.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!on) continue;
            r.Divider = true;
            last = r;
        }
        if (last != null) last.Divider = false;
        // 더 받을 곡이 남아 있으면 회색 줄이 대신 보인다
        var none = last == null && _find.Length > 0 && _pager?.HasMore != true;
        if (none && _none == null)
        {
            _none = Theme.Text("찾은 곡 없음", 14, FontWeights.SemiBold, Theme.Secondary);
            _none.Margin = new Thickness(8, 16, 8, 16);
        }
        if (_none == null) return;
        list.Children.Remove(_none);
        if (none) list.Children.Add(_none);
    }

    /// <summary>순서를 바꾸거나 찾을 때는 아직 안 받은 곡까지 있어야 맞다 — 나머지를 이어서 받는다</summary>
    private async void LoadRest()
    {
        if (_loadingAll || _pager is not { HasMore: true } pager || _order == 0 && _find.Length == 0) return;
        _loadingAll = true;
        try
        {
            while (pager.HasMore && IsLoaded && (_order != 0 || _find.Length > 0))
                if ((await pager.Next()).Count == 0) break;
        }
        finally { _loadingAll = false; }
        if (!pager.HasMore && _sentinel != null) _trackList?.Children.Remove(_sentinel);
        Arrange(true);
    }

    /// <summary>누른 곡부터 보이는 순서대로 (찾는 중이어도 나머지 곡이 이어진다)</summary>
    private void PlayRow(PageData page, TrackRow row, int hint)
    {
        if (_order == 0) { PlayFrom(page, page.Tracks, IndexOf(page, row.Track, hint)); return; }
        var sorted = Sorted();
        PlayFrom(page, sorted.Select(r => r.Track).ToList(), Math.Max(0, sorted.IndexOf(row)));
    }
}
