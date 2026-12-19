namespace OneMusic.UI;

/// <summary>얇은 One UI 슬라이더 (볼륨용) — 트랙 + 작은 흰 손잡이</summary>
public sealed class MiniSlider : Grid
{
    private readonly XRect _track = new() { Height = 4, RadiusX = 2, RadiusY = 2, Fill = Theme.B(Color.FromArgb(56, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center };
    private readonly XRect _fill = new() { Height = 4, RadiusX = 2, RadiusY = 2, Fill = Theme.B(Colors.White), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _knob = SmoothShape.Disc(12, Colors.White);
    private double _value;
    private bool _drag;
    public event Action<double>? ValueChanged;

    public MiniSlider()
    {
        Height = 28;
        Background = new SolidColorBrush(Colors.Transparent);
        Children.Add(_track);
        Children.Add(_fill);
        _knob.HorizontalAlignment = HorizontalAlignment.Left;
        _knob.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(_knob);
        SizeChanged += (_, _) => Layout();
        PointerPressed += (_, e) =>
        {
            if (!CapturePointer(e.Pointer)) return;
            _drag = true;
            if (Anim.Enabled) Anim.Scale(_knob, 1.16f);
            Set(e.GetCurrentPoint(this).Position.X);
        };
        PointerMoved += (_, e) => { if (_drag) Set(e.GetCurrentPoint(this).Position.X); };
        PointerCaptureLost += (_, _) => EndDrag();
        PointerCanceled += (_, _) => EndDrag();
        PointerReleased += (_, e) => { EndDrag(); ReleasePointerCapture(e.Pointer); };
        Tapped += (_, e) => e.Handled = true;
    }

    public event Action? DragEnded;
    private void EndDrag()
    {
        if (!_drag) return;
        _drag = false;
        if (Anim.Enabled) Anim.Scale(_knob, 1);
        DragEnded?.Invoke();
    }

    public bool Dragging => _drag;

    public double Value
    {
        get => _value;
        set
        {
            if (_value == value) return;
            _value = Math.Clamp(value, 0, 1);
            Layout();
        }
    }

    private void Set(double x)
    {
        var w = ActualWidth - 12;
        if (w <= 0) return;
        Value = (x - 6) / w;
        ValueChanged?.Invoke(_value);
    }

    private void Layout()
    {
        var w = Math.Max(0, ActualWidth - 12);
        _track.Margin = new Thickness(6, 0, 6, 0);
        _fill.Margin = new Thickness(6, 0, 0, 0);
        _fill.Width = w * _value;
        _knob.Margin = new Thickness(w * _value, 0, 0, 0);
    }
}
