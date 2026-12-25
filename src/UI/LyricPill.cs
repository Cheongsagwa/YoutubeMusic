using Microsoft.UI.Xaml.Media.Animation;

namespace OneMusic.UI;

/// <summary>
/// 재생 바의 가사 한 줄. 폭이 늘고 줄면 옆 칸들도 레이아웃을 따라 비켜 간다 — 앞 여백까지 이 폭에 들어 있어 여닫을 때 튀지 않는다
/// </summary>
internal sealed partial class LyricPill : Grid
{
    internal const double Gap = 12;
    private const double Side = 16;
    private const int Ms = 460;
    private readonly Border _pill = new() { Height = 36, CornerRadius = new CornerRadius(18), Background = Theme.B(Theme.Chip), Margin = new Thickness(Gap, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Marquee _text = new(14, FontWeights.Bold, Theme.OnSurface) { Margin = new Thickness(Side, 0, Side, 0), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
    private Storyboard? _running;
    /// <summary>다 열렸을 때의 가사 칸 폭 (0 = 닫힘)</summary>
    internal double Target { get; private set; }

    internal LyricPill()
    {
        Width = 0;
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Center;
        _pill.Child = _text;
        Children.Add(_pill);
        Anim.V(_pill).Opacity = 0;
        Anim.FadeBg(_pill);
        Anim.Pressable(_pill);
        _pill.PointerEntered += (_, _) => _pill.Background = Theme.B(Theme.ChipHover);
        _pill.PointerExited += (_, _) => _pill.Background = Theme.B(Theme.Chip);
    }

    internal void SetActive(bool active) => _text.SetActive(active);

    internal void Say(string line)
    {
        _text.Text = line;
        Anim.Appear(_text, 0, 8);
    }

    internal void Show(double width, bool animate)
    {
        if (Math.Abs(width - Target) < 0.5) return;
        bool open = width > 0, turned = open != Target > 0;
        Target = width;
        IsHitTestVisible = open;
        // 글자 폭은 처음부터 다 열린 폭 — 칸이 움직이는 동안 매 프레임 다시 재지 않는다. 닫힐 때는 있던 폭 그대로 잘려 나간다
        if (open) _text.Width = Math.Max(0, width - Side * 2);
        var to = open ? width + Gap : 0;
        // ⚠️ Stop 은 폭을 애니메이션 전 값으로 되돌린다 — 지금 보이는 폭을 먼저 옮겨 적지 않으면 닫힘이 그 자리에서 끝난다
        var now = Width;
        _running?.Stop();
        _running = null;
        animate &= Anim.Enabled;
        if (!animate) Width = to;
        else
        {
            Width = now;
            var a = new DoubleAnimationUsingKeyFrames { EnableDependentAnimation = true };
            a.KeyFrames.Add(new SplineDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(Ms)), Value = to,
                KeySpline = new KeySpline { ControlPoint1 = new Point(0.32, 0.72), ControlPoint2 = new Point(0, 1) },
            });
            Storyboard.SetTarget(a, this);
            Storyboard.SetTargetProperty(a, "Width");
            var sb = _running = new Storyboard { Children = { a } };
            sb.Completed += (_, _) =>
            {
                if (_running != sb) return;
                Width = to;
                sb.Stop();
                _running = null;
            };
            sb.Begin();
        }
        if (!turned) return;
        if (!animate) { Anim.V(_pill).StopAnimation("Opacity"); Anim.V(_pill).Opacity = open ? 1 : 0; }
        else
        {
            Anim.PopupFade(Anim.V(_pill), open ? 1 : 0, open ? 260 : 320);
            // 글자가 칸보다 먼저 사라져 잘리는 모습이 보이지 않는다 (열릴 때는 Say 가 띄운다)
            if (!open) Anim.PopupFade(Anim.V(_text), 0, 140);
        }
    }

    internal Storyboard? Running => _running;
}
