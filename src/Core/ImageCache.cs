using System.Net;

namespace OneMusic.Core;

/// <summary>
/// 앨범아트 바이트 캐시 — 재생 바 · 재생 화면 · 앰비언트 빛이 같은 그림을 각자 다시 받지 않게,
/// 그리고 다음 곡 아트를 미리 받아 둬서 곡이 바뀌면 바로 보이게. 최근 48장만 들고 있는다(대략 10MB 안쪽).
/// </summary>
public static class ImageCache
{
    private static readonly HttpClient Http = new(Net.Handler())
    { Timeout = TimeSpan.FromSeconds(20) };

    private static readonly Dictionary<string, Task<byte[]>> Items = new();
    private static readonly LinkedList<string> Order = new();
    private const int Max = 48;

    public static Task<byte[]> Get(string url)
    {
        lock (Items)
        {
            if (Items.TryGetValue(url, out var t) && !t.IsFaulted && !t.IsCanceled)
            {
                Order.Remove(url);
                Order.AddFirst(url);
                return t;
            }
            var task = Task.Run(() => Load(url));
            Items[url] = task;
            Order.Remove(url);
            Order.AddFirst(url);
            while (Order.Count > Max)
            {
                Items.Remove(Order.Last!.Value);
                Order.RemoveLast();
            }
            return task;
        }
    }

    /// <summary>메모리에 들고 있지 않고 디스크에만 남긴다 (댓글 GIF — 하나가 1MB 를 넘기도 해서 앨범아트를 밀어낸다)</summary>
    internal static Task<byte[]> FromDisk(string url) => Task.Run(() => Load(url));

    /// <summary>미리 받아 두기 (실패해도 조용히)</summary>
    internal static volatile bool Paused;
    private static readonly SemaphoreSlim Network = new(6);
    private static int _writes;
    private static readonly string DirectoryPath = IOPath.Combine(Log.AppDataDir, "cache", "art");
    private static async Task<byte[]> Load(string url)
    {
        var path = IOPath.Combine(DirectoryPath, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url))));
        try
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length is > 0 and <= 2097152 && file.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-7))
                return await File.ReadAllBytesAsync(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        await Network.WaitAsync();
        byte[] data;
        try { data = await Http.GetByteArrayAsync(url); }
        finally { Network.Release(); }
        if (data.Length is > 0 and <= 2097152)
            _ = Task.Run(() => Store(path, data));
        return data;
    }

    private static void Store(string path, byte[] data)
    {
        var tmp = path + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, true);
            if (Interlocked.Increment(ref _writes) % 32 != 1) return;
            long total = 0;
            foreach (var f in new DirectoryInfo(DirectoryPath).GetFiles().OrderByDescending(x => x.LastWriteTimeUtc))
            {
                if (f.Extension == ".tmp") continue;
                if (f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7) || (total += f.Length) > (64L << 20))
                    f.Delete();
            }
        }
        catch { try { File.Delete(tmp); } catch { } }
    }

    public static void Prefetch(string? url)
    {
        if (Paused || string.IsNullOrEmpty(url)) return;
        _ = Get(url).ContinueWith(_ => { }, TaskContinuationOptions.ExecuteSynchronously);
    }
}
