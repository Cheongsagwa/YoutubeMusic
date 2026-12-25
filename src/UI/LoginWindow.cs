using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using OneMusic.Core;
using Windows.Graphics;

namespace OneMusic.UI;

/// <summary>
/// 구글 로그인 창 — 사용자가 직접 로그인하면 YouTube Music 쿠키만 가져오고 창을 닫는다.
/// (웹 엔진은 로그인하는 동안에만 떠 있고, 닫으면 메모리에서 사라진다)
/// </summary>
public sealed class LoginWindow : Window
{
    private readonly WebView2 _web = new();
    private readonly TaskCompletionSource<bool> _done = new();
    private bool _finished, _checking, _closed;

    public Task<bool> Result => _done.Task;

    /// <summary>로그인 창을 열고, 로그인하면 화면을 새로 불러온다</summary>
    internal static async void Ask()
    {
        var w = new LoginWindow();
        w.Activate();
        if (await w.Result) App.MainWin?.ReloadAll();
    }

    public LoginWindow()
    {
        Title = "YouTube Music 로그인";
        AppWindow.Resize(new SizeInt32(560, 760));
        var root = new Grid { Background = Theme.B(Theme.Bg) };
        root.Children.Add(_web);
        Content = root;
        Closed += (_, _) =>
        {
            _closed = true;
            Log.Info("로그인 창 닫힘");
            _done.TrySetResult(_finished);
            try { if (_web.CoreWebView2 is { } core) core.NavigationCompleted -= OnNavigated; } catch { }
            try { _web.Close(); } catch { }
        };
        _ = Start();
    }

    private async Task Start()
    {
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var folder = IOPath.Combine(Log.AppDataDir, "WebView2");
            var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, folder, new CoreWebView2EnvironmentOptions());
            await _web.EnsureCoreWebView2Async(env);
            Log.Info($"로그인 창: 웹 엔진 준비 {sw.ElapsedMilliseconds} ms");
            if (_closed) return; // 준비되기 전에 닫았다
            _web.CoreWebView2.NavigationCompleted += OnNavigated;
            _web.CoreWebView2.Navigate("https://accounts.google.com/ServiceLogin?service=youtube&hl=ko&continue=https%3A%2F%2Fmusic.youtube.com%2F");
        }
        catch (Exception e)
        {
            Log.Error("로그인 창을 띄우지 못함", e);
            _done.TrySetResult(false);
            if (!_closed) try { Close(); } catch { }
        }
    }

    private async void OnNavigated(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        try { await Check(sender); }
        catch (Exception ex) { Log.Warn($"로그인 확인 실패: {ex.Message}"); }
    }

    /// <summary>
    /// 구글 로그인은 이동이 여러 번 연달아 끝나서 이게 겹쳐 불린다 — 겹치면 쿠키를 두 번 넣고 이미 닫은 창을 또 닫으려다 터진다.
    /// 한 번에 하나만, 닫힌 뒤엔 웹 엔진을 건드리지 않는다
    /// </summary>
    private async Task Check(CoreWebView2 web)
    {
        if (_finished || _checking || _closed) return;
        var url = web.Source ?? "";
        Log.Info($"로그인 창: {(Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "?")} 열림"); // 주소 전체는 남기지 않는다 (계정 정보가 붙어 올 수 있음)
        if (!url.StartsWith("https://music.youtube.com")) return;
        _checking = true;
        try
        {
            var list = await Cookies(web);
            if (list == null || _closed) return; // 아직 로그인 전 · 그새 닫힘
            _finished = true;
            Auth.SetCookies(list);
            Log.Info($"로그인 완료 (쿠키 {list.Count}개)");
            _done.TrySetResult(true);
            Close();
        }
        finally { _checking = false; }
    }

    /// <summary>웹 엔진의 YouTube Music 쿠키 — 로그인 전이면 null</summary>
    private static async Task<List<System.Net.Cookie>?> Cookies(CoreWebView2 web)
    {
        var cookies = await web.CookieManager.GetCookiesAsync("https://music.youtube.com");
        var list = cookies.Select(c => new System.Net.Cookie(c.Name, c.Value, c.Path, c.Domain)
        {
            Secure = c.IsSecure,
            HttpOnly = c.IsHttpOnly,
            Expires = c.IsSession ? DateTime.MinValue : DateTimeOffset.FromUnixTimeSeconds((long)c.Expires).LocalDateTime,
        }).ToList();
        return list.Any(c => c.Name is "SAPISID" or "__Secure-3PAPISID") ? list : null;
    }

    private static Task<bool>? _recovering;
    private static long _failedAt = -60_000;
    private static bool _reload;

    /// <summary>
    /// 서버가 로그아웃으로 본 세션을 사용자 손 없이 살린다 — 쿠키 갱신, 안 되면 로그인 창이 쓰던 웹 엔진 프로필에서 새 쿠키를 받는다.
    /// 살리면 화면을 다시 불러온다. 실패하면 1분 동안은 다시 시도하지 않는다
    /// </summary>
    /// <param name="reload">false 면 보던 화면은 그대로 두고 로그인만 살린다 (같이 기다리는 화면이 있으면 다시 불러온다)</param>
    public static Task<bool> Recover(bool reload = true)
    {
        _reload |= reload;
        if (_recovering is { IsCompleted: false }) return _recovering;
        if (Environment.TickCount64 - _failedAt < 60_000) return Task.FromResult(false);
        _reload = reload;
        return Auth.Recovering = _recovering = RunRecover();
    }

    private static async Task<bool> RunRecover()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // 개발판은 설치판과 같은 세션을 쓴다 — 개발판까지 쿠키를 갱신하면 설치판 쪽 세션이 풀린다 (KeepAlive 와 같은 이유)
#if !DEBUG
        await Auth.Rotate();
#endif
        var ok = await InnerTube.Instance.SignedIn();
        if (!ok) ok = await Silent();
        Log.Info($"세션 복구 {(ok ? "성공" : "실패")} {sw.ElapsedMilliseconds} ms");
        if (ok && _reload) App.MainWin?.ReloadAll();
        else if (ok) _ = Task.Run(() => StreamResolver.Instance.WarmUp()); // 새 쿠키로 다시 켜 둔다
        else _failedAt = Environment.TickCount64;
        return ok;
    }

    /// <summary>
    /// 숨은 웹 엔진으로 일 하나 — 앱 화면과 떨어진 전용 스레드(자기 메시지 루프 · 숨은 창)에서 돌린다.
    /// 예전엔 메인 창에 붙여서 화면 스레드에서 돌렸는데, WebView2 가 안에서 꼬이면(잠금을 영영 못 잡음) 앱 화면까지 '응답 없음' 으로 멈췄다 (2.3.5).
    /// 지금은 그래도 이 스레드만 멈추고, timeoutMs 가 지나면 포기(null)하고 앱은 그대로 간다.
    /// 쿠키 적용 · 로그인 확인은 부른 쪽에서 한다 (여기선 웹 엔진만 만진다)
    /// </summary>
    private static async Task<T?> RunHidden<T>(Func<CoreWebView2, Task<T?>> work, int timeoutMs) where T : class
    {
        var result = new TaskCompletionSource<T?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => HiddenLoop(work, result)) { IsBackground = true, Name = "숨은 웹 엔진" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (await Task.WhenAny(result.Task, Task.Delay(timeoutMs)) != result.Task)
        {
            Log.Warn($"숨은 웹 엔진이 {timeoutMs / 1000}초 동안 답이 없음 → 포기 (앱 화면은 영향 없음)");
            return null;
        }
        return await result.Task;
    }

    /// <summary>전용 스레드 본체 — 숨은 창을 만들고, 웹 엔진 일을 하고, 정리한 뒤 메시지 루프를 끝낸다</summary>
    private static void HiddenLoop<T>(Func<CoreWebView2, Task<T?>> work, TaskCompletionSource<T?> result) where T : class
    {
        Microsoft.UI.Dispatching.DispatcherQueueController? dqc = null;
        var hwnd = IntPtr.Zero;
        try
        {
            dqc = Microsoft.UI.Dispatching.DispatcherQueueController.CreateOnCurrentThread();
            // await 뒤에도 이 스레드로 돌아오게 (WebView2 는 만든 스레드에서만 만질 수 있다)
            SynchronizationContext.SetSynchronizationContext(new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(dqc.DispatcherQueue));
            // 웹 엔진을 붙일 숨은 창 — 보이지도, 작업 표시줄에 뜨지도, 포커스를 가져가지도 않는다
            hwnd = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, "Static", "", WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) throw new InvalidOperationException($"숨은 창을 못 만듦 ({Marshal.GetLastWin32Error()})");
            var target = hwnd;
            dqc.DispatcherQueue.TryEnqueue(async () =>
            {
                CoreWebView2Controller? ctl = null;
                try
                {
                    var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, IOPath.Combine(Log.AppDataDir, "WebView2"), new CoreWebView2EnvironmentOptions());
                    ctl = await env.CreateCoreWebView2ControllerAsync(CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)target));
                    ctl.IsVisible = false;
                    ctl.CoreWebView2.IsMuted = true;
                    result.TrySetResult(await work(ctl.CoreWebView2));
                }
                catch (Exception e) { result.TrySetException(e); }
                finally
                {
                    // 바로 Close 하면 아직 돌아오는 콜백이 이미 풀린 대상으로 들어와 프로세스가 죽었다 (2.1.12) —
                    // 로딩을 멈추고 · 빈 페이지로 보내고 · 잠깐 기다려 남은 콜백을 다 받은 뒤에 닫는다
                    if (ctl != null)
                    {
                        try { ctl.CoreWebView2.Stop(); } catch { }
                        try { ctl.CoreWebView2.Navigate("about:blank"); } catch { }
                        await Task.Delay(3000);
                        try { ctl.Close(); } catch (Exception e) { Log.Warn($"웹 엔진 닫기 실패: {e.Message}"); }
                    }
                    PostQuitMessage(0);
                }
            });
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch (Exception e) { result.TrySetException(e); }
        finally
        {
            if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
            try { dqc?.ShutdownQueue(); } catch { }
        }
    }

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public UIntPtr wParam; public IntPtr lParam; public uint time; public int x, y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);

    /// <summary>개발용: 세션 복구 전체(남은 쿠키 → 페이지 열기)를 돌려 본다 — 로그인 안 된 개발 폴더에선 쿠키를 안 바꾸고 false</summary>
    internal static async Task<string> TestSilent()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ok = await Silent();
        return $"silent {ok} {sw.ElapsedMilliseconds} ms";
    }

    /// <summary>개발용: 웹 엔진 프로필에서 쿠키를 꺼내는 데 걸리는 시간만 잰다 (앱 쿠키는 안 바꾼다)</summary>
    internal static async Task<string> MeasureProfile()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var list = await RunHidden(Cookies, 15_000);
        return $"cookies {sw.ElapsedMilliseconds} ms, logged-in cookies {(list == null ? "none" : list.Count.ToString())}";
    }

    /// <summary>
    /// 로그인 창이 쓰던 웹 엔진 프로필에서 쿠키를 받아 세션을 살린다 — 살렸으면 true.
    /// ① 프로필에 남은 쿠키가 아직 살아 있으면 그걸로 끝 (페이지를 안 열어서 1~2초)
    /// ② 그것도 낡았으면 YouTube Music 을 한 번 열어 새로 받는다 (10~20초 — 그동안에도 앱 화면은 멈추지 않는다)
    /// </summary>
    private static async Task<bool> Silent()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (await RunHidden(Cookies, 15_000) is { } saved)
            {
                Auth.SetCookies(saved);
                if (await InnerTube.Instance.SignedIn()) { Log.Info($"세션 복구: 웹 엔진에 남은 쿠키로 {sw.ElapsedMilliseconds} ms"); return true; }
            }
            var list = await RunHidden(async web =>
            {
                var loaded = new TaskCompletionSource();
                web.DOMContentLoaded += (_, _) => loaded.TrySetResult();
                web.Navigate("https://music.youtube.com/");
                await Task.WhenAny(loaded.Task, Task.Delay(15000));
                if (!(web.Source ?? "").StartsWith("https://music.youtube.com")) return null;
                return await Cookies(web);
            }, 40_000);
            Log.Info($"웹 엔진: 페이지 끝 {sw.ElapsedMilliseconds} ms");
            if (list == null) return false;
            Auth.SetCookies(list);
            return await InnerTube.Instance.SignedIn();
        }
        catch (Exception e)
        {
            Log.Warn($"세션 복구 실패: {e.Message}");
            return false;
        }
    }
}
