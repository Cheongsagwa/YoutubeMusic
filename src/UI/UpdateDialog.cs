using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>
/// 업데이트 UI — 새 버전 알림 대화상자 · 받는 동안 진행 대화상자 · 앱 정보의 '업데이트 확인' 칸.
/// 알림은 앱 안 대화상자라 다른 창(게임 등)의 포커스를 뺏지 않는다.
/// 창이 비활성 · 미니 플레이어 · 다른 대화상자 중이면 미뤘다가 창을 다시 쓸 때 띄운다
/// </summary>
public static class UpdateDialog
{
    private static Updater.Release? _pending;
    private static readonly HashSet<string> _later = new(); // 이번 실행에서 '나중에' 누른 버전
    private static bool _installing;

    public static void Attach(MainWindow w)
    {
        Updater.Found += r => w.DispatcherQueue.TryEnqueue(() => { _pending = r; TryOffer(w); });
        w.Activated += (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated) TryOffer(w); };
    }

    private static void TryOffer(MainWindow w)
    {
        if (_pending is not { } r || _later.Contains(r.Version) || _installing) return;
        // 미뤄 둔 사이에 채널을 바꿨으면 예전 채널의 것은 버린다
        if (r != Updater.Available) { _pending = null; return; }
        if (!w.IsActiveWindow || w.IsMini || OneDialog.IsOpen) return;
        _pending = null;
        Offer(r);
    }

    private static async void Offer(Updater.Release r)
    {
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(Theme.Text(r.Label, 15, FontWeights.SemiBold, Theme.OnSurface));
        body.Children.Add(Theme.Text($"현재 버전 {Updater.Current}", 14, FontWeights.Normal, Theme.Secondary));
        if (r.Notes.Length > 0)
        {
            var notes = Theme.Text(r.Notes, 14, FontWeights.Normal, Theme.Secondary, 6);
            notes.Margin = new Thickness(0, 10, 0, 0);
            notes.LineHeight = 22;
            body.Children.Add(notes);
        }
        if (await OneDialog.Show("신규 업데이트", body, "업데이트", close: "나중에")) Install(r);
        else _later.Add(r.Version);
    }

    /// <summary>받기 → 설치 프로그램 띄우기 → 앱 끄기 (설치 프로그램이 깔고 다시 켠다). 진행 대화상자의 취소 · Esc · 바깥 누르기로 멈춘다</summary>
    public static async void Install(Updater.Release r)
    {
        if (_installing) return;
        if (!Updater.Installed) { Toast.Show("설치판 전용 기능"); return; }
        _installing = true;
        var totalMb = r.Size / 1024d / 1024;
        var fill = new Border { Background = Theme.B(Colors.White), CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        var track = new Grid { Height = 4, Background = Theme.B(Color.FromArgb(255, 72, 72, 74)), CornerRadius = new CornerRadius(2) };
        track.Children.Add(fill);
        var label = Theme.Text($"0 / {totalMb:0} MB · 완료 후 자동 재시작", 14, FontWeights.Normal, Theme.Secondary);
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(track);
        body.Children.Add(label);
        var progress = new Progress<long>(got =>
        {
            fill.Width = track.ActualWidth * Math.Clamp(got / (double)Math.Max(1, r.Size), 0, 1);
            label.Text = $"{got / 1024d / 1024:0} / {totalMb:0} MB · 완료 후 자동 재시작";
        });

        using var cts = new CancellationTokenSource();
        var dialog = OneDialog.Show("업데이트 중", body, "취소", close: "", plain: true);
        var download = Updater.Download(r, progress, cts.Token);
        try
        {
            if (await Task.WhenAny(dialog, download) == dialog)
            {
                cts.Cancel();
                try { await download; } catch { }
                Log.Info("업데이트 취소");
                return;
            }
            var setup = await download;
            if (Updater.Apply(setup)) { App.MainWin?.Close(); return; }
            OneDialog.Cancel();
            Toast.Show("업데이트 실패");
        }
        catch (Exception e)
        {
            Log.Warn($"업데이트 받기 실패: {e.Message}");
            OneDialog.Cancel();
            Toast.Show("업데이트 실패");
        }
        finally { _installing = false; }
    }

    /// <summary>앱 정보의 버전 줄 오른쪽 칸 — [업데이트 확인] → 도는 고리 → 최신 버전 / 확인 실패 / 신규 업데이트 x.y.z [업데이트]</summary>
    public static FrameworkElement AboutSlot()
    {
        var slot = new Border { VerticalAlignment = VerticalAlignment.Center };
        FrameworkElement Status(string text) => Theme.Text(text, 13, FontWeights.SemiBold, Theme.Secondary);
        void Idle() => slot.Child = OneDialog.Button("업데이트 확인", false, Check, 34);
        void Ready(Updater.Release r)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            var t = Status($"신규 업데이트 {r.Label}");
            t.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(t);
            row.Children.Add(OneDialog.Button("업데이트", true, () => Install(r), 34));
            slot.Child = row;
        }
        async void Check()
        {
            slot.Child = new ProgressRing { Width = 20, Height = 20, MinWidth = 20, MinHeight = 20, Margin = new Thickness(0, 7, 12, 7), IsActive = true, Foreground = Theme.B(Colors.White) };
            try
            {
                if (await Updater.CheckNow() is { } r) Ready(r);
                else slot.Child = Status("최신 버전");
            }
            catch (Exception e)
            {
                Log.Info($"업데이트 확인 실패: {e.Message}");
                slot.Child = Status("확인 실패");
                await Task.Delay(2500);
                Idle();
            }
        }
        if (Updater.Available is { } a) Ready(a); else Idle();
        return slot;
    }
}
