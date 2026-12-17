using System.Text.Json;
namespace OneMusic.Core;

internal static class HomeCache
{
    private static readonly object Gate = new();
    private static readonly string Path = IOPath.Combine(Log.AppDataDir, "home-preview.json");
    private record Snapshot(string Key, List<Shelf> Rows);
    public static string? Key() => Auth.Sapisid is { Length: > 0 } value
        ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value))) : null;

    public static Task<List<Shelf>?> Read(string key) => Task.Run<List<Shelf>?>(() =>
    {
        try
        {
            var f = new FileInfo(Path);
            if (!f.Exists || f.Length > 524288 || f.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-24)) return null;
            var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllBytes(Path));
            return snapshot?.Key == key ? snapshot.Rows : null;
        }
        catch { return null; }
    });

    public static void Save(string key, List<Shelf> rows)
    {
        var copy = rows.Where(r => r.Items.Count != 0 || r.Tracks?.Count > 0).Take(2)
            .Select(r => new Shelf(r.Title, r.Items.Take(12).Select(c => c with { Menu = null }).ToList(),
                r.Tracks?.Take(12).ToList()) { Grid = r.Grid, List = r.List }).ToList();
        if (copy.Count == 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new Snapshot(key, copy));
                if (bytes.Length > 524288) return;
                lock (Gate)
                {
                    if (Key() != key) return;
                    File.WriteAllBytes(Path + ".tmp", bytes);
                    File.Move(Path + ".tmp", Path, true);
                }
            }
            catch { }
        });
    }

    public static void Clear()
    {
        lock (Gate) try { File.Delete(Path); File.Delete(Path + ".tmp"); } catch { }
    }
}
