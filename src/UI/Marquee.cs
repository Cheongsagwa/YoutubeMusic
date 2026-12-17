using Windows.UI.Text;

namespace OneMusic.UI;

/// <summary>재생 바 글자는 일반 목록과 같은 XAML TextBlock으로 그리고, 넘칠 때만 이동한다.</summary>
public sealed class Marquee : Grid
{
    private const double Speed = 38, Edge = 22;
    private const double HoldStart = 2200, HoldEnd = 1400, Fade = 280;
    private readonly TextBlock _label;
    private readonly TranslateTransform _move = new();
    private readonly RectangleGeometry _clip = new();
    private readonly LinearGradientBrush _fade = new() { StartPoint = new(0, 0), EndPoint = new(1, 0) };
    private readonly GradientStop _left = new(), _leftSolid = new(), _rightSolid = new(), _right = new();
    private readonly Color _color;
    private readonly Color _clear;
    private long _start, _lastFrame;
    private bool _running;

    public Marquee(double size, FontWeight weight, Color color)
    {
        _color = color;
        _clear = Color.FromArgb(0, color.R, color.G, color.B);
        _label = Theme.Text("가A", size, weight, color);
        _label.TextTrimming = TextTrimming.None;
        _label.RenderTransform = _move;
        _label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Height = Math.Ceiling(_label.DesiredSize.Height);
        _label.Text = "";
        _leftSolid.Color = _rightSolid.Color = color;
        foreach (var stop in new[] { _left, _leftSolid, _rightSolid, _right })
            _fade.GradientStops.Add(stop);

        // Canvas는 폭을 제한하지 않아 긴 제목도 생략되지 않는다. 클립은 표시 영역에만 둔다.
        var viewport = new Canvas { Clip = _clip };
        viewport.Children.Add(_label);
        Children.Add(viewport);
        Background = new SolidColorBrush(Colors.Transparent);
        _label.SizeChanged += (_, _) => Restart();
        SizeChanged += (_, _) => Restart();
        Loaded += (_, _) => Restart();
        Unloaded += (_, _) => Stop();
    }

    public string Text
    {
        get => _label.Text;
        set
        {
            value ??= "";
            if (_label.Text == value) return;
            _label.Text = value;
            Restart();
        }
    }

    private double Over => _label.ActualWidth - ActualWidth;

    private void Restart()
    {
        Stop();
        _clip.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
        _move.X = 0;
        _label.Opacity = 1;
        if (!IsLoaded || ActualWidth <= 0 || Over <= 1 || Text.Length == 0)
        {
            _label.Foreground = Theme.B(_color);
            return;
        }
        _start = Environment.TickCount64;
        _running = true;
        _label.Foreground = _fade;
        Draw(0, 1);
        RenderLoop.Rendering += OnFrame;
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        RenderLoop.Rendering -= OnFrame;
    }

    private void Draw(double x, double alpha)
    {
        var width = _label.ActualWidth;
        if (width <= 0) return;
        var dpi = XamlRoot?.RasterizationScale ?? 1;
        x = Math.Clamp(Math.Round(x * dpi) / dpi, 0, Math.Max(0, Over));
        _move.X = -x;
        _label.Opacity = alpha;
        double edge = Math.Min(Edge, ActualWidth * 0.45);
        _left.Color = x > 0 ? _clear : _color;
        _right.Color = Over - x > 0.01 ? _clear : _color;
        _left.Offset = x / width;
        _leftSolid.Offset = (x + edge * Math.Clamp(x / 8, 0, 1)) / width;
        _rightSolid.Offset = (x + ActualWidth - edge * Math.Clamp((Over - x) / 8, 0, 1)) / width;
        _right.Offset = Math.Min(1, (x + ActualWidth) / width);
    }

    private void OnFrame(object? sender, object args)
    {
        var now = Environment.TickCount64;
        if (!_running || now - _lastFrame < 15) return;
        _lastFrame = now;
        double over = Over;
        if (over <= 1 || ActualWidth <= 0) { Restart(); return; }
        var move = Math.Max(900, over / Speed * 1000);
        var end = HoldStart + move + HoldEnd;
        var t = (now - _start) % (end + Fade * 2);
        if (t < HoldStart) Draw(0, 1);
        else if (t < HoldStart + move) Draw(over * Tween.Bezier(0.45, 0, 0.55, 1, (t - HoldStart) / move), 1);
        else if (t < end) Draw(over, 1);
        else if (t < end + Fade) Draw(over, 1 - (t - end) / Fade);
        else Draw(0, (t - end - Fade) / Fade);
    }
}
