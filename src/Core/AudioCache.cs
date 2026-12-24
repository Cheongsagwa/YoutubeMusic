namespace OneMusic.Core;

/// <summary>
/// 들었던 곡 오디오를 디스크에 남겨 두는 캐시 — %LocalAppData%\OneMusic\cache\audio\곡ID.m4a (Opus 는 .webm).
/// 같은 곡을 다시 틀면 yt-dlp · 인터넷 없이 바로 연다. 상한(설정 CacheLimitMB)을 넘으면 오래 안 들은 곡부터 지운다.
/// 오프라인 저장(Offline)과는 따로 — 오프라인 곡은 지우지 않고, 이 캐시는 언제든 지워져도 된다
/// </summary>
public static class AudioCache
{
    private static readonly string Dir = IOPath.Combine(Log.AppDataDir, "cache", "audio");
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>고를 수 있는 상한 (MB, 0 = 끔)</summary>
    public static readonly int[] Limits = [0, 512, 1024, 2048, 5120, 10240];

    public static string LimitLabel(int mb) => mb <= 0 ? "끔" : mb >= 1024 ? $"{mb / 1024.0:0.#}GB" : $"{mb}MB";

    // 음질마다 파일을 따로 둔다 — 낮은 음질 캐시가 높은 음질을 가로막지 않게. 앞에 있을수록 먼저 쓴다.
    // .hq.m4a 는 774 를 받기 전(2.5.8 까지)의 141 캐시: 774 가 있는 곡일 수 있어서 높은 음질로는 치지 않고, 새로 못 받을 때만 쓴다
    private const string Old141 = ".hq.m4a";
    private static readonly (string Tag, string Ext)[] High = [("774", ".webm"), ("141", ".aac.m4a")];
    private static readonly (string Tag, string Ext)[] All = [.. High, ("141", Old141), ("140", ".m4a")];

    private static string PathOf(string videoId, string ext) => IOPath.Combine(Dir, videoId + ext);

    private static IEnumerable<FileInfo> Files() =>
        new DirectoryInfo(Dir).EnumerateFiles().Where(f => f.Extension is ".m4a" or ".webm");

    /// <summary>캐시에 있으면 오디오와 itag (최근에 쓴 것으로 표시), 없으면 null. hqOnly 면 높은 음질 캐시만 본다</summary>
    internal static Task<(AudioFile Bytes, string Tag)?> Read(string videoId, bool hqOnly) => Read(videoId, hqOnly ? High : All);

    /// <summary>AAC 256k 만 (파일로 내려받을 때)</summary>
    internal static Task<(AudioFile Bytes, string Tag)?> ReadAac(string videoId) => Read(videoId, All.Where(x => x.Tag == "141"));

    private static async Task<(AudioFile Bytes, string Tag)?> Read(string videoId, IEnumerable<(string Tag, string Ext)> kinds)
    {
        if (Settings.Current.CacheLimitMB <= 0) return null;
        var (tag, ext) = kinds.FirstOrDefault(k => File.Exists(PathOf(videoId, k.Ext)));
        if (ext == null) return null;
        var path = PathOf(videoId, ext);
        try
        {
            var bytes = await AudioFile.Open(path);
            // 오래 안 들은 곡부터 지우려고 마지막으로 쓴 때를 남긴다
            try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch { }
            return (bytes, tag);
        }
        catch (Exception e)
        {
            Log.Warn($"캐시 읽기 실패 {videoId}: {e.Message}");
            return null;
        }
    }

    /// <summary>다 받은 곡을 뒤에서 저장하고 상한에 맞춰 정리한다</summary>
    private static long _total = -1;
    internal static void Write(string videoId, AudioFile bytes, string tag) => _ = Task.Run(async () =>
    {
        await Gate.WaitAsync();
        string? tmp = null;
        try
        {
            var limit = (long)Settings.Current.CacheLimitMB << 20;
            if (limit <= 0 || bytes.Length > limit) return;
            Directory.CreateDirectory(Dir);
            var path = PathOf(videoId, All.First(k => k.Tag == tag).Ext);
            tmp = path + ".tmp";
            var previous = File.Exists(path) ? new FileInfo(path).Length : 0;
            using (var source = bytes.Stream())
            await using (var target = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
                await source.CopyToAsync(target);

            File.Move(tmp, path, true);
            if (_total >= 0) _total += bytes.Length - previous;
            File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
            var old = new FileInfo(PathOf(videoId, Old141));
            if (tag != "140" && old.Exists)
            {
                var length = old.Length;
                // 재생 중이라 못 지우면 상한 정리 때 지워진다
                try { old.Delete(); if (_total >= 0) _total -= length; } catch { }
            }
            Trim(limit);
        }
        catch (Exception e)
        {
            _total = -1;
            if (tmp != null) try { File.Delete(tmp); } catch { }
            Log.Warn($"캐시 저장 실패 {videoId}: {e.Message}");
        }
        finally { Gate.Release(); }
    });

    /// <summary>상한을 넘으면 오래 안 들은 곡부터 지운다</summary>
    private static void Trim(long limit)
    {
        if (_total >= 0 && _total <= limit) return;
        var files = Files().ToList();
        _total = files.Sum(f => f.Length);
        if (_total <= limit) return;
        long target = limit - limit / 20;
        foreach (var f in files.OrderBy(f => f.LastAccessTimeUtc))
        {
            if (_total <= target) break;
            try { var length = f.Length; f.Delete(); _total -= length; } catch { }
        }
    }

    /// <summary>재생기가 못 여는(깨진) 캐시를 지운다 — 남겨 두면 그 곡은 틀 때마다 한 번 실패하고 시작한다</summary>
    internal static async Task Remove(string videoId)
    {
        await Gate.WaitAsync();
        try
        {
            _total = -1;
            foreach (var (_, ext) in All) File.Delete(PathOf(videoId, ext));
            Log.Info($"깨진 캐시 지움 {videoId}");
        }
        catch (Exception e) { Log.Warn($"깨진 캐시 지우기 실패 {videoId}: {e.Message}"); }
        finally { Gate.Release(); }
    }

    /// <summary>지금 캐시 크기 (바이트)</summary>
    public static long Size()
    {
        try { return Directory.Exists(Dir) ? Files().Sum(f => f.Length) : 0; }
        catch { return 0; }
    }

    public static async Task SetLimit(int mb)
    {
        Settings.Current.CacheLimitMB = mb;
        Settings.Current.Save();
        await Gate.WaitAsync();
        try
        {
            _total = -1;
            if (!Directory.Exists(Dir)) return;
            if (mb <= 0) Clear();
            else Trim((long)mb << 20);
        }
        finally { Gate.Release(); }
    }

    public static void Clear()
    {
        _total = -1;
        try { if (Directory.Exists(Dir)) foreach (var f in Directory.GetFiles(Dir)) File.Delete(f); }
        catch (Exception e) { Log.Warn($"캐시 비우기 실패: {e.Message}"); }
    }

    public static async Task ClearAsync()
    {
        await Gate.WaitAsync();
        try { await Task.Run(Clear); }
        finally { Gate.Release(); }
    }

    public static string SizeLabel(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0}GB" : $"{bytes / (double)(1 << 20):0}MB";
}
