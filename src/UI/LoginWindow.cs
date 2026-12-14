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

    /// <summary>
    /// 서버가 로그아웃으로 본 세션을 사용자 손 없이 살린다 — 쿠키 갱신, 안 되면 로그인 창이 쓰던 웹 엔진 프로필에서 새 쿠키를 받는다.
    /// 살리면 화면을 다시 불러온다. 실패하면 1분 동안은 다시 시도하지 않는다
    /// </summary>
    public static Task<bool> Recover()
    {
        if (_recovering is { IsCompleted: false }) return _recovering;
        if (Environment.TickCount64 - _failedAt < 60_000) return Task.FromResult(false);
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
        if (ok) App.MainWin?.ReloadAll();
        else _failedAt = Environment.TickCount64;
        return ok;
    }

    /// <summary>창 없이 숨긴 웹 엔진을 하나 만든다 (보이지 않고 포커스도 가져가지 않는다)</summary>
    private static async Task<CoreWebView2Controller?> Hidden()
    {
        if (App.MainWin is not { } main) return null;
        var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, IOPath.Combine(Log.AppDataDir, "WebView2"), new CoreWebView2EnvironmentOptions());
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(main);
        var ctl = await env.CreateCoreWebView2ControllerAsync(CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)hwnd));
        ctl.IsVisible = false;
        ctl.CoreWebView2.IsMuted = true;
        lock (_alive) _alive.Add(ctl);
        return ctl;
    }

    /// <summary>닫히기 전까지 숨은 웹 엔진을 붙잡아 둔다 — 중간에 GC 가 래퍼를 걷어 가지 않게</summary>
    private static readonly List<CoreWebView2Controller> _alive = new();

    /// <summary>
    /// 숨은 웹 엔진을 안전하게 닫는다.
    /// 바로 Close 하면 아직 돌아오는 중인 콜백(페이지 이벤트 · 렌더)이 이미 풀린 대상으로 들어와
    /// coreclr 에서 AccessViolation 으로 앱이 통째로 죽었다 (2.1.12 부터 시작 직후 가끔 튕긴 원인).
    /// 이벤트를 떼고 · 로딩을 멈추고 · 잠깐 기다려 남은 콜백을 다 받은 뒤에 닫는다
    /// </summary>
    private static async void Release(CoreWebView2Controller ctl, Action? detach = null)
    {
        try { detach?.Invoke(); } catch { }
        try { ctl.CoreWebView2.Stop(); } catch { }
        try { ctl.CoreWebView2.Navigate("about:blank"); } catch { }
        await Task.Delay(3000);
        try { ctl.Close(); } catch (Exception e) { Log.Warn($"웹 엔진 닫기 실패: {e.Message}"); }
        lock (_alive) _alive.Remove(ctl);
    }

    /// <summary>개발용: 웹 엔진 프로필에서 쿠키를 꺼내는 데 걸리는 시간만 잰다 (앱 쿠키는 안 바꾼다)</summary>
    internal static async Task<string> MeasureProfile()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ctl = await Hidden();
        if (ctl == null) return "no window";
        try
        {
            var made = sw.ElapsedMilliseconds;
            var list = await Cookies(ctl.CoreWebView2);
            return $"engine {made} ms, cookies {sw.ElapsedMilliseconds} ms, logged-in cookies {(list == null ? "none" : list.Count.ToString())}";
        }
        finally { Release(ctl); }
    }

    /// <summary>
    /// 로그인 창이 쓰던 웹 엔진 프로필에서 쿠키를 받아 세션을 살린다 — 살렸으면 true.
    /// ① 프로필에 남은 쿠키가 아직 살아 있으면 그걸로 끝 (페이지를 안 열어서 1~2초)
    /// ② 그것도 낡았으면 YouTube Music 을 한 번 열어 새로 받는다 (10~20초 — 예전엔 늘 이 길로 가서 그동안 홈이 비어 있었다)
    /// </summary>
    private static async Task<bool> Silent()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        CoreWebView2Controller? ctl = null;
        Windows.Foundation.TypedEventHandler<CoreWebView2, CoreWebView2DOMContentLoadedEventArgs>? onLoaded = null;
        try
        {
            ctl = await Hidden();
            if (ctl == null) return false;
            if (await Cookies(ctl.CoreWebView2) is { } saved)
            {
                Auth.SetCookies(saved);
                if (await InnerTube.Instance.SignedIn()) { Log.Info($"세션 복구: 웹 엔진에 남은 쿠키로 {sw.ElapsedMilliseconds} ms"); return true; }
            }
            var loaded = new TaskCompletionSource();
            onLoaded = (_, _) => loaded.TrySetResult();
            ctl.CoreWebView2.DOMContentLoaded += onLoaded;
            ctl.CoreWebView2.Navigate("https://music.youtube.com/");
            await Task.WhenAny(loaded.Task, Task.Delay(15000));
            Log.Info($"웹 엔진: 페이지 끝 {sw.ElapsedMilliseconds} ms");
            if (!(ctl.CoreWebView2.Source ?? "").StartsWith("https://music.youtube.com")) return false;
            if (await Cookies(ctl.CoreWebView2) is not { } list) return false;
            Auth.SetCookies(list);
            return await InnerTube.Instance.SignedIn();
        }
        catch (Exception e)
        {
            Log.Warn($"세션 복구 실패: {e.Message}");
            return false;
        }
        finally
        {
            if (ctl != null)
            {
                var c = ctl; var h = onLoaded;
                Release(c, h == null ? null : () => c.CoreWebView2.DOMContentLoaded -= h);
            }
        }
    }
}
