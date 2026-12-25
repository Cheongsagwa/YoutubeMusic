using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace OneMusic.Core;

/// <summary>
/// 업데이트 확인 — GitHub 저장소의 최신 릴리스(태그 vX.Y.Z, 자산 YouTubeMusicSetup.exe)를 본다.
/// 베타 채널이면 사전 배포(태그 vX.Y.Z.N-beta)까지 보고 그중 가장 새 버전을 고른다 — 정식판이 나오면 그쪽으로 넘어간다.
/// 3.0 부터 시험판은 뒤에 글자를 붙인다: 3.0.0a → 3.0.0b → 3.0.0(정식) → 3.0.1a. 2.x 시험판은 네 자리(2.5.16.1)로 2.5.16 다음이었다.
/// 새 버전이 있으면 알리기만 한다 (Found). 받고 까는 건 사용자가 '업데이트' 를 눌렀을 때만:
/// 받기(Download) → 설치 프로그램을 --update --restart 로 띄우고 앱을 끈다 → 창 없이 깔고 다시 켠다.
/// 설치가 되는 건 설치판(install.json 이 옆에 있는 exe)뿐 — 확인은 어디서나 된다
/// </summary>
public static class Updater
{
    private const string Api = "https://api.github.com/repos/Cheongsagwa/YoutubeMusic/releases";
    private const string AssetName = "YouTubeMusicSetup.exe";
    private static readonly HttpClient Http = new(Net.Handler()) { Timeout = TimeSpan.FromMinutes(10) };
    private static string Dir => IOPath.Combine(Log.AppDataDir, "update");

    public sealed record Release(string Version, string Notes, string Url, long Size, string? Digest, bool Beta)
    {
        /// <summary>3.0.0a 는 글자로 이미 시험판인 게 보인다 — 예전 네 자리 버전에만 '베타' 를 붙인다</summary>
        public string Label => Beta && !char.IsAsciiLetterLower(Version[^1]) ? $"{Version} 베타" : Version;
    }

    /// <summary>찾아 둔 새 버전 (없으면 null)</summary>
    public static Release? Available { get; private set; }

    /// <summary>주기 확인에서 새 버전을 처음 찾았을 때 (UI 스레드 아님)</summary>
    public static event Action<Release>? Found;

    public static string Current { get; } = typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    /// <summary>지금 깔린 게 베타인가 (3.0.0a, 예전엔 네 자리 버전)</summary>
    public static bool CurrentIsBeta => Order(Current) is { } v && (v.Item4 > 0 || v.Item5 != Final);

    /// <summary>방금 업데이트를 깔고 다시 켜졌나 (설치 프로그램이 --updated 를 붙여 켠다)</summary>
    public static bool JustUpdated { get; } = Environment.GetCommandLineArgs().Contains("--updated");

    public static bool Installed => File.Exists(IOPath.Combine(AppContext.BaseDirectory, "install.json"));

    /// <summary>켜고 30초 뒤 한 번, 그 뒤 6시간마다 (설치판만)</summary>
    public static void Start()
    {
#if DEBUG
        return;
#else
        if (!Installed) return;
        CleanOld();
        _ = Loop();
#endif
    }

    private static async Task Loop()
    {
        await Task.Delay(TimeSpan.FromSeconds(30));
        while (true)
        {
            var before = Available?.Version;
            if (await Check() is { } r && r.Version != before) Found?.Invoke(r);
            await Task.Delay(TimeSpan.FromHours(6));
        }
    }

    /// <summary>예전에 받아 둔 설치 파일 · 받다 만 파일은 지운다</summary>
    private static void CleanOld()
    {
        try { if (Directory.Exists(Dir)) foreach (var f in Directory.GetFiles(Dir)) File.Delete(f); }
        catch { }
    }

    /// <summary>지금 확인 (프로필 메뉴의 '업데이트 확인') — 새 버전이면 그것, 최신이면 null. 확인 자체가 안 되면 예외</summary>
    public static async Task<Release?> CheckNow()
    {
        var beta = Settings.Current.BetaChannel;
        using var req = new HttpRequestMessage(HttpMethod.Get, beta ? Api + "?per_page=20" : Api + "/latest");
        req.Headers.UserAgent.ParseAdd("OneMusic-Updater");
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var res = await Http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        // 받는 사이에 채널을 바꿨으면 새 채널로 다시
        if (beta != Settings.Current.BetaChannel) return await CheckNow();
        return Available = Pick(doc.RootElement, beta, Current);
    }

    /// <summary>채널을 바꾸고 바로 확인한다 — 새 버전이 있으면 알린다</summary>
    public static async Task SetChannel(bool beta)
    {
        if (Settings.Current.BetaChannel == beta) return;
        Settings.Current.BetaChannel = beta;
        Settings.Current.Save();
        Available = null;
        if (await Check() is { } r && Installed) Found?.Invoke(r);
    }

    /// <summary>릴리스 하나(일반) 또는 목록(베타)에서 current 보다 새로운 것 중 가장 새 버전 — 없으면 null</summary>
    internal static Release? Pick(JsonElement root, bool beta, string current)
    {
        Release? best = null;
        foreach (var r in root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : [root])
        {
            if (r.TryGetProperty("draft", out var d) && d.GetBoolean()) continue;
            var pre = r.TryGetProperty("prerelease", out var p) && p.GetBoolean();
            if (pre && !beta) continue;
            var tag = NameOf(r.GetProperty("tag_name").GetString());
            if (!Newer(tag, best?.Version ?? current)) continue;
            foreach (var a in r.GetProperty("assets").EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != AssetName) continue;
                var notes = r.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString()!.Trim() : "";
                var digest = a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String ? dg.GetString() : null;
                best = new Release(tag!, notes, a.GetProperty("browser_download_url").GetString()!, a.GetProperty("size").GetInt64(), digest, pre);
                break;
            }
            if (best?.Version != tag) Log.Warn($"업데이트 {tag}: 설치 파일이 없음");
        }
        return best;
    }

    private static async Task<Release?> Check()
    {
        try { return await CheckNow(); }
        catch (Exception e) { Log.Info($"업데이트 확인 실패: {e.Message}"); return null; }
    }

    /// <summary>설치 파일을 받는다 (progress: 받은 바이트). 크기 · sha256 이 안 맞으면 예외</summary>
    public static async Task<string> Download(Release r, IProgress<long> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Dir);
        var path = IOPath.Combine(Dir, $"YouTubeMusicSetup-{r.Version}.exe");
        var part = path + ".part";
        try
        {
            using (var dl = await Http.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                dl.EnsureSuccessStatusCode();
                await using var src = await dl.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(part);
                var buf = new byte[81920];
                long got = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    got += n;
                    progress.Report(got);
                }
            }
            if (new FileInfo(part).Length != r.Size) throw new InvalidDataException("크기가 다름");
            // GitHub 가 주는 sha256 과 맞춰 본다 (깨졌거나 바뀐 파일은 안 깐다)
            if (r.Digest is { } dgs && dgs.StartsWith("sha256:"))
            {
                await using var fs = File.OpenRead(part);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
                if (hash != dgs[7..].ToLowerInvariant()) throw new InvalidDataException("해시가 다름");
            }
            File.Move(part, path, true);
            Log.Info($"업데이트 {r.Version} 받음");
            return path;
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
    }

    /// <summary>받은 설치 프로그램을 띄운다 — 이 앱이 꺼지길 기다렸다가 창 없이 깔고 다시 켠다. 띄운 뒤 앱을 끄는 건 부른 쪽</summary>
    public static bool Apply(string setup)
    {
        try
        {
            Process.Start(new ProcessStartInfo(setup, $"--update --pid {Environment.ProcessId} --restart") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Dir });
            Log.Info("업데이트 설치 시작");
            return true;
        }
        catch (Exception e) { Log.Warn($"업데이트 설치 실패: {e.Message}"); return false; }
    }

    /// <summary>a 가 b 보다 새 버전인가</summary>
    private static bool Newer(string? a, string b) =>
        Order(a) is { } va && Order(b) is { } vb && va.CompareTo(vb) > 0;

    /// <summary>
    /// 태그 → 버전 이름. 첫 시험판(3.0.0a)의 태그는 v3.0.0-beta 다 — 2.x 앱은 글자가 붙은 버전을 못 읽어서
    /// 이렇게 내야 업데이트로 뜬다 (release.ps1). 그다음(3.0.0b …)은 v3.0.0b
    /// </summary>
    private static string? NameOf(string? tag)
    {
        tag = tag?.TrimStart('v', 'V');
        if (tag == null || !tag.EndsWith("-beta")) return tag;
        tag = tag[..^5];
        return Version.TryParse(tag, out var v) && v.Major >= 3 ? tag + "a" : tag;
    }

    private const int Final = int.MaxValue;

    /// <summary>
    /// 비교용 숫자 — 마지막은 시험판 순번, 글자가 없으면 정식이라 맨 뒤.
    /// 시험판의 끝 두 자리는 '정식 번호 + 순번': 3.0.0a → 3.0.01a → 3.0.02a → 3.0.0 → 3.0.11a → 3.0.1
    /// </summary>
    private static (int, int, int, int, int)? Order(string? name)
    {
        var letter = Final;
        if (name is { Length: > 1 } && name[^1] is >= 'a' and <= 'z')
        {
            letter = name[^1] - 'a';
            name = name[..^1];
        }
        if (!Version.TryParse(name, out var v)) return null;
        var build = Math.Max(0, v.Build);
        if (letter != Final && name!.Split('.') is { Length: 3 } parts && parts[2].Length == 2)
        {
            letter += build % 10 * 26;
            build /= 10;
        }
        return (v.Major, v.Minor, build, Math.Max(0, v.Revision), letter);
    }
}
