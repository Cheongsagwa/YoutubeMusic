using Microsoft.Graphics.Canvas.Text;
using OneMusic.Core;

namespace OneMusic.UI;

public sealed partial class LyricsView
{
    /// <summary>가사 아래 가운데에 놓는 알약 버튼 (현재 가사로 · 번역). 좌우 여백은 내용에 준다 — 버튼에 주면 마우스를 올렸을 때 밝아지는 자리까지 줄어든다</summary>
    private static IconButton Pill() => new(40)
    {
        Width = double.NaN,
        Visibility = Visibility.Collapsed,
    };

    private static readonly Thickness PillInset = new(16, 0, 16, 0);
    private readonly IconButton _translate = Pill();
    private readonly Border _translateWhite = new() { IsHitTestVisible = false };
    private readonly TextBlock _translateText = Theme.Text("번역", 14, FontWeights.SemiBold, Colors.White);
    private readonly ProgressRing _translateBusy = new() { Width = 20, Height = 20, MinWidth = 20, MinHeight = 20, Foreground = Theme.B(Colors.White) };
    // 겹친 두 칸에 A · 文 (선 아이콘이라 어떤 배율에서도 깨지지 않는다)
    private const string TranslatePath =
        "M14.5 9.5V5A2.5 2.5 0 0 0 12 2.5H5A2.5 2.5 0 0 0 2.5 5V12A2.5 2.5 0 0 0 5 14.5H9.5 " +
        "M12 9.5H19A2.5 2.5 0 0 1 21.5 12V19A2.5 2.5 0 0 1 19 21.5H12A2.5 2.5 0 0 1 9.5 19V12A2.5 2.5 0 0 1 12 9.5Z " +
        "M5.6 11.6L8 5.6L9.6 9.5 M6.5 9.5H9.5 " +
        "M15.5 11.8V13.4 M12.6 13.4H18.4 M17.3 13.4C16.9 15.9 15.4 17.8 12.9 18.9 M13.7 15.2L17.9 18.9";
    private readonly FrameworkElement _translateIcon = Theme.Icon(TranslatePath, 24, Colors.White, stroke: true, strokeWidth: 1.4);
    private readonly FrameworkElement _translatedIcon = Theme.Icon(TranslatePath, 24, Colors.Black, stroke: true, strokeWidth: 1.4);
    private List<LyricLine>? _original, _korean;
    private bool _translated, _consented;
    private CancellationTokenSource? _translation;

    private void BuildTranslateButton()
    {
        var mark = new Grid { Width = 24, Height = 24 };
        mark.Children.Add(_translateIcon);
        mark.Children.Add(_translatedIcon);
        mark.Children.Add(_translateBusy);
        _translateText.VerticalAlignment = VerticalAlignment.Center;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = PillInset, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(mark);
        row.Children.Add(_translateText);
        _translate.Content = row;
        _translate.Background = SmoothShape.Glass(_translate, 0.16, 24);
        _translateWhite.Background = SmoothShape.Paint(_translateWhite, Colors.White);
        _translate.Children.Insert(0, _translateWhite);
        foreach (var el in new FrameworkElement[] { _translateWhite, _translatedIcon, _translateBusy }) Anim.V(el).Opacity = 0;
    }

    private void ResetTranslation(List<LyricLine>? lines)
    {
        if (ReferenceEquals(lines, _original)) return;
        CancelTranslation();
        _original = lines;
        _korean = null;
        _translated = false;
        bool show = lines != null && LyricsTranslation.CanTranslate(lines);
        _translate.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        UpdateTranslateButton();
        if (_active) Anim.Appear(_translate, 0, 7);
    }

    private void CancelTranslation()
    {
        var pending = _translation;
        _translation = null;
        pending?.Cancel();
        if (pending != null) UpdateTranslateButton();
    }

    private void UpdateTranslateButton()
    {
        bool busy = _translation != null;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_translate,
            busy ? "번역 취소" : _translated ? "가사 원문 보기" : "한국어로 번역");
        var text = busy ? "번역 중" : _translated ? "번역됨" : "번역";
        var from = _translate.ActualWidth;
        var move = Anim.Enabled && _active && _translate.IsLoaded && _translate.Visibility == Visibility.Visible && from > 0 && text != _translateText.Text;
        void Show(UIElement el, bool on)
        {
            if (move) { Anim.Opacity(el, on ? 1 : 0, 320); return; }
            var v = Anim.V(el);
            v.StopAnimation("Opacity");
            v.Opacity = on ? 1 : 0;
        }
        Show(_translateWhite, _translated);
        Show(_translateIcon, !busy && !_translated);
        Show(_translatedIcon, !busy && _translated);
        Show(_translateBusy, busy);
        _translateBusy.IsActive = busy;
        _translateText.Foreground = Theme.B(_translated ? Colors.Black : Colors.White);
        _translateText.Text = text;
        Tween.Stop(_translate);
        _translate.Width = double.NaN;
        if (!move) return;
        Anim.Appear(_translateText, 0, 0);
        // 글자 길이가 달라지는 만큼 폭도 이어서 — 옆 버튼까지 툭 밀리지 않게
        _translate.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var to = _translate.DesiredSize.Width;
        if (to <= 0 || Math.Abs(to - from) < 1) return;
        _translate.Width = from;
        Tween.Run(_translate, 320, Tween.Out, k => _translate.Width = k >= 1 ? double.NaN : from + (to - from) * k);
    }

    private async void ToggleTranslation()
    {
        if (_translation != null) { CancelTranslation(); return; }
        if (_original is not { } source) return;
        if (_korean == null)
        {
            using var pending = new CancellationTokenSource();
            _translation = pending;
            try
            {
                if (!_consented)
                {
                    var prompt = Theme.Text("번역할 가사 텍스트만 Google 번역으로 전송. 앱을 끌 때까지 다시 묻지 않음",
                        15, FontWeights.Normal, Theme.OnSurface, 6);
                    if (!await OneDialog.Show("한국어로 번역", prompt, "번역") || pending.IsCancellationRequested) return;
                    _consented = true;
                }
                UpdateTranslateButton();
                var result = await LyricsTranslation.TranslateAsync(source, pending.Token);
                if (pending.IsCancellationRequested || _original != source) return;
                _korean = result;
            }
            catch (Exception ex)
            {
                if (!pending.IsCancellationRequested)
                {
                    Log.Warn($"가사 번역 실패 ({ex.GetType().Name} {(ex as HttpRequestException)?.StatusCode})");
                    Toast.Show("가사 번역 실패");
                }
                return;
            }
            finally
            {
                if (_translation == pending)
                {
                    _translation = null;
                    if (_korean == null) UpdateTranslateButton();
                }
            }
        }
        _translated = !_translated;
        UpdateTranslateButton();
        _hover = -1;
        Wake();
        _canvas.Invalidate();
    }

    /// <summary>번역을 켜고 끌 때 사라지는 쪽 배치 — 움직임이 끝날 때까지만 들고 있는다</summary>
    private sealed record Ghost(CanvasTextLayout On, CanvasTextLayout? Off, CanvasTextLayout? Sub, float SubY, float Height, float Size)
    {
        internal float TextHeight { get; } = (float)On.LayoutBounds.Height;
        /// <summary>줄바꿈이 달라져 글자를 이어서 키우고 줄일 수 없는 줄</summary>
        internal bool Reflow { get; set; }
    }

    private Ghost[] _ghosts = [];
    // 움직이는 도중에 다시 눌러도 보이던 크기 · 진하기에서 이어 간다
    private float _sizeFrom = FontSize, _subFrom;

    private float MorphMs() => (_last == 0 ? Anim.Now : _last) - _shiftAt;
    private float MorphProgress() => (float)Tween.Bezier(0.3, 0, 0.1, 1, Math.Clamp(MorphMs() / (double)ShiftMs, 0, 1));
    private static float Smooth(float t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>지금 보이는 원문 글자 크기</summary>
    private float VisualSize()
    {
        float to = _layoutSplit ? SplitSize : FontSize;
        return _ghosts.Length == 0 ? to : _sizeFrom + (to - _sizeFrom) * MorphProgress();
    }

    /// <summary>번역이 보이는 정도 — 켤 때는 자리가 벌어지기 시작한 뒤 떠오르고, 끌 때는 자리가 좁아지기 전에 사라진다</summary>
    private float SubShown()
    {
        if (_ghosts.Length == 0) return _layoutSplit ? 1 : 0;
        return _layoutSplit
            ? _subFrom + (1 - _subFrom) * Smooth((MorphMs() - 130) / 330)
            : _subFrom * (1 - Smooth(MorphMs() / 190));
    }

    private Ghost[] TakeGhosts()
    {
        float size = VisualSize(), shown = SubShown(), moved = MorphProgress();
        var ghosts = _text.Select((t, i) => new Ghost(t.On, t.Off, t.Sub, t.SubY,
            _ghosts.Length == 0 ? _layout[i].Height : _ghosts[i].Height + (_layout[i].Height - _ghosts[i].Height) * moved,
            _layoutSplit ? SplitSize : FontSize)).ToArray();
        _sizeFrom = size;
        _subFrom = shown;
        _text.Clear();
        return ghosts;
    }

    private void MarkReflow()
    {
        for (var i = 0; i < _ghosts.Length; i++)
            _ghosts[i].Reflow = !_ghosts[i].On.LineMetrics.Select(m => m.CharacterCount)
                .SequenceEqual(_text[i].On.LineMetrics.Select(m => m.CharacterCount));
    }

    private void DropGhosts()
    {
        foreach (var g in _ghosts)
        {
            g.On.Dispose();
            g.Off?.Dispose();
            g.Sub?.Dispose();
        }
        _ghosts = [];
    }

    // Preserve the same line on screen when translation changes wrapping above it.
    private void RestoreAnchor(int index, float previousCenter)
    {
        if (index < 0 || index >= _layout.Count) return;
        var row = _layout[index];
        float shift = row.Top + row.Height / 2 - previousCenter;
        if (_manual || !LyricsState.Instance.Synced)
        {
            _userOffset += shift;
            _wheel += shift;
        }
        else
        {
            _lineScroll += shift;
            _tweenFrom += shift;
            _tweenTo += shift;
        }
        _scroll += shift;
    }
}
