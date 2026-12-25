using System.IO;
using System.Windows;

namespace OneMusicSetup;

public partial class App : Application
{
    /// <summary>뜻밖의 오류는 %TEMP%\YouTubeMusicSetup.log 에 남긴다</summary>
    public static void Log(string text)
    {
        try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "YouTubeMusicSetup.log"), $"[{DateTime.Now:HH:mm:ss}] {text}\r\n"); } catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, a) => { Log(a.Exception.ToString()); };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log(a.ExceptionObject.ToString() ?? "");
        Exit += (_, a) => Log($"종료 (코드 {a.ApplicationExitCode})");
        // 앱 안 업데이트: --update --pid <앱> [--restart] — 앱이 꺼지길 기다렸다 작은 진행 창(UpdateWindow)만 띄우고 깔고 끝낸다
        if (e.Args.Contains("--update"))
        {
            // StartupUri = null 은 ArgumentNullException 으로 죽는다 — 2.3.3 까지 앱 안 업데이트가 한 번도 안 깔리던 원인.
            // 그래서 StartupUri 는 XAML 에서 빼고, 보통 실행일 때만 창을 직접 띄운다
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var i = Array.IndexOf(e.Args, "--pid");
            int? pid = i >= 0 && i + 1 < e.Args.Length && int.TryParse(e.Args[i + 1], out var p) ? p : null;
            var restart = e.Args.Contains("--restart");
            base.OnStartup(e);
            Dispatcher.BeginInvoke(async () =>
            {
                var code = await new MainWindow().SilentUpdate(pid, restart);
                Shutdown(code);
            });
            return;
        }
        base.OnStartup(e);
        new MainWindow().Show();
    }
}
