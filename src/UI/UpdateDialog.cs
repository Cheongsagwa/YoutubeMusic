using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>
/// 업데이트 창 — 확인 중 → 최신 버전 / 신규 버전 → 받는 중 → (앱이 꺼지고 설치 프로그램의 작은 창) 이 한 창 안에서 이어진다.
/// 프로필 메뉴의 '업데이트 확인' 으로 열고, 새 버전을 찾으면 저절로도 뜬다. 앱 안 대화상자라 다른 창(게임 등)의 포커스를 뺏지 않는다.
/// 창이 비활성 · 미니 플레이어 · 다른 대화상자 중이면 미뤘다가 창을 다시 쓸 때 띄운다
/// </summary>
public static class UpdateDialog
{
    private const double CardWidth = 440;
    private static Updater.Release? _pending;
    private static readonly HashSet<string> _later = new(); // 이번 실행에서 업데이트하지 않고 닫은 버전
    private static MorphBox? _stage;
    private static CancellationTokenSource? _download;

    public static void Attach(MainWindow w)
    {
        Updater.Found += r => w.DispatcherQueue.TryEnqueue(() => { _pending = r; TryOffer(w); });
        w.Activated += (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated) TryOffer(w); };
        if (Updater.JustUpdated) w.DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(1500);
            Toast.Show($"{Updater.Current} 업데이트 완료");
        });
    }

    private static void TryOffer(MainWindow w)
    {
        if (_pending is not { } r || _later.Contains(r.Version)) return;
        // 미뤄 둔 사이에 채널을 바꿨으면 예전 채널의 것은 버린다
        if (r != Updater.Available) { _pending = null; return; }
        if (!w.IsActiveWindow || w.IsMini || OneDialog.IsOpen) return;
        _pending = null;
        Open(r);
    }

    /// <param name="found">이미 찾은 새 버전 — 없으면 열면서 바로 확인한다</param>
    public static async void Open(Updater.Release? found = null)
    {
        if (_stage != null) return;
        var stage = _stage = new MorphBox();
        var closed = OneDialog.Show("", stage, "", close: "", width: CardWidth);
        if (found != null) stage.Swap(Ready(stage, found)); else Check(stage);
        await closed;
        _stage = null;
        // X · Esc · 바깥 누르기 — 받는 중이었으면 멈춘다
        _download?.Cancel();
        if (Updater.Available is { } r) _later.Add(r.Version);
    }

    private static async void Check(MorphBox stage)
    {
        stage.Swap(Checking());
        FrameworkElement next;
        // 금방 끝나도 '확인 중' 이 번쩍이지 않게
        var hold = Task.Delay(600);
        try
        {
            var r = await Updater.CheckNow();
            next = r != null ? Ready(stage, r) : Latest(stage);
        }
        catch (Exception e)
        {
            Log.Info($"업데이트 확인 실패: {e.Message}");
            next = Failed("업데이트", "확인 실패", "인터넷 연결 확인 필요", () => Check(stage));
        }
        await hold;
        if (_stage == stage) stage.Swap(next);
    }

    /// <summary>받기 → 설치 프로그램 띄우기 → 앱 끄기 (설치 프로그램이 깔고 다시 켠다)</summary>
    private static async void Install(MorphBox stage, Updater.Release r)
    {
        if (!Updater.Installed) { Toast.Show("설치판 전용 기능"); return; }
        using var cts = new CancellationTokenSource();
        _download = cts;
        var (view, report, installing) = Downloading(r);
        stage.Swap(view);
        try
        {
            var setup = await Updater.Download(r, new Progress<long>(report), cts.Token);
            if (_stage != stage) return;
            installing();
            await Task.Delay(500);
            if (_stage != stage) return;
            if (Updater.Apply(setup)) { App.MainWin?.Close(); return; }
            stage.Swap(Failed("업데이트 실패", "설치 프로그램을 열지 못함", "잠시 후 다시 시도 필요", () => Install(stage, r)));
        }
        catch (Exception e)
        {
            if (cts.IsCancellationRequested) { Log.Info("업데이트 취소"); return; }
            Log.Warn($"업데이트 받기 실패: {e.Message}");
            var (what, why) = Reason(e);
            if (_stage == stage) stage.Swap(Failed("업데이트 실패", what, why, () => Install(stage, r)));
        }
        finally { if (_download == cts) _download = null; }
    }

    internal static (string What, string Why) Reason(Exception e) => e switch
    {
        InvalidDataException => ("설치 파일이 손상됨", "다시 받기 필요"),
        IOException { HResult: unchecked((int)0x80070070) } => ("저장 공간 부족", "디스크 공간 확보 필요"),
        UnauthorizedAccessException => ("설치 파일을 저장하지 못함", "폴더 권한 확인 필요"),
        _ => ("설치 파일을 받지 못함", "인터넷 연결 확인 필요"),
    };

    // ───── 화면 ─────

    internal static FrameworkElement Checking()
    {
        var ring = new ProgressRing { Width = 26, Height = 26, MinWidth = 26, MinHeight = 26, IsActive = true, Foreground = Theme.B(Colors.White) };
        return Page("업데이트", true, Center(ring, "확인 중", null));
    }

    internal static FrameworkElement Latest(MorphBox stage) =>
        Page("업데이트", true, Center(Theme.Icon(Icons.Check, 28, Colors.White, stroke: true, strokeWidth: 2), "최신 버전", Updater.Current),
            OneDialog.Button("다시 확인", false, () => Check(stage)));

    internal static FrameworkElement Ready(MorphBox stage, Updater.Release r)
    {
        var versions = new Grid { ColumnSpacing = 14 };
        versions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        versions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        versions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Side(string label, string version, int col)
        {
            var s = new StackPanel { Spacing = 2 };
            s.Children.Add(Theme.Text(label, 13, FontWeights.SemiBold, Theme.Secondary));
            s.Children.Add(Theme.Text(version, 18, FontWeights.Bold, Theme.OnSurface));
            Grid.SetColumn(s, col);
            versions.Children.Add(s);
        }
        Side("현재", Updater.Current, 0);
        Side("신규", r.Label, 2);
        var arrow = Theme.Icon(Icons.ArrowRight, 22, Theme.Secondary, stroke: true);
        arrow.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(arrow, 1);
        versions.Children.Add(arrow);
        var parts = new List<FrameworkElement> { Block(versions) };
        if (r.Notes.Length > 0)
        {
            var notes = new StackPanel { Spacing = 8 };
            notes.Children.Add(Theme.Text("변경 사항", 13, FontWeights.SemiBold, Theme.Secondary));
            var text = Theme.Text(r.Notes, 14, FontWeights.Normal, Theme.OnSurface, 0);
            text.TextWrapping = TextWrapping.Wrap;
            text.TextTrimming = TextTrimming.None;
            text.LineHeight = 22;
            notes.Children.Add(new ScrollViewer { Content = text, MaxHeight = Math.Clamp(OneDialog.Room - 330, 80, 260), VerticalScrollBarVisibility = ScrollBarVisibility.Hidden });
            parts.Add(Block(notes));
        }
        parts.Add(OneDialog.Button($"업데이트 · {r.Size / 1024d / 1024:0} MB", true, () => Install(stage, r)));
        return Page("업데이트", true, parts.ToArray());
    }

    /// <returns>화면, 받은 바이트 알리기, 설치 단계로 넘기기</returns>
    internal static (FrameworkElement View, Action<long> Report, Action Installing) Downloading(Updater.Release r)
    {
        var total = r.Size / 1024d / 1024;
        var percent = Theme.Text("0%", 32, FontWeights.Bold, Theme.OnSurface);
        var name = Theme.Text(r.Label, 14, FontWeights.SemiBold, Theme.Secondary);
        name.HorizontalAlignment = HorizontalAlignment.Right;
        name.VerticalAlignment = VerticalAlignment.Bottom;
        name.Margin = new Thickness(0, 0, 0, 6);
        var top = new Grid { Children = { percent, name } };
        // 채워진 만큼 가로로 늘인다 — 배율이라 받는 동안 배치를 다시 하지 않는다
        var grow = new ScaleTransform { ScaleX = 0 };
        var fill = new Border { Background = Theme.B(Colors.White), RenderTransform = grow };
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Theme.B(Color.FromArgb(46, 255, 255, 255)), Child = fill };
        var size = Theme.Text($"0 / {total:0} MB", 13, FontWeights.SemiBold, Theme.Secondary);
        var left = Theme.Text("", 13, FontWeights.SemiBold, Theme.Secondary);
        left.HorizontalAlignment = HorizontalAlignment.Right;
        var bar = new StackPanel { Spacing = 12, Children = { top, track, new Grid { Children = { size, left } } } };

        var steps = new Grid();
        var labels = new List<(StackPanel Box, FrameworkElement Icon)>();
        foreach (var (text, icon) in new[] { ("받기", Icons.Download), ("설치", Icons.Package), ("다시 시작", Icons.Refresh) })
        {
            steps.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var mark = Theme.Icon(icon, 20, Colors.White, stroke: true);
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            var label = Theme.Text(text, 13, FontWeights.SemiBold, Colors.White);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var box = new StackPanel { Spacing = 4, Children = { mark, label } };
            Grid.SetColumn(box, labels.Count);
            steps.Children.Add(box);
            labels.Add((box, mark));
        }
        void Step(int at) { for (var i = 0; i < labels.Count; i++) Anim.Opacity(labels[i].Box, i == at ? 1 : 0.45f, Anim.Fast); }
        Step(0);

        var cancel = OneDialog.Button("취소", false, OneDialog.Cancel);
        var began = Environment.TickCount64;
        long shown = 0;
        void Report(long got)
        {
            var part = Math.Clamp(got / (double)Math.Max(1, r.Size), 0, 1);
            grow.ScaleX = part;
            // 글자는 초에 열 번이면 충분하다
            var now = Environment.TickCount64;
            if (part < 1 && now - shown < 100) return;
            shown = now;
            percent.Text = $"{Math.Floor(part * 100):0}%";
            size.Text = $"{got / 1024d / 1024:0} / {total:0} MB";
            left.Text = part < 1 && now - began > 1000 ? Left((now - began) / 1000d * (1 - part) / Math.Max(part, 0.001)) : "";
        }
        void Installing()
        {
            Report(r.Size);
            Step(1);
            cancel.IsHitTestVisible = false;
            Anim.Opacity(cancel, 0.4f, Anim.Fast);
        }
        return (Page("업데이트 중", false, Block(bar), Block(steps), cancel), Report, Installing);
    }

    internal static string Left(double seconds) => seconds < 60 ? $"약 {Math.Max(1, Math.Ceiling(seconds)):0}초" : $"약 {Math.Ceiling(seconds / 60):0}분";

    internal static FrameworkElement Failed(string title, string what, string why, Action retry)
    {
        var row = new Grid { ColumnSpacing = 14 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mark = Theme.Icon(Icons.Info, 28, Colors.White, stroke: true);
        mark.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(mark);
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Theme.Text(what, 15, FontWeights.Bold, Theme.OnSurface, 2));
        text.Children.Add(Theme.Text(why, 13, FontWeights.SemiBold, Theme.Secondary, 2));
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var buttons = new Grid { ColumnSpacing = 10 };
        for (var i = 0; i < 2; i++) buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.Children.Add(OneDialog.Button("닫기", false, OneDialog.Cancel));
        var again = OneDialog.Button("다시 시도", true, retry);
        Grid.SetColumn(again, 1);
        buttons.Children.Add(again);
        return Page(title, false, Block(row), buttons);
    }

    private static FrameworkElement Page(string title, bool x, params FrameworkElement[] parts)
    {
        var page = new StackPanel { Spacing = 12 };
        var head = new Grid { Height = 40 };
        var t = Theme.Text(title, 20, FontWeights.ExtraBold, Theme.OnSurface);
        t.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(t);
        if (x) head.Children.Add(OneDialog.CloseMark());
        page.Children.Add(head);
        foreach (var p in parts) page.Children.Add(p);
        return page;
    }

    private static Border Block(FrameworkElement content) => new()
    {
        CornerRadius = new CornerRadius(18), Background = Theme.B(Theme.Chip), Padding = new Thickness(16, 14, 16, 14), Child = content,
    };

    private static Border Center(FrameworkElement mark, string text, string? sub)
    {
        var box = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        box.Children.Add(mark);
        var t = Theme.Text(text, 15, FontWeights.Bold, Theme.OnSurface);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        box.Children.Add(t);
        if (sub != null)
        {
            var s = Theme.Text(sub, 13, FontWeights.SemiBold, Theme.Secondary);
            s.HorizontalAlignment = HorizontalAlignment.Center;
            box.Children.Add(s);
        }
        var block = Block(box);
        block.Height = 132;
        return block;
    }
}
