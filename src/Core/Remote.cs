using System.IO.Pipes;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace OneMusic.Core;

/// <summary>
/// 같은 PC 의 다른 앱이 내 재생목록 · 대기열을 보고 고른 곡을 트는 통로 — 네임드 파이프, 한 줄에 JSON 하나.
/// 파이프는 배경에서 읽고 쓰고, 재생기 · TrackPager 를 만지는 요청 처리는 화면 스레드에서 한다.
/// ⚠️ 재생목록 · 곡 이름과 계정 정보는 로그에 남기지 않는다. 여기서 난 오류는 답(error)으로만 나가고 앱은 그대로 돈다
/// </summary>
internal sealed class Remote : IDisposable
{
#if DEBUG
    internal const string PipeName = "OneMusic-remote-dev";
#else
    internal const string PipeName = "OneMusic-remote";
#endif
    internal const int Clients = 2, MaxLine = 4096, Page = 100, Keep = 3;
    /// <summary>대기열은 지금 곡 앞뒤로 이만큼만 보낸다</summary>
    internal const int Before = 50, After = 150;

    /// <summary>YouTube · 재생기로 가는 곳 (검사할 때 바꿔 끼운다)</summary>
    internal sealed class Source
    {
        public Func<bool> LoggedIn = () => Auth.IsLoggedIn && !InnerTube.Instance.LoggedOut;
        public Func<CancellationToken, Task<List<Shelf>>> Lists = ct => InnerTube.Instance.BrowseShelves("FEmusic_liked_playlists", ct, strict: true);
        public Func<string, CancellationToken, Task<PageData>> Open = (id, ct) => InnerTube.Instance.BrowsePage(id, ct, strict: true);
        public Func<PageData, TrackPager> Pager = page => new TrackPager(page.TracksContinuation, page.Thumb);
        public Action<List<Track>, int, PageData, TrackPager, bool, string> Play = PlayNow;
        public Func<PlayerService> Player = () => PlayerService.Instance;
        public Action<int> Jump = index => _ = PlayerService.Instance.PlayAt(index);
        public TimeSpan Timeout = TimeSpan.FromSeconds(15);
    }

    /// <summary>답으로 나가는 실패 (login · gone · net · bad)</summary>
    private sealed class Fail(string error) : Exception(error);

    /// <summary>열어 본 재생목록 — 앱 화면처럼 같은 곡은 한 줄. 재생기가 이어 받은 곡도 여기 붙는다</summary>
    private sealed class Held
    {
        public readonly string Id;
        public readonly PageData Page;
        public readonly TrackPager Pager;
        public readonly List<Track> Tracks = new();
        private readonly HashSet<string> _known = new();

        public Held(string id, PageData page, TrackPager pager)
        {
            (Id, Page, Pager) = (id, page, pager);
            Add(page.Tracks);
            pager.Loaded += Add;
        }

        private void Add(List<Track> add) => Tracks.AddRange(add.Where(t => _known.Add(t.VideoId)));
        public void Drop() => Pager.Loaded -= Add;
    }

    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static Remote? _app;

    private readonly string _pipe;
    private readonly DispatcherQueue _ui;
    private readonly Source _src;
    private readonly CancellationTokenSource _stop = new();
    /// <summary>최근 것이 앞 (화면 스레드에서만)</summary>
    private readonly List<Held> _held = new();

    internal static void Start(DispatcherQueue ui)
    {
        try { _app ??= new Remote(PipeName, ui, new Source()); }
        catch (Exception e) { Log.Warn($"원격 통로 시작 실패: {e.GetType().Name}"); }
    }

    internal static void Stop()
    {
        _app?.Dispose();
        _app = null;
    }

    internal Remote(string pipe, DispatcherQueue ui, Source src)
    {
        (_pipe, _ui, _src) = (pipe, ui, src);
        for (var i = 0; i < Clients; i++) _ = Task.Run(Serve);
    }

    public void Dispose() => _stop.Cancel();

    // ── 파이프 (배경) ──

    private async Task Serve()
    {
        var ct = _stop.Token;
        var warned = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_pipe, PipeDirection.InOut, Clients, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct);
                warned = false;
                await Talk(pipe, ct);
            }
            catch (Exception e)
            {
                if (ct.IsCancellationRequested) return;
                // 앞에 켜져 있던 앱이 아직 파이프를 쥐고 있을 수 있다 → 잠깐 뒤 다시
                if (!warned) Log.Warn($"원격 통로 다시 여는 중: {e.GetType().Name}");
                warned = true;
                try { await Task.Delay(500, ct); } catch { return; }
            }
        }
    }

    /// <summary>한 줄 받고 한 줄 답한다. 끊기거나, 너무 길거나, JSON 이 아니면 돌아간다 (연결을 끊는다)</summary>
    private async Task Talk(Stream pipe, CancellationToken ct)
    {
        var buffer = new byte[MaxLine + 1];
        var have = 0;
        while (true)
        {
            int end;
            while ((end = Array.IndexOf(buffer, (byte)'\n', 0, have)) < 0)
            {
                if (have == buffer.Length) return;
                int got;
                try { got = await pipe.ReadAsync(buffer.AsMemory(have), ct); }
                catch (IOException) { return; }
                if (got == 0) return;
                have += got;
            }
            JsonObject? ask;
            try
            {
                ask = JsonNode.Parse(buffer.AsSpan(0, end)) as JsonObject;
                _ = ask?.Count; // 같은 이름이 두 번 있으면 여기서 걸린다
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) { return; }
            if (ask == null) return;
            have -= end + 1;
            Array.Copy(buffer, end + 1, buffer, 0, have);

            var answer = Encoding.UTF8.GetBytes((await OnUi(ask, ct)).ToJsonString(Plain) + "\n");
            // 받지 않는 상대를 끝없이 기다리지 않는다
            using var write = CancellationTokenSource.CreateLinkedTokenSource(ct);
            write.CancelAfter(TimeSpan.FromSeconds(15));
            try { await pipe.WriteAsync(answer, write.Token); }
            catch (Exception e) when (e is IOException || e is OperationCanceledException && !ct.IsCancellationRequested) { return; }
        }
    }

    // ── 요청 처리 (화면 스레드) ──

    private Task<JsonObject> OnUi(JsonObject ask, CancellationToken ct)
    {
        var done = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_ui.TryEnqueue(async () => done.TrySetResult(await Answer(ask)))) done.TrySetCanceled();
        return done.Task.WaitAsync(ct);
    }

    private async Task<JsonObject> Answer(JsonObject ask)
    {
        var answer = new JsonObject { ["n"] = ask["n"]?.DeepClone(), ["ok"] = true };
        // 시간이 넘으면 뒤늦게 틀지도 않는다 (모든 기다림이 이 표를 본다)
        using var time = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        time.CancelAfter(_src.Timeout);
        string error;
        var queue = false; // 대기열은 로그아웃 상태에서도 된다
        try
        {
            var what = Text(ask, "do");
            queue = what is "queue" or "jump";
            switch (what)
            {
                case "lists": await Lists(answer, time.Token); break;
                case "tracks": await Tracks(ask, answer, time.Token); break;
                case "play": await Play(ask, time.Token); break;
                case "queue": Queue(ask, answer); break;
                case "jump": Jump(ask); break;
                default: throw new Fail("bad");
            }
            return answer;
        }
        catch (Fail e) { error = e.Message; }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound) { error = "gone"; }
        catch (Exception e)
        {
            if (e is not (HttpRequestException or OperationCanceledException)) Log.Warn($"원격 요청 실패: {e.GetType().Name}");
            error = "net";
        }
        // 받아 보니 로그인이 풀려 있으면 빈 목록 · 없는 목록처럼 보인다
        if (!queue && error is "gone" or "net" && !_src.LoggedIn()) error = "login";
        return new JsonObject { ["n"] = ask["n"]?.DeepClone(), ["ok"] = false, ["error"] = error };
    }

    private static string Text(JsonObject ask, string name) =>
        ask[name] is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 ? s : throw new Fail("bad");
    private static int Number(JsonObject ask, string name) =>
        ask[name] is JsonValue v && v.TryGetValue(out int i) && i >= 0 ? i : throw new Fail("bad");
    private static bool Flag(JsonObject ask, string name) =>
        ask[name] is not { } node ? false : node is JsonValue v && v.TryGetValue(out bool b) ? b : throw new Fail("bad");

    private static bool IsList(string id) =>
        id.Length > 2 && id.StartsWith("VL", StringComparison.Ordinal) && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    private static string ListOf(JsonObject ask) => Text(ask, "list") is var id && IsList(id) ? id : throw new Fail("bad");

    private void NeedLogin()
    {
        if (!_src.LoggedIn()) throw new Fail("login");
    }

    private async Task Lists(JsonObject answer, CancellationToken ct)
    {
        NeedLogin();
        var shelves = await _src.Lists(ct).WaitAsync(ct);
        NeedLogin();
        var lists = new JsonArray();
        var seen = new HashSet<string>();
        foreach (var c in shelves.SelectMany(s => s.Items))
        {
            var id = c.BrowseId is { } b && IsList(b) ? b : c.PlaylistId is { Length: > 0 } p ? "VL" + p : null;
            if (id == null || !IsList(id) || !seen.Add(id)) continue;
            lists.Add((JsonNode)new JsonObject { ["id"] = id, ["title"] = c.Title, ["sub"] = c.Subtitle, ["art"] = Fmt.Thumb(c.Thumb, 240) });
        }
        answer["lists"] = lists;
    }

    private async Task Tracks(JsonObject ask, JsonObject answer, CancellationToken ct)
    {
        var id = ListOf(ask);
        var from = Number(ask, "from");
        NeedLogin();
        var held = await Get(id, fresh: from == 0, ct);
        await Fill(held, () => held.Tracks.Count - from >= Page, ct);
        // 이어 받다 실패했으면 '더 없음' 으로 보이지 않게 — 줄 것이 있으면 주고, 다음 요청 때 새로 받는다
        if (held.Pager.Failed && held.Tracks.Count <= from) throw new Fail("net");
        var tracks = new JsonArray();
        foreach (var t in held.Tracks.Skip(from).Take(Page))
            tracks.Add((JsonNode)Song(t));
        answer["title"] = held.Page.Title;
        answer["from"] = from;
        answer["more"] = held.Tracks.Count - from > Page || held.Pager.HasMore || held.Pager.Failed;
        answer["tracks"] = tracks;
    }

    private async Task Play(JsonObject ask, CancellationToken ct)
    {
        var id = ListOf(ask);
        var shuffle = Flag(ask, "shuffle");
        int index = 0;
        string song = "";
        if (!shuffle) (index, song) = (Number(ask, "index"), Text(ask, "id"));
        NeedLogin();
        var held = await Get(id, fresh: false, ct);
        List<Track> list;
        if (shuffle)
        {
            list = held.Tracks.OrderBy(_ => Random.Shared.Next()).ToList();
            index = 0;
        }
        else
        {
            // 자리를 먼저 보고, 다르면 그 곡이 나올 때까지 이어 받는다
            int Find() => index < held.Tracks.Count && held.Tracks[index].VideoId == song ? index : held.Tracks.FindIndex(t => t.VideoId == song);
            await Fill(held, () => Find() >= 0, ct);
            index = Find();
            if (index < 0) throw new Fail(held.Pager.Failed ? "net" : "gone");
            list = held.Tracks.ToList();
        }
        if (list.Count == 0) throw new Fail("gone");
        ct.ThrowIfCancellationRequested();
        _src.Play(list, index, held.Page, held.Pager, shuffle, id);
    }

    private static JsonObject Song(Track t) => new()
    {
        ["id"] = t.VideoId, ["title"] = t.Title, ["artist"] = t.Artist, ["art"] = Fmt.Thumb(t.Thumb, 120), ["sec"] = t.DurationSec,
    };

    /// <summary>
    /// 지금 대기열 — PlayerView 의 '다음 트랙' 과 같은 곡과 순서. 들고 있는 것만 주고 더 받지 않는다.
    /// 상대가 몇 초마다 물으므로, 보낸 rev 가 지금과 같으면 곡 없이 짧게 답한다
    /// </summary>
    private void Queue(JsonObject ask, JsonObject answer)
    {
        var last = ask["rev"] == null ? "" : ask["rev"] is JsonValue v && v.TryGetValue(out string? s) ? s : throw new Fail("bad");
        var p = _src.Player();
        var (title, index, start, total, auto) = ("", -1, 0, 0, (int?)null);
        var songs = new List<Track>();
        if (p.Current is { } current)
        {
            index = p.Index;
            title = p.QueueTitle ?? $"{current.Title} 믹스";
            // 반복 · 자동재생 끔 때문에 지금 곡이 끝 밖에 있어도 지금 곡까지는 준다
            total = Math.Max(p.QueueEnd, index + 1);
            start = Math.Max(0, index - Before);
            songs = p.Queue.GetRange(start, Math.Min(total, index + After + 1) - start);
            if (p.ShowAutoplayToggle && p.AutoStart < total) auto = p.AutoStart;
        }
        // 바뀜을 이벤트로 세지 않고 내용으로 본다 → 빠뜨린 이벤트가 있어도 맞다
        var all = string.Join('\n', songs.Select(t => t.VideoId).Prepend($"{index} {start} {total} {auto} {title}"));
        var rev = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(all)))[..12].ToLowerInvariant();
        answer["rev"] = rev;
        if (last == rev)
        {
            answer["same"] = true;
            return;
        }
        answer["title"] = title;
        answer["index"] = index;
        answer["start"] = start;
        answer["total"] = total;
        answer["auto"] = auto;
        answer["tracks"] = new JsonArray(songs.Select(t => (JsonNode)Song(t)).ToArray());
    }

    /// <summary>대기열은 그대로 두고 그 자리로 간다. 그 사이 순서가 바뀌었으면 같은 곡 중 가장 가까운 자리로</summary>
    private void Jump(JsonObject ask)
    {
        var (index, song) = (Number(ask, "index"), Text(ask, "id"));
        var p = _src.Player();
        if (index >= p.Queue.Count || p.Queue[index].VideoId != song)
            index = Enumerable.Range(0, p.QueueEnd).Where(i => p.Queue[i].VideoId == song).OrderBy(i => Math.Abs((long)i - index)).FirstOrDefault(-1);
        if (index < 0 || index >= p.QueueEnd) throw new Fail("gone");
        _src.Jump(index);
    }

    /// <summary>들고 있는 목록, 없거나 이어 받기가 끊긴 것이면 새로</summary>
    private async Task<Held> Get(string id, bool fresh, CancellationToken ct)
    {
        var held = _held.Find(h => h.Id == id);
        if (fresh || held == null || held.Pager.Failed)
        {
            var page = await _src.Open(id, ct).WaitAsync(ct);
            // 없는 재생목록은 오류가 아니라 빈 화면으로 온다
            if (page.Title.Length == 0 && page.Tracks.Count == 0) throw new Fail("gone");
            held = new Held(id, page, _src.Pager(page));
        }
        foreach (var old in _held.Where(h => h.Id == id && h != held).ToList())
        {
            old.Drop();
            _held.Remove(old);
        }
        _held.Remove(held);
        _held.Insert(0, held);
        while (_held.Count > Keep)
        {
            _held[^1].Drop();
            _held.RemoveAt(_held.Count - 1);
        }
        return held;
    }

    private static async Task Fill(Held held, Func<bool> enough, CancellationToken ct)
    {
        while (!enough() && held.Pager.HasMore) await held.Pager.Next().WaitAsync(ct);
    }

    /// <summary>DetailView.PlayFrom 과 같게 — 대기열 · 자동재생 · 재생 중 표시가 앱에서 누른 것과 같아진다. 끝나기를 기다리지 않는다</summary>
    private static void PlayNow(List<Track> list, int index, PageData page, TrackPager pager, bool shuffle, string id)
    {
        var automix = page.AudioPlaylistId is { } pl ? "RDAMPL" + pl : null;
        _ = PlayerService.Instance.PlayList(list, index, page.Title, automix, null, pager, shuffle, new[] { page.AudioPlaylistId, id });
    }
}
