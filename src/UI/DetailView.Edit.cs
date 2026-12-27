using System.Text.RegularExpressions;
using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>
/// 내 재생목록 수정 — 줄을 끌어 순서를 바꾸고 ⊖ 로 뺀다. [완료] 를 눌러야 한꺼번에 저장되고, [취소] 는 고치기 전으로.
/// ⚠️ 고치는 동안 page.Tracks 는 그대로 두고 _rows 만 움직인다 (저장이 되고 나서야 맞춘다)
/// </summary>
public sealed partial class DetailView
{
    /// <param name="Rows">고치기 전의 줄 전부 (뺀 줄도 되살릴 수 있게)</param>
    /// <param name="Order">YT 에 저장돼 있는 순서 (줄 번호)</param>
    private sealed record EditState(List<TrackRow> Rows, List<string> Order, string Count)
    {
        public bool Saving { get; set; }
    }

    private EditState? _edit;
    private Grid? _buttons;
    private FrameworkElement? _findBar, _library;
    private TextBlock? _countLine;
    private readonly Dictionary<string, List<string>> _again = new();
    private readonly HashSet<TrackRow> _wired = new();
    private bool _entering;
    private Task<bool>? _saving;

    /// <summary>YT 에 보내는 곳 (검사할 때 바꿔 끼운다)</summary>
    internal static Func<string, List<PlaylistStep>, Task<bool>> SendEdit = (id, steps) => InnerTube.Instance.EditPlaylist(id, steps);

    internal bool Editing => _edit != null;
    internal bool EditDirty => _edit is { } e && !e.Order.SequenceEqual(_rows.Select(IdOf));
    private static string IdOf(TrackRow r) => r.Track.SetIds![0];

    /// <summary>고칠 수 있는 재생목록인지 — YT 가 곡 메뉴에 '재생목록에서 삭제' 를 주는 목록 (내 것 · 함께 만드는 것)</summary>
    private bool CanEdit(PageData page) =>
        page.Kind == PageKind.Playlist && _browseId.StartsWith("VL") &&
        page.Tracks.Any(t => t.SetIds != null && t.Menu?.Any(m => m.Endpoint?.Contains("ACTION_REMOVE_VIDEO") == true) == true);

    private async void BeginEdit(FrameworkElement button)
    {
        if (_edit != null || _entering) return;
        if (!Auth.IsLoggedIn) { Toast.NeedLogin(); return; }
        _entering = true;
        try
        {
            // 끝까지 있어야 맨 끝으로 옮길 수 있다
            if (_pager is { HasMore: true } pager)
            {
                button.IsHitTestVisible = false;
                Anim.Opacity(button, 0.4f, 160);
                while (pager.HasMore && (await pager.Next()).Count > 0) { }
                button.IsHitTestVisible = true;
                Anim.Opacity(button, 1, 160);
                if (!IsLoaded || Visibility != Visibility.Visible) return;
            }
            if (_pager?.Failed == true) { Toast.Show("곡을 다 불러오지 못함"); return; }
            if (_rows.Count == 0 || _rows.Any(r => r.Track.SetIds is not { Length: > 0 })) { Toast.Show("수정할 수 없는 재생목록"); return; }
            EnterEdit();
        }
        finally { _entering = false; }
    }

    /// <summary>화면에 보이는 줄인지 (보이는 줄만 움직인다)</summary>
    private Func<int, bool> InView()
    {
        if (_trackList is not { IsLoaded: true } list || Scroller.ActualHeight <= 0) return _ => false;
        var top = list.TransformToVisual(Scroller).TransformPoint(new Point(0, 0)).Y;
        return i => top + (i + 1) * 68 > 0 && top + i * 68 < Scroller.ActualHeight;
    }

    private void EnterEdit()
    {
        // 기본 순서에서 고친다
        _find = "";
        _findTimer?.Stop();
        _order = 0;
        Arrange(true);
        if (_sentinel != null) _trackList!.Children.Remove(_sentinel);
        if (_findBar is { } bar) (bar.Parent as Panel)?.Children.Remove(bar);
        _edit = new EditState(_rows.ToList(), _rows.Select(IdOf).ToList(), _countLine?.Text ?? "");
        ShowButtons(EditButtons);
        Restyle(true);
    }

    private int _style;

    /// <summary>줄 모양을 바꾼다 — 보이는 줄은 바로, 나머지는 가까운 줄부터 틈틈이 (수백 줄을 한 번에 바꾸면 화면이 멈춘다)</summary>
    private void Restyle(bool on)
    {
        var gen = ++_style;
        var seen = InView();
        var first = Math.Max(0, Enumerable.Range(0, _rows.Count).FirstOrDefault(seen));
        var later = new Queue<TrackRow>(Enumerable.Range(0, _rows.Count).Where(i => !seen(i)).OrderBy(i => Math.Abs(i - first)).Select(i => _rows[i]));
        for (var i = 0; i < _rows.Count; i++)
            if (seen(i)) EditRow(_rows[i], on, true);
        void Rest()
        {
            if (_style != gen) return;
            for (var n = 0; n < 8 && later.TryDequeue(out var r); n++) EditRow(r, on, false);
            if (later.Count > 0) DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Rest);
        }
        Rest();
    }

    private void EditRow(TrackRow row, bool on, bool slide)
    {
        row.SetEdit(on, slide);
        if (!on || !_wired.Add(row)) return;
        row.RemoveAsked += RemoveRow;
        EnableDrag(row);
    }

    private FrameworkElement EditButtons()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(OneDialog.Button("취소", false, () => { if (_edit is { Saving: false }) LeaveEdit(); }, 40));
        row.Children.Add(OneDialog.Button("완료", true, () => _ = SaveEdit(), 40));
        return row;
    }

    private void ShowButtons(Func<FrameworkElement> make)
    {
        if (_buttons == null) return;
        // ⚠️ 다시 쓸 보관함 버튼은 줄이 살아 있을 때 뗀다 — 버린 뒤에는 Parent 가 비어도 안에서는 붙어 있어 다시 넣을 때 죽는다
        if (_library is { } keep && _buttons.Children.FirstOrDefault() is Panel old) old.Children.Remove(keep);
        _buttons.Children.Clear();
        var next = make();
        _buttons.Children.Add(next);
        Anim.Fill(next);
    }

    private void RemoveRow(TrackRow row)
    {
        if (_edit is not { Saving: false } || _dragRow != null || !_rows.Remove(row)) return;
        Fold.Close(row);
        Edited();
    }

    /// <summary>줄이 바뀐 뒤 — 구분선 · 곡 수 · 빈 카드</summary>
    private void Edited()
    {
        for (var i = 0; i < _rows.Count; i++) _rows[i].Divider = i < _rows.Count - 1;
        if (_edit is { } e && _countLine != null)
        {
            var gone = e.Rows.Except(_rows).ToList();
            _countLine.Text = CountText(e.Count, gone.Count, gone.Sum(r => r.Track.DurationSec));
        }
        if (_trackList?.Parent is FrameworkElement card) card.Visibility = _rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>'트랙 30개 • 1시간 39분' 에서 뺀 만큼 줄인다</summary>
    internal static string CountText(string text, int removed, int seconds)
    {
        if (removed == 0) return text;
        text = Regex.Replace(text, @"(\d[\d,]*)(?=(개|곡))", m => Math.Max(0, int.Parse(m.Value.Replace(",", "")) - removed).ToString("N0"));
        return Regex.Replace(text, @"(?:(\d+)시간 ?)?(\d+)분$", m =>
        {
            var left = Math.Max(0, (m.Groups[1].Success ? int.Parse(m.Groups[1].Value) * 60 : 0) + int.Parse(m.Groups[2].Value) - (int)Math.Round(seconds / 60d));
            return left >= 60 ? $"{left / 60}시간 {left % 60}분" : $"{left}분";
        });
    }

    /// <summary>수정을 끝낸다 — 저장된 순서(Order)대로 줄을 되돌린다. 저장이 다 됐으면 지금 모습 그대로다</summary>
    private void LeaveEdit()
    {
        if (_edit is not { } e || _page is not { } page) return;
        EndDrag();
        var byId = e.Rows.ToDictionary(IdOf);
        var rows = e.Order.Select(id => byId[id]).ToList();
        foreach (var back in rows.Except(_rows).ToList()) Fold.Open(back);
        foreach (var gone in e.Rows.Except(rows).ToList())
        {
            _trackList!.Children.Remove(gone);
            _known.Remove(gone.Track.VideoId);
            _again.Remove(gone.Track.VideoId);
        }
        // 자리가 바뀐 줄만 옮긴다 — 수백 줄을 다 뺐다 넣으면 화면이 그동안 멈춘다
        var shown = _trackList!.Children;
        foreach (var s in PlaylistEdit.Moves(shown.OfType<TrackRow>().Select(IdOf).ToList(), e.Order))
        {
            var from = shown.IndexOf(byId[s.SetId]);
            var to = s.Before != null ? shown.IndexOf(byId[s.Before]) : shown.Count;
            shown.Move((uint)from, (uint)(from < to ? to - 1 : to));
        }
        _rows.Clear();
        _rows.AddRange(rows);
        Edited();
        _edit = null;
        page.Tracks.Clear();
        page.Tracks.AddRange(rows.Select(r => r.Track));
        Arrange(true);
        Restyle(false);
        if (_rows.Count > 1 && (_trackList!.Parent as FrameworkElement)?.Parent is Grid g)
        {
            g.Children.Add(_findBar = FindBar()); // 순서 · 찾는 말을 처음으로 되돌린 새 줄
            Anim.Fill(_findBar);
        }
        ShowButtons(() => HeadButtons(page));
        MarkCurrent();
    }

    private Task<bool> SaveEdit() => _saving is { IsCompleted: false } running ? running : _saving = Save();

    /// <summary>바뀐 것만 보낸다. 안 되면 고치던 모습 그대로 두어 다시 누를 수 있다</summary>
    private async Task<bool> Save()
    {
        if (_edit is not { } e) return true;
        EndDrag();
        if (!EditDirty) { LeaveEdit(); return true; }
        e.Saving = true;
        if (_buttons != null) { _buttons.IsHitTestVisible = false; Anim.Opacity(_buttons, 0.4f, 160); }
        var ok = true;
        try
        {
            var want = _rows.Select(IdOf).ToList();
            var keep = want.ToHashSet();
            var steps = new List<PlaylistStep>();
            foreach (var r in e.Rows.Where(r => e.Order.Contains(IdOf(r)) && !keep.Contains(IdOf(r))))
            {
                // 같은 곡이 여러 번 들었으면 보이지 않던 것부터 — 다 빠져야 줄이 빠진 것이다
                var ids = r.Track.SetIds!.Concat(_again.GetValueOrDefault(r.Track.VideoId) ?? []).Distinct().Reverse();
                steps.AddRange(ids.Select(id => new PlaylistStep(id, Removed: r.Track.VideoId)));
            }
            steps.AddRange(PlaylistEdit.Moves(e.Order.Where(keep.Contains).ToList(), want));
            foreach (var part in steps.Chunk(PlaylistEdit.Batch))
            {
                if (!await SendEdit(_browseId[2..], part.ToList())) { ok = false; break; }
                PlaylistEdit.Apply(e.Order, part);
            }
        }
        catch (Exception x)
        {
            Log.Warn($"재생목록 수정 저장 실패: {x.Message}");
            ok = false;
        }
        e.Saving = false;
        if (_buttons != null) { _buttons.IsHitTestVisible = true; Anim.Opacity(_buttons, 1, 160); }
        if (!ok) { Toast.Failed("재생목록을 저장하지 못함"); return false; }
        if (_edit == e) LeaveEdit();
        Toast.Show("재생목록 저장됨");
        return true;
    }

    /// <summary>고친 채로 화면을 떠나려 할 때 — 떠나도 되면 true. X · Esc 는 남아서 계속 고친다</summary>
    internal async Task<bool> AskLeave()
    {
        if (_edit is not { } e) return true;
        if (!e.Saving)
        {
            var save = false;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
            var answered = await OneDialog.Show("수정한 내용 저장", row, "", width: 360, ready: done =>
            {
                row.Children.Add(OneDialog.Button("저장 안 함", false, () => done()));
                row.Children.Add(OneDialog.Button("저장", true, () => { save = true; done(); }));
            });
            if (!answered) return false;
            if (_edit != e) return true;
            if (!save) { LeaveEdit(); return true; }
        }
        return await SaveEdit();
    }

    // ── 줄 끌기 (다음 트랙과 같은 움직임) ──
    // 자리는 화면(Scroller) 기준 + 굴러간 만큼으로 센다 — 끝에 대고 가만히 있어도 목록이 굴러가며 줄이 따라온다
    private const double RowStep = 68;
    private TrackRow? _dragRow;
    private bool _dragging;
    private double _dragStart, _dragOffset, _dragPointer, _dragY;
    private int _dragFrom, _dragTo;
    private DispatcherQueueTimer? _dragTimer;

    private void EnableDrag(TrackRow row)
    {
        row.PointerPressed += (_, e) =>
        {
            var p = e.GetCurrentPoint(Scroller);
            if (_edit is not { Saving: false } || !row.Editing || _dragRow != null || !p.Properties.IsLeftButtonPressed) return;
            _dragRow = row;
            _dragStart = _dragPointer = p.Position.Y;
            _dragOffset = Scroller.VerticalOffset;
        };
        row.PointerMoved += (_, e) =>
        {
            if (_dragRow != row) return;
            var p = e.GetCurrentPoint(Scroller);
            if (!p.Properties.IsLeftButtonPressed) { EndDrag(); return; }
            _dragPointer = p.Position.Y;
            if (!_dragging)
            {
                if (Math.Abs(_dragPointer - _dragStart) < 6 || !row.CapturePointer(e.Pointer)) return;
                BeginDrag(row);
            }
            DragTo();
            e.Handled = true;
        };
        row.PointerReleased += (_, e) =>
        {
            if (_dragRow != row) return;
            EndDrag();
            row.ReleasePointerCapture(e.Pointer);
        };
        row.PointerExited += (_, _) => { if (_dragRow == row && !_dragging) _dragRow = null; };
        row.PointerCaptureLost += (_, _) => { if (_dragRow == row) EndDrag(); };
    }

    private void BeginDrag(TrackRow row)
    {
        _dragRow = row;
        _dragging = true;
        _dragFrom = _dragTo = _rows.IndexOf(row);
        _dragY = 0;
        Wheel.Stop();
        Canvas.SetZIndex(row, 10);
        row.LiftCard(true);
        Scroller.ViewChanged += OnDragScroll;
        if (_dragTimer == null)
        {
            _dragTimer = DispatcherQueue.CreateTimer();
            _dragTimer.Interval = TimeSpan.FromMilliseconds(15);
            _dragTimer.Tick += (_, _) => EdgeScroll();
        }
        _dragTimer.Start();
    }

    private void OnDragScroll(object? sender, ScrollViewerViewChangedEventArgs e) => DragTo();

    /// <summary>위 · 아래 끝 가까이 있으면 가까울수록 빠르게 굴린다 (상단 바 · 재생 바에 가린 곳은 뺀다)</summary>
    private void EdgeScroll()
    {
        const double zone = 72;
        double top = TopInset + zone, bottom = Scroller.ActualHeight - Theme.BarHeight - Theme.FloatGap * 2 - zone;
        var over = _dragPointer < top ? _dragPointer - top : _dragPointer > bottom ? _dragPointer - bottom : 0;
        if (over == 0) return;
        var to = Math.Clamp(Scroller.VerticalOffset + Math.Clamp(over / zone, -1, 1) * 16, 0, Scroller.ScrollableHeight);
        if (Math.Abs(to - Scroller.VerticalOffset) >= 0.5) Scroller.ChangeView(null, to, null, true);
    }

    private void DragTo()
    {
        if (!_dragging || _dragRow is not { } row) return;
        Drag(row, _dragPointer - _dragStart + Scroller.VerticalOffset - _dragOffset);
    }

    private void Drag(TrackRow row, double dy)
    {
        // 목록 위 · 아래 끝 밖으로는 반 칸까지만
        dy = _dragY = Math.Clamp(dy, -(_dragFrom + 0.5) * RowStep, (_rows.Count - 1 - _dragFrom + 0.5) * RowStep);
        Anim.SetTranslation(row, new Vector3(0, (float)dy, 0));
        var to = Math.Clamp(_dragFrom + (int)Math.Round(dy / RowStep), 0, _rows.Count - 1);
        if (to == _dragTo) return;
        var old = _dragTo;
        _dragTo = to;
        for (var i = Math.Min(old, to); i <= Math.Max(old, to); i++)
        {
            if (i == _dragFrom) continue;
            var shift = i > _dragFrom && i <= to ? -RowStep : i < _dragFrom && i >= to ? RowStep : 0;
            Anim.TranslateTo(_rows[i], new Vector3(0, (float)shift, 0), 240);
        }
    }

    private void EndDrag()
    {
        var row = _dragRow;
        _dragRow = null;
        if (!_dragging || row == null) return;
        _dragging = false;
        _dragTimer?.Stop();
        Scroller.ViewChanged -= OnDragScroll;
        for (var i = Math.Min(_dragFrom, _dragTo); i <= Math.Max(_dragFrom, _dragTo); i++)
            if (i != _dragFrom) Anim.SetTranslation(_rows[i], Vector3.Zero);
        if (_dragTo != _dragFrom && _trackList is { } list)
        {
            // 접히는 중인 줄이 섞여 있을 수 있어 자리는 그 자리에 있던 줄로 찾는다. Move 는 줄을 뗐다 붙이지 않는다
            var at = list.Children.IndexOf(_rows[_dragTo]);
            _rows.RemoveAt(_dragFrom);
            _rows.Insert(_dragTo, row);
            list.Children.Move((uint)list.Children.IndexOf(row), (uint)at);
            Edited();
        }
        // 지금 보이는 자리에서 새 자리로 미끄러져 내려앉는다
        Anim.SetTranslation(row, new Vector3(0, (float)(_dragY - (_dragTo - _dragFrom) * RowStep), 0));
        Anim.TranslateTo(row, Vector3.Zero, 260);
        row.LiftCard(false);
        Canvas.SetZIndex(row, 0);
    }
}
