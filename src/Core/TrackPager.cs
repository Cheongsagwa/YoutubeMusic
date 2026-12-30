namespace OneMusic.Core;

/// <summary>
/// 긴 곡 목록(100곡 넘는 플레이리스트 · 보관함 노래)을 묶음씩 이어 받는다.
/// 상세 화면(스크롤)과 재생기(목록 끝에 다다를 때)가 같은 것을 함께 써서 같은 묶음을 두 번 받지 않는다
/// </summary>
public sealed class TrackPager
{
    private readonly string? _thumb;
    private readonly Func<string, string?, Task<(List<Track> Tracks, string? Next)>> _fetch;
    private Task<List<Track>>? _running;
    public string? Token { get; private set; }
    public bool HasMore => Token != null;
    /// <summary>받다가 실패해서 뒤가 잘렸는지 (목록 전체가 있어야 하는 수정에서 본다)</summary>
    public bool Failed { get; private set; }
    /// <summary>새 묶음을 받으면 (화면 줄 · 재생 목록에 붙인다)</summary>
    public event Action<List<Track>>? Loaded;

    /// <param name="fetch">묶음을 받는 곳 (검사할 때 바꿔 끼운다)</param>
    internal TrackPager(string? token, string? thumb = null, Func<string, string?, Task<(List<Track> Tracks, string? Next)>>? fetch = null)
    {
        _fetch = fetch ?? ((t, art) => InnerTube.Instance.MoreTracks(t, art));
        Token = token;
        _thumb = thumb;
    }

    /// <summary>다음 묶음 — 받는 중이면 그 결과를 같이 기다린다</summary>
    public Task<List<Track>> Next()
    {
        if (_running is { IsCompleted: false } running) return running;
        return _running = Load();
    }

    private async Task<List<Track>> Load()
    {
        if (Token is not { } token) return new();
        try
        {
            var (list, next) = await _fetch(token, _thumb);
            Token = list.Count > 0 ? next : null;
            if (list.Count > 0) Loaded?.Invoke(list);
            return list;
        }
        catch (Exception e)
        {
            Log.Warn($"곡 목록 이어 받기 실패: {e.Message}");
            Token = null;
            Failed = true;
            return new();
        }
    }
}
