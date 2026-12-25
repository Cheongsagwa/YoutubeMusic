using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace OneMusic.Core;

/// <summary>
/// YouTube Music 로그인 상태 (구글 쿠키).
/// 쿠키는 Windows 사용자 계정으로 암호화해서 %LocalAppData%\OneMusic\auth.bin 에 둔다 — 이 PC 의 이 사용자만 풀 수 있다.
/// 요청을 보낼 때마다 YouTube 가 새로 준 쿠키(Set-Cookie)도 반영해서 로그인이 오래 유지된다.
/// </summary>
public static class Auth
{
    private static readonly string FilePath = IOPath.Combine(Log.AppDataDir, "auth.bin");
    public static CookieContainer Cookies { get; private set; } = NewJar();
    public static bool IsLoggedIn => Sapisid != null;
    public static event Action? Changed;
    /// <summary>쿠키는 있는데 서버가 로그아웃으로 봄 → 화면 쪽에서 조용히 복구한다 (노래만 듣고 있어도)</summary>
    public static event Action? SessionLost;
    internal static void NotifySessionLost() => SessionLost?.Invoke();
    /// <summary>진행 중인 세션 복구 (LoginWindow.Recover) — 재생 주소를 받기 전에 잠깐 기다릴 수 있게</summary>
    public static Task<bool>? Recovering { get; set; }

    /// <summary>기본 한도는 도메인당 20개 — .youtube.com 쿠키는 25개가 넘어서, 넘치면 오래된 것부터 지워져 __Secure-1PSIDTS 가 빠지고 다음 실행에 로그아웃 취급된다</summary>
    private static CookieContainer NewJar() => new(300, 300, CookieContainer.DefaultCookieLengthLimit);

    private static readonly Uri Music = new("https://music.youtube.com/");
    private static readonly Uri Youtube = new("https://www.youtube.com/");

    public static string? Sapisid
    {
        get
        {
            foreach (var name in new[] { "SAPISID", "__Secure-3PAPISID" })
            {
                var c = Cookies.GetCookies(Music)[name] ?? Cookies.GetCookies(Youtube)[name];
                if (c != null && !string.IsNullOrEmpty(c.Value)) return c.Value;
            }
            return null;
        }
    }

    /// <summary>요청에 붙일 Authorization 헤더 (SAPISIDHASH)</summary>
    public static string? AuthorizationHeader(string origin = "https://music.youtube.com")
    {
        var sapisid = Sapisid;
        if (sapisid == null) return null;
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{ts} {sapisid} {origin}"))).ToLowerInvariant();
        return $"SAPISIDHASH {ts}_{hash}";
    }

    public static IReadOnlyList<Cookie> AllCookies()
    {
        var list = new List<Cookie>();
        foreach (Cookie c in Cookies.GetAllCookies()) list.Add(c);
        return list;
    }

    public static void SetCookies(IEnumerable<Cookie> cookies)
    {
        var jar = NewJar();
        foreach (var c in cookies)
        {
            try { jar.Add(c); }
            catch (Exception e) { Log.Warn($"쿠키 추가 실패 {c.Name}: {e.Message}"); }
        }
        Cookies = jar;
        HomeCache.Clear();
        _ = Save();
        Changed?.Invoke();
    }

    public static void Logout()
    {
        Cookies = NewJar();
        HomeCache.Clear();
        try { File.Delete(FilePath); } catch { }
        Changed?.Invoke();
    }

    /// <summary>
    /// 구글 세션 쿠키 갱신 — 브라우저가 주기적으로 하는 것과 같은 요청. 앱은 브라우저가 없어서 직접 안 하면 __Secure-1PSIDTS 가 낡아 로그인이 풀린다
    /// </summary>
    public static async Task Rotate()
    {
        if (!IsLoggedIn) return;
        try
        {
            var h = Net.Handler();
            h.CookieContainer = Cookies;
            h.UseCookies = true;
            using var http = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(15) };
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://accounts.youtube.com/RotateCookies")
            {
                Content = new StringContent("[000,\"-0000000000000000000\"]", Encoding.UTF8, "application/json"),
            };
            req.Headers.TryAddWithoutValidation("Origin", "https://accounts.youtube.com");
            using var res = await http.SendAsync(req);
            if (!res.IsSuccessStatusCode) { Log.Warn($"쿠키 갱신 HTTP {(int)res.StatusCode}"); return; }
            await Save();
        }
        catch (Exception e) { Log.Warn($"쿠키 갱신 실패: {e.Message}"); }
    }

    /// <summary>앱이 켜져 있는 동안 10분마다 갱신하고 (더 자주 부르면 429), 그래도 풀려 있으면 복구를 부른다</summary>
    public static async Task KeepAlive()
    {
        while (true)
        {
            await Rotate();
            if (IsLoggedIn)
            {
                await InnerTube.Instance.SignedIn();
                if (InnerTube.Instance.LoggedOut) NotifySessionLost();
            }
            await Task.Delay(TimeSpan.FromMinutes(10));
        }
    }

    /// <summary>yt-dlp 에 넘길 쿠키 파일 (Netscape 형식) — 로그인한 계정으로 받아야 프리미엄 음질(256k)이 나온다</summary>
    public static void WriteNetscape(string path)
    {
        var sb = new StringBuilder("# Netscape HTTP Cookie File\n");
        foreach (var c in AllCookies())
        {
            var domain = c.Domain.StartsWith('.') ? c.Domain : "." + c.Domain;
            var exp = c.Expires == DateTime.MinValue ? 0 : new DateTimeOffset(c.Expires).ToUnixTimeSeconds();
            sb.Append($"{domain}\tTRUE\t{c.Path}\t{(c.Secure ? "TRUE" : "FALSE")}\t{exp}\t{c.Name}\t{c.Value}\n");
        }
        File.WriteAllText(path, sb.ToString());
    }

    private sealed record Stored(string Name, string Value, string Domain, string Path, bool Secure, bool HttpOnly, DateTime Expires);

    public static async Task Save()
    {
        try
        {
            var data = AllCookies().Select(c => new Stored(c.Name, c.Value, c.Domain, c.Path, c.Secure, c.HttpOnly, c.Expires)).ToList();
            var json = JsonSerializer.Serialize(data);
            var provider = new DataProtectionProvider("LOCAL=user");
            var buf = await provider.ProtectAsync(CryptographicBuffer.ConvertStringToBinary(json, BinaryStringEncoding.Utf8));
            CryptographicBuffer.CopyToByteArray(buf, out var bytes);
            await Task.Run(() => SafeFile.Write(FilePath, bytes));
        }
        catch (Exception e) { Log.Warn($"로그인 정보 저장 실패: {e.Message}"); }
    }

    public static async Task Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            var bytes = await File.ReadAllBytesAsync(FilePath);
            var provider = new DataProtectionProvider();
            var buf = await provider.UnprotectAsync(CryptographicBuffer.CreateFromByteArray(bytes));
            var json = CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, buf);
            var data = JsonSerializer.Deserialize<List<Stored>>(json) ?? new();
            var jar = NewJar();
            foreach (var s in data)
            {
                if (s.Expires != DateTime.MinValue && s.Expires < DateTime.Now) continue;
                try
                {
                    jar.Add(new Cookie(s.Name, s.Value, s.Path, s.Domain) { Secure = s.Secure, HttpOnly = s.HttpOnly, Expires = s.Expires });
                }
                catch { /* 무시 */ }
            }
            Cookies = jar;
            Log.Info($"로그인 정보 불러옴 (쿠키 {data.Count}개, 로그인 {(IsLoggedIn ? "됨" : "안 됨")})");
            Changed?.Invoke();
        }
        catch (Exception e) { Log.Warn($"로그인 정보 읽기 실패: {e.Message}"); }
    }
}
