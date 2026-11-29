using OneMusic.Core;
using OneMusic.UI;

namespace OneMusic;

public partial class App : Application
{
    public static MainWindow? MainWin { get; private set; }

    public App()
    {
        // 작업 표시줄 미디어 창 · 알림에 '알 수 없는 앱' 대신 YouTube Music + 아이콘 (창을 만들기 전에)
        AppIdentity.Apply();
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Log.Error("UnhandledException", e.Exception);
            e.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("UnobservedTaskException", e.Exception);
            e.SetObserved();
        };
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        Log.Info("앱 시작");
        // yt-dlp 에 잠깐 넘기는 쿠키 파일 — 앱이 죽으면 finally 가 못 돌아서 평문으로 남는다
        foreach (var f in Directory.EnumerateFiles(Log.AppDataDir, "yt-cookies-*.txt"))
            try { File.Delete(f); } catch { }
        await Auth.Load();
        // 개발판은 설치판과 같은 세션을 쓴다 — 둘이 따로 갱신하면 세션이 깨진다
#if !DEBUG
        _ = Auth.KeepAlive();
#endif
        StreamResolver.Instance.WarmUp();
        UI.Notifier.Register();
        MainWin = new MainWindow();
        MainWin.Activate();
    }

    /// <summary>
    /// 창 닫을 때 — 마지막 창이 닫히면 앱이 바로 끝나서, 기다리지 않으면 새로 받은 쿠키가 저장되기 전에 끊긴다.
    /// UI 스레드 컨텍스트 없이(Task.Run) 돌려야 막아 두고 기다려도 교착이 안 생긴다 (최대 3초)
    /// </summary>
    public static void SaveSession()
    {
#if !DEBUG
        Task.Run(Auth.Save).Wait(TimeSpan.FromSeconds(3));
#endif
    }
}
