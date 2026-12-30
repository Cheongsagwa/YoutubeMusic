using OneMusic.Core;
using OneMusic.UI;

namespace OneMusic;

public partial class App : Application
{
    public static MainWindow? MainWin { get; private set; }
    internal static readonly System.Diagnostics.Stopwatch Startup = new();

    public App()
    {
        Startup.Start();
        if (!SingleInstance.Acquire(Log.AppDataDir)) Environment.Exit(0);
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
        // 창을 만드는 동안 설정과 긴 대기열을 읽어 둔다. UI 객체는 만들지 않는다.
        var session = Task.Run(() => Settings.Current.ResumeSession ? SessionState.Load() : null);
        Log.Info("앱 시작");
        // yt-dlp 에 잠깐 넘기는 쿠키 파일 — 앱이 죽으면 finally 가 못 돌아서 평문으로 남는다
        foreach (var f in Directory.EnumerateFiles(Log.AppDataDir, "yt-cookies-*.txt"))
            try { File.Delete(f); } catch { }
        await Auth.Load();
        // 첫 홈 요청을 창 구성과 겹친다. 로그인 정보가 바뀌면 새 요청을 쓴다.
        var home = Auth.IsLoggedIn ? InnerTube.Instance.Home() : null;
#if !DEBUG
        _ = Auth.KeepAlive();
#endif
        if (Auth.IsLoggedIn) _ = Task.Run(() => StreamResolver.Instance.WarmUp());
        MainWin = new MainWindow(session, home);
        var ui = MainWin.DispatcherQueue;
        SingleInstance.Listen(() => ui.TryEnqueue(TaskbarButtons.ShowMain));
        Remote.Start(ui);
        CompositionTarget.Rendering += FirstRender;
        MainWin.Activate();
    }

    private static void FirstRender(object? sender, object args)
    {
        CompositionTarget.Rendering -= FirstRender;
        Log.Info($"성능: App 생성 → 첫 렌더링 {Startup.ElapsedMilliseconds} ms");
        MainWin?.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, UI.Notifier.Register);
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
