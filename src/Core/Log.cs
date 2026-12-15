namespace OneMusic.Core;

/// <summary>파일 로그. %LocalAppData%\OneMusic\log.txt (개발 중이면 프로젝트의 .dev\app.log)</summary>
public static class Log
{
    private static readonly object Gate = new();
    public static string AppDataDir { get; } =
#if DEBUG
        // 개발용: 빈 폴더로 띄우면 로그인 · 기록 없는 상태 (README 스크린샷 등)
        Environment.GetEnvironmentVariable("ONEMUSIC_DATA") is { Length: > 0 } dev ? dev :
#endif
        IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OneMusic");

    /// <summary>개발 중(소스 폴더에서 실행)이면 프로젝트 루트 — dev-watch.ps1 이 있는 폴더</summary>
    public static string? DevRoot { get; } = FindDevRoot();

    private static readonly string FilePath;

    static Log()
    {
        Directory.CreateDirectory(AppDataDir);
        FilePath = DevRoot != null
            ? IOPath.Combine(DevRoot, ".dev", "app.log")
            : IOPath.Combine(AppDataDir, "log.txt");
        try
        {
            Directory.CreateDirectory(IOPath.GetDirectoryName(FilePath)!);
            // 지난 실행 로그는 한 벌 남긴다 — 멈춰서 강제로 끄고 다시 켜면 원인이 지워지지 않게
            if (File.Exists(FilePath)) File.Copy(FilePath, IOPath.ChangeExtension(FilePath, ".prev" + IOPath.GetExtension(FilePath)), true);
            File.WriteAllText(FilePath, "");
        }
        catch { /* 무시 */ }
    }

    private static string? FindDevRoot()
    {
#if !DEBUG
        return null; // 배포판(Release)에서는 개발용 통로 · 로그를 쓰지 않는다
#else
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
            {
                // 상위 원본 프로젝트의 .dev 로그와 명령 파일까지 찾으러 가지 않는다.
                if (File.Exists(IOPath.Combine(dir.FullName, "Directory.Build.props")))
                    return File.Exists(IOPath.Combine(dir.FullName, "dev-watch.ps1")) ? dir.FullName : null;
            }
        }
        catch { /* 무시 */ }
        return null;
#endif
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERR ", ex == null ? msg : $"{msg}: {ex}");

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {level} {msg}{Environment.NewLine}";
        System.Diagnostics.Debug.Write(line);
        lock (Gate)
        {
            try { File.AppendAllText(FilePath, line); } catch { /* 무시 */ }
        }
    }
}
