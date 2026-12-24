using System.Runtime.InteropServices;

namespace OneMusic.Core;

/// <summary>
/// 앱은 하나만 — 켜져 있을 때 또 켜면 이미 있는 창을 앞으로 가져온다 (둘이 뜨면 설정 · 로그인 정보를 서로 덮어쓴다).
/// 데이터 폴더마다 따로라서, 폴더를 나눈 개발판은 설치판과 같이 켤 수 있다
/// </summary>
internal static class SingleInstance
{
    private static Mutex? _mutex;
    private static EventWaitHandle? _show, _shown;
    private static RegisteredWaitHandle? _listening;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>이 앱이 유일하면 true. 이미 켜져 있으면 그 창을 부르고 false (그 앱이 꺼지는 중이면 끝나길 기다렸다가 true)</summary>
    public static bool Acquire(string dataDir, int timeoutMs = 10_000)
    {
        var name = @"Local\OneMusic-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(IOPath.GetFullPath(dataDir).ToLowerInvariant())))[..16];
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show");
        _shown = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-shown");
        _mutex = new Mutex(false, name);
        try
        {
            if (_mutex.WaitOne(0)) return true;
            AllowSetForegroundWindow(-1); // 방금 누른 이쪽이 가진 '앞으로 나올 권리' 를 넘긴다
            _shown.Reset();
            _show.Set();
            return WaitHandle.WaitAny([_mutex, _shown], timeoutMs) == 0;
        }
        catch (AbandonedMutexException) { return true; } // 앞의 앱이 막 끝났다
    }

    /// <summary>창이 준비된 뒤 — 또 켜면 show 를 부른다</summary>
    public static void Listen(Action show) => _listening = ThreadPool.RegisterWaitForSingleObject(_show!, (_, _) =>
    {
        show();
        _shown!.Set();
    }, null, Timeout.Infinite, false);

    /// <summary>창을 닫기 시작하면 더 답하지 않는다 → 새로 켠 앱은 이 앱이 끝나길 기다렸다가 뜬다</summary>
    public static void Stop() => _listening?.Unregister(null);
}
