using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace OneMusic.Core;

/// <summary>
/// 앱 안 업데이트 — GitHub 저장소의 최신 릴리스(태그 vX.Y.Z, 자산 YouTubeMusicSetup.exe)를 본다.
/// 새 버전이면 조용히 받아 두고, 앱을 끌 때 설치 프로그램을 --update 로 띄워 창 없이 깐다
/// (계정 메뉴 '업데이트하고 다시 시작' 이면 바로 깔고 다시 켠다).
/// 설치판(install.json 이 옆에 있는 exe)에서만 — 개발판 · publish 폴더에서는 아무것도 안 한다
/// </summary>
public static class Updater
{
    private const string Api = "https://api.github.com/repos/Cheongsagwa/YoutubeMusic/releases/latest";
    private const string AssetName = "YouTubeMusicSetup.exe";
    private static readonly HttpClient Http = new(Net.Handler()) { Timeout = TimeSpan.FromMinutes(10) };
    private static string Dir => IOPath.Combine(Log.AppDataDir, "update");

    /// <summary>받아 둔 새 버전 (없으면 null)</summary>
    public static string? ReadyVersion { get; private set; }
    private static string? _readyPath;
    private static bool _busy;

    public static string Current { get; } = typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    private static bool Installed => File.Exists(IOPath.Combine(AppContext.BaseDirectory, "install.json"));

    /// <summary>켜고 30초 뒤 한 번, 그 뒤 6시간마다</summary>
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
            await Check();
            await Task.Delay(TimeSpan.FromHours(6));
        }
    }

    /// <summary>지금 버전 이하의 받아 둔 파일은 지운다 (이미 깔렸거나 쓸모없는 것)</summary>
    private static void CleanOld()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in Directory.GetFiles(Dir))
            {
                var v = IOPath.GetFileNameWithoutExtension(f).Split('-').LastOrDefault();
                if (f.EndsWith(".part") || !Newer(v, Current)) File.Delete(f);
            }
        }
        catch { }
    }

    private static async Task Check()
    {
        if (_busy || ReadyVersion != null) return;
        _busy = true;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, Api);
            req.Headers.UserAgent.ParseAdd("OneMusic-Updater");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var res = await Http.SendAsync(req);
            if (!res.IsSuccessStatusCode) { Log.Info($"업데이트 확인: {(int)res.StatusCode}"); return; }
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            var tag = root.GetProperty("tag_name").GetString()?.TrimStart('v', 'V');
            if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return;
            if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return;
            if (!Newer(tag, Current)) return;

            JsonElement? asset = null;
            foreach (var a in root.GetProperty("assets").EnumerateArray())
                if (a.GetProperty("name").GetString() == AssetName) { asset = a; break; }
            if (asset is not { } at) { Log.Warn($"업데이트 {tag}: 설치 파일이 없음"); return; }
            var url = at.GetProperty("browser_download_url").GetString()!;
            var size = at.GetProperty("size").GetInt64();
            var digest = at.TryGetProperty("digest", out var dg) && dg.ValueKind == JsonValueKind.String ? dg.GetString() : null;

            Directory.CreateDirectory(Dir);
            var path = IOPath.Combine(Dir, $"YouTubeMusicSetup-{tag}.exe");
            if (!File.Exists(path) || new FileInfo(path).Length != size)
            {
                Log.Info($"업데이트 {tag} 받는 중 ({size / 1024 / 1024} MB)");
                var part = path + ".part";
                using (var dl = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                {
                    dl.EnsureSuccessStatusCode();
                    await using var src = await dl.Content.ReadAsStreamAsync();
                    await using var dst = File.Create(part);
                    await src.CopyToAsync(dst);
                }
                if (new FileInfo(part).Length != size) { File.Delete(part); Log.Warn("업데이트: 크기가 다름"); return; }
                File.Move(part, path, true);
            }
            // GitHub 가 주는 sha256 이 있으면 맞춰 본다 (깨졌거나 바뀐 파일은 안 깐다)
            if (digest is { } dgs && dgs.StartsWith("sha256:"))
            {
                await using var fs = File.OpenRead(path);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
                if (hash != dgs[7..].ToLowerInvariant()) { fs.Close(); File.Delete(path); Log.Warn("업데이트: 해시가 다름 → 지움"); return; }
            }
            _readyPath = path;
            ReadyVersion = tag;
            Log.Info($"업데이트 {tag} 준비됨 — 앱을 끄면 깔린다");
        }
        catch (Exception e) { Log.Warn($"업데이트 확인 실패: {e.Message}"); }
        finally { _busy = false; }
    }

    /// <summary>받아 둔 설치 프로그램을 띄운다 — 이 앱이 꺼지길 기다렸다가 창 없이 깐다 (restart 면 깐 뒤 다시 켠다)</summary>
    public static bool Apply(bool restart)
    {
        if (_readyPath == null || !File.Exists(_readyPath)) return false;
        try
        {
            var args = $"--update --pid {Environment.ProcessId}" + (restart ? " --restart" : "");
            Process.Start(new ProcessStartInfo(_readyPath, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Dir });
            Log.Info($"업데이트 {ReadyVersion} 설치 시작{(restart ? " (다시 켬)" : "")}");
            _readyPath = null;
            return true;
        }
        catch (Exception e) { Log.Warn($"업데이트 설치 실패: {e.Message}"); return false; }
    }

    /// <summary>a 가 b 보다 새 버전인가 (숫자 세 칸 비교)</summary>
    private static bool Newer(string? a, string b) =>
        Version.TryParse(a, out var va) && Version.TryParse(b, out var vb) && va > vb;
}
