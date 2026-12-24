using OneMusic.Core;

namespace OneMusic.UI;

public sealed partial class LyricsView
{
    private readonly IconButton _translate = new(44)
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 4, 0),
        CornerRadius = new CornerRadius(22),
        Visibility = Visibility.Collapsed
    };
    private readonly Brush _translateGlass = Theme.GlassLight(0.16, 24);
    private readonly BitmapIcon _translateIcon = new()
    {
        UriSource = new Uri(IOPath.Combine(AppContext.BaseDirectory, "Assets", "translate.png")),
        ShowAsMonochrome = true,
        Width = 24, Height = 24,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    private List<LyricLine>? _original, _korean;
    private bool _translated, _consented;
    private CancellationTokenSource? _translation;
    private List<LyricLine>? DisplayLines => _translated ? _korean : LyricsState.Instance.Lines;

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
        _translate.Background = _translated ? Theme.B(Colors.White) : _translateGlass;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_translate,
            busy ? "번역 취소" : _translated ? "가사 원문 보기" : "한국어로 번역");
        if (busy)
            _translate.Content = new ProgressRing { Width = 20, Height = 20, IsActive = true, Foreground = Theme.B(Colors.White) };
        else
        {
            _translateIcon.Foreground = Theme.B(_translated ? Colors.Black : Colors.White);
            if (_translate.Content != _translateIcon) _translate.Content = _translateIcon;
        }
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
                    var prompt = Theme.Text("번역을 누른 곡의 가사 텍스트가 Google 번역으로 전송돼요. 앱을 종료할 때까지 다시 묻지 않아요.",
                        15, FontWeights.Normal, Theme.OnSurface, 6);
                    if (!await OneDialog.Show("한국어로 번역할까요?", prompt, "번역") || pending.IsCancellationRequested) return;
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
                    Log.Warn($"가사 번역 실패 ({ex.GetType().Name})");
                    Toast.Show("가사를 번역하지 못했어요. 잠시 후 다시 시도해 주세요.");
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
