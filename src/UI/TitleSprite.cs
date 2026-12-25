using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>
/// 앨범아트와 함께 화면 사이를 옮겨 가는 이름 한 줄. 카드 글자와 큰 제목 두 장을 겹쳐 같은 자리 · 같은 크기로 움직이며 바꿔 끼운다
/// (굵기 · 정렬 · 줄바꿈이 서로 달라 한 장으로는 양 끝이 다 맞지 않는다). 움직임은 컴포지션에서만 한다
/// </summary>
internal sealed class TitleSprite(Canvas layer)
{
    /// <summary>글자 모양과 놓인 자리 (Center 는 글자 폭의 가운데, Top 은 윗변 — 층 기준)</summary>
    internal sealed record Label(string Text, double Size, Windows.UI.Text.FontWeight Weight, TextAlignment Align, TextWrapping Wrap, int MaxLines, double Width, double Ink, double Center, double Top)
    {
        internal ArtSprite.Pose Pose => new(new Rect(Center, Top, Size, 1), 0);
    }

    private readonly List<TextBlock> _shown = new();
    internal bool Flying => _shown.Count > 0;

    /// <summary>화면에 놓인 글자를 잰다. 아직 안 놓였거나 비어 있으면 null</summary>
    internal Label? Of(TextBlock? t)
    {
        if (t is not { ActualWidth: > 0 } || t.Text.Length == 0 || t.XamlRoot != layer.XamlRoot) return null;
        var at = t.TransformToVisual(layer).TransformBounds(new Rect(0, 0, t.ActualWidth, t.ActualHeight));
        // 딱 맞는 폭으로 다시 놓으면 반올림 때문에 마지막 낱말이 넘어갈 수 있다
        var label = new Label(t.Text, t.FontSize, t.FontWeight, t.TextAlignment, t.TextWrapping, t.MaxLines, Math.Ceiling(t.ActualWidth) + 1, 0, 0, at.Y);
        var copy = Copy(label);
        copy.Measure(new Size(label.Width, double.PositiveInfinity));
        var ink = Math.Min(copy.DesiredSize.Width, t.ActualWidth);
        return label with { Ink = ink, Center = t.TextAlignment == TextAlignment.Center ? at.X + at.Width / 2 : at.X + ink / 2 };
    }

    private static TextBlock Copy(Label l) => new()
    {
        Text = l.Text, FontFamily = Theme.Font, FontSize = l.Size, FontWeight = l.Weight, Foreground = Theme.B(Theme.OnSurface),
        TextAlignment = l.Align, TextWrapping = l.Wrap, MaxLines = l.MaxLines, TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = false,
    };

    internal void Fly(Label from, Label to, int ms)
    {
        Remove();
        ms = Anim.D(ms);
        // 큰 글자는 줄여도 또렷하지만 작은 글자는 키우면 흐리다 → 커질 때는 일찍, 작아질 때는 거의 다 와서 바꾼다
        var swap = to.Size >= from.Size ? 0.06f : 0.34f;
        Add(from, from, to, ms, (0, 1), (swap + 0.10f, 1), (swap + 0.24f, 0));
        Add(to, from, to, ms, (0, 0), (swap, 0), (swap + 0.14f, 1));
    }

    private void Add(Label mine, Label from, Label to, int ms, params (float At, float Opacity)[] fade)
    {
        var t = Copy(mine);
        t.Width = mine.Width;
        var pivot = mine.Align == TextAlignment.Center ? mine.Width / 2 : mine.Ink / 2;
        Canvas.SetLeft(t, mine.Center - pivot);
        Canvas.SetTop(t, mine.Top);
        ElementCompositionPreview.SetIsTranslationEnabled(t, true);
        var v = Anim.V(t);
        var c = v.Compositor;
        v.CenterPoint = new Vector3((float)pivot, 0, 0);
        var move = c.CreateVector3KeyFrameAnimation();
        var scale = c.CreateVector3KeyFrameAnimation();
        var linear = c.CreateLinearEasingFunction();
        (Vector3 Move, Vector3 Scale) At(double k)
        {
            var p = ArtSprite.Along(from.Pose, to.Pose, k, ms).At;
            var s = (float)(p.Width / mine.Size);
            return (new Vector3((float)(p.X - mine.Center), (float)(p.Y - mine.Top), 0), new Vector3(s, s, 1));
        }
        const int steps = 60;
        for (var i = 0; i <= steps; i++)
        {
            var at = At(i / (double)steps);
            move.InsertKeyFrame(i / (float)steps, at.Move, linear);
            scale.InsertKeyFrame(i / (float)steps, at.Scale, linear);
        }
        var opacity = c.CreateScalarKeyFrameAnimation();
        foreach (var (at, value) in fade) opacity.InsertKeyFrame(at, value, linear);
        move.Duration = scale.Duration = opacity.Duration = TimeSpan.FromMilliseconds(ms);
        var start = At(0);
        v.Properties.InsertVector3("Translation", start.Move);
        v.Scale = start.Scale;
        v.Opacity = fade[0].Opacity;
        _shown.Add(t);
        layer.Children.Add(t);
        v.StartAnimation("Translation", move);
        v.StartAnimation("Scale", scale);
        v.StartAnimation("Opacity", opacity);
    }

    internal async void Remove(int fadeMs = 0)
    {
        if (_shown.Count == 0) return;
        var old = _shown.ToArray();
        _shown.Clear();
        if (fadeMs > 0 && Anim.Enabled)
        {
            foreach (var t in old) Anim.PopupFade(Anim.V(t), 0, fadeMs);
            await Task.Delay(fadeMs + 20);
        }
        foreach (var t in old) layer.Children.Remove(t);
    }
}
