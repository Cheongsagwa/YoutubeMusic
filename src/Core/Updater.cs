using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace OneMusic.Core;

/// <summary>
/// 업데이트 확인 — GitHub 저장소의 최신 릴리스(태그 vX.Y.Z, 자산 YouTubeMusicSetup.exe)를 본다.
/// 새 버전이 있으면 알리기만 한다 (Found). 받고 까는 건 사용자가 '업데이트' 를 눌렀을 때만:
/// 받기(Download) → 설치 프로그램을 --update --restart 로 띄우고 앱을 끈다 → 창 없이 깔고 다시 켠다.
/// 설치가 되는 건 설치판(install.json 이 옆에 있는 exe)뿐 — 확인은 어디서나 된다
/// </summary>
public static class Updater
{
    private const string Api = "https://api.github.com/repos/Cheongsagwa/YoutubeMusic/releases/latest";
    private const string AssetName = "YouTubeMusicSetup.exe";
    private static readonly HttpClient Http = new(Net.Handler()) { Timeout = TimeSpan.FromMinutes(10) };
    private static string Dir => IOPath.Combine(Log.AppDataDir, "update");

    public sealed record Release(string Version, string Notes, string Url, long Size, string? Digest);

    /// <summary>찾아 둔 새 버전 (없으면 null)</summary>
    public static Release? Available { get; private set; }

    /// <summary>주기 확인에서 새 버전을 처음 찾았을 때 (UI 스레드 아님)</summary>
    public static event Action<Release>? Found;

    public static string Current { get; } = typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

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

    /// <summary>지금 확인 (앱 정보의 '업데이트 확인') — 새 버전이면 그것, 최신이면 null. 확인 자체가 안 되면 예외</summary>
    public static async Task<Release?> CheckNow()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Api);
        req.Headers.UserAgent.ParseAdd("OneMusic-Updater");
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var res = await Http.SendAsync(req);
        res.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return Available = null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return Available = null;
        var tag = root.GetProperty("tag_name").GetString()?.TrimStart('v', 'V');
        if (!Newer(tag, Current)) return Available = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            if (a.GetProperty("name").GetString() != AssetName) continue;
            var notes = root.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString()!.Trim() : "";
            var digest = a.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String ? dg.GetString() : null;
            return Available = new Release(tag!, notes, a.GetProperty("browser_download_url").GetString()!, a.GetProperty("size").GetInt64(), digest);
        }
        Log.Warn($"업데이트 {tag}: 설치 파일이 없음");
        return Available = null;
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
            if (new FileInfo(part).Length != r.Size) throw new IOException("크기가 다름");
            // GitHub 가 주는 sha256 과 맞춰 본다 (깨졌거나 바뀐 파일은 안 깐다)
            if (r.Digest is { } dgs && dgs.StartsWith("sha256:"))
            {
                await using var fs = File.OpenRead(part);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
                if (hash != dgs[7..].ToLowerInvariant()) throw new IOException("해시가 다름");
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
        Version.TryParse(a, out var va) && Version.TryParse(b, out var vb) && va > vb;
}
