using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace OneMusicSetup;

/// <summary>
/// 앱 안 업데이트 중 — 앱이 꺼져 있는 동안 뜨는 작은 창. 포커스를 가져오지 않고, 전체 화면 앱(게임)을 쓰는 중이면 아예 띄우지 않는다.
/// 바탕이 흐리게 비친다 (SetWindowCompositionAttribute — 비활성 창에서도 흐림이 남는다). 안 되면 단색
/// </summary>
internal sealed class UpdateWindow : Window, IProgress<double>
{
    private static readonly Color Tint = Color.FromRgb(40, 40, 44);
    private readonly ScaleTransform _fill = new(0, 1);
    private readonly TextBlock _percent;
    private double _shown;

    internal UpdateWindow(string version)
    {
        Title = "YouTube Music 업데이트";
        Width = 320;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowActivated = false;
        Focusable = false;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)Application.Current.Resources["Font"];
        Background = new SolidColorBrush(Tint);

        var secondary = (Brush)Application.Current.Resources["Secondary"];
        _percent = new TextBlock { Text = "0%", FontSize = 13, Foreground = secondary, VerticalAlignment = VerticalAlignment.Bottom };
        DockPanel.SetDock(_percent, Dock.Right);
        var line = new DockPanel { LastChildFill = false };
        line.Children.Add(_percent);
        line.Children.Add(new TextBlock { Text = $"{version} 설치 중", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
        var fill = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(3), RenderTransform = _fill };
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)), Child = fill, Margin = new Thickness(0, 9, 0, 0), ClipToBounds = true };
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), Children = { line, track } };
        var icon = new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/app.png")), Width = 44, Height = 44 };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        DockPanel.SetDock(icon, Dock.Left);
        Content = new DockPanel { Margin = new Thickness(16, 16, 18, 16), Children = { icon, right } };
        SourceInitialized += (_, _) => Blur();
    }

    public void Report(double value) => Dispatcher.BeginInvoke(() =>
    {
        value = Math.Clamp(value, 0, 1);
        if (value < _shown) return;
        _shown = value;
        _percent.Text = $"{Math.Floor(value * 100):0}%";
        _fill.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(value, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    });

    private void Blur()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            // 클릭해도 포커스를 가져가지 않는다
            SetWindowLongPtr(hwnd, -20, GetWindowLongPtr(hwnd, -20) | 0x08000000);
            var round = 2;
            DwmSetWindowAttribute(hwnd, 33, ref round, 4);
            // ABGR — 앱의 유리와 같은 짙은 회색을 반쯤
            var accent = new Accent { State = 4, Color = 0xB42C2828 };
            var size = Marshal.SizeOf<Accent>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new CompositionData { Attribute = 19, Data = ptr, Size = size };
                if (SetWindowCompositionAttribute(hwnd, ref data) == 0) return;
            }
            finally { Marshal.FreeHGlobal(ptr); }
            // 창 안쪽까지 유리로 넓혀야 투명한 자리에 흐림이 비친다
            var all = new Edges { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref all);
            HwndSource.FromHwnd(hwnd)!.CompositionTarget.BackgroundColor = Colors.Transparent;
            Background = Brushes.Transparent;
        }
        catch (Exception e) { App.Log($"흐림 효과 없음: {e.Message}"); }
    }

    /// <summary>맨 앞 창이 제목 줄 없이 모니터를 꽉 채웠나 (게임 · 전체 화면 영상)</summary>
    internal static bool FullScreenApp()
    {
        var front = GetForegroundWindow();
        if (front == 0 || front == GetShellWindow() || (GetWindowLongPtr(front, -16) & 0x00C00000) == 0x00C00000) return false;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetWindowRect(front, out var r) && GetMonitorInfo(MonitorFromWindow(front, 2), ref info)
            && r.Left <= info.Monitor.Left && r.Top <= info.Monitor.Top && r.Right >= info.Monitor.Right && r.Bottom >= info.Monitor.Bottom;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Accent { public int State, Flags; public uint Color; public int Animation; }
    [StructLayout(LayoutKind.Sequential)] private struct CompositionData { public int Attribute; public nint Data; public int Size; }
    [StructLayout(LayoutKind.Sequential)] private struct Area { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Area Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] private static extern int SetWindowCompositionAttribute(nint hwnd, ref CompositionData data);
    [StructLayout(LayoutKind.Sequential)] private struct Edges { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref Edges edges);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Area rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, int flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
