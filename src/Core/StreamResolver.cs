using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;

namespace OneMusic.Core;

/// <summary>
/// 곡 ID → 실제 오디오 스트림 주소. yt-dlp 로 뽑는다
/// (YouTube 가 막는 방식을 바꿔도 가장 빨리 대응하는 도구. 처음 필요할 때 한 번 내려받는다).
/// YoutubeExplode 도 써 봤지만 주소는 빨리 주는데 재생 몇 초 만에 끊기는 주소(서명 처리 문제)라 뺐다.
/// 대신 다음 곡 주소를 미리 받아 둬서 곡이 바뀔 때는 바로 시작된다.
/// </summary>
public sealed class StreamResolver
{
    // Instance의 필드 초기화에서 읽으므로 경로를 먼저 정해야 한다.
    private static readonly string LoudnessFile = IOPath.Combine(Log.AppDataDir, "loudness.json");
    public static StreamResolver Instance { get; } = new();
    internal const string FromCache = "디스크 캐시";
    internal string SourceFor(string id) { lock (_quality) return _quality.GetValueOrDefault(id).Source ?? "-"; }

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(3) };
    private readonly Dictionary<string, (string Url, DateTime At)> _cache = new();
    /// <summary>
    /// yt-dlp 는 '폴더판'(yt-dlp_win.zip)을 쓴다 — 한 파일판(yt-dlp.exe)은 실행할 때마다 자기 자신을 임시 폴더에 풀어서 1초 넘게 더 걸린다.
    /// 폴더판을 못 받으면 한 파일판으로
    /// </summary>
    private static readonly string YtDlpDirExe = IOPath.Combine(Log.AppDataDir, "yt-dlp", "yt-dlp.exe");
    private static readonly string YtDlpOneFile = IOPath.Combine(Log.AppDataDir, "yt-dlp.exe");
    private static string YtDlpPath => File.Exists(YtDlpDirExe) ? YtDlpDirExe : YtDlpOneFile;
    private readonly SemaphoreSlim _ytdlpGate = new(1, 1);

    private readonly HttpClient _media = new(Net.Handler(TimeSpan.FromMinutes(5))) { Timeout = TimeSpan.FromMinutes(2) };
    private sealed class AudioJob
    {
        public readonly CancellationTokenSource Stop = new();
        public readonly TaskCompletionSource<ProgressiveBuffer?> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<AudioFile> Complete = null!;
        // Don't discard a shared transfer. A completed fallback may serve the same
        // track briefly, but must never disable high quality for another track.
        public long RetryHighAt;
        public bool Pinned;
        public int Players;
    }

    private readonly Dictionary<string, AudioJob> _audio = new();
    private readonly LinkedList<string> _recent = new();

    // _audio 잠금 안에서만 호출. 저장 요청과 실제 재생은 같은 전송을 이용한다.
    private AudioJob Acquire(string id, bool fresh, bool full)
    {
        if (!fresh && _audio.TryGetValue(id, out var existing) &&
            !existing.Complete.IsFaulted && !existing.Complete.IsCanceled &&
            (!existing.Complete.IsCompleted || !PremiumReady || Environment.TickCount64 < existing.RetryHighAt))
        {
            existing.Pinned |= full;
            if (_recent.Remove(id)) _recent.AddFirst(id);
            return existing;
        }
        _recent.Remove(id);
        var job = new AudioJob { Pinned = full };
        _audio[id] = job;
        job.Complete = Task.Run(() => Download(id, fresh, job, !fresh && !full));
        _ = FinishAudio(id, job);
        return job;
    }

    public async Task<byte[]> Audio(string videoId, bool fresh, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Task<AudioFile> task;
        lock (_audio) task = Acquire(videoId, fresh, true).Complete;
        return await (await task.WaitAsync(ct).ConfigureAwait(false)).Bytes().ConfigureAwait(false);
    }

    public async Task<Stream> OpenAudio(string id, bool fresh, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        AudioJob job;
        lock (_audio)
        {
            // 새로 고른 곡에 필요 없는 대기 중인 미리 받기만 중단한다.
            foreach (var (key, other) in _audio.ToArray())
                if (key != id) StopUnused(key, other);
            job = Acquire(id, fresh, false);
            job.Players++;
        }
        _ = WatchPlayback(id, job, ct);
        if (!job.Complete.IsCompleted && await job.Ready.Task.WaitAsync(ct).ConfigureAwait(false) is { } buffer
            && !job.Complete.IsCompleted) return buffer.Open();
        var data = await job.Complete.WaitAsync(ct).ConfigureAwait(false);
        return data.Stream();
    }

    internal void CancelPrefetch(string id)
    {
        lock (_audio)
            if (_audio.TryGetValue(id, out var job)) StopUnused(id, job);
    }

    private void StopUnused(string id, AudioJob job)
    {
        if (job.Pinned || job.Players != 0 || job.Complete.IsCompleted) return;
        if (_audio.GetValueOrDefault(id) == job) _audio.Remove(id);
        _ = job.Stop.CancelAsync();
    }

    private async Task WatchPlayback(string id, AudioJob job, CancellationToken ct)
    {
        try { await job.Complete.WaitAsync(ct).ConfigureAwait(false); }
        catch { /* OpenAudio 또는 스트림 읽기에서 처리 */ }
        lock (_audio)
        {
            job.Players--;
            StopUnused(id, job);
        }
    }

    private async Task FinishAudio(string id, AudioJob job)
    {
        try { await job.Complete.ConfigureAwait(false); }
        catch
        {
            if (job.Ready.Task.IsCompletedSuccessfully) job.Ready.Task.Result?.Fail();
        }
        job.Ready.TrySetResult(null);
        lock (_audio)
        {
            if (_audio.GetValueOrDefault(id) != job) return;
            if (!job.Complete.IsCompletedSuccessfully) { _audio.Remove(id); return; }
            _recent.AddFirst(id);
            if (_recent.Count <= 3) return;
            _audio.Remove(_recent.Last!.Value);
            _recent.RemoveLast();
        }
    }

    private readonly SemaphoreSlim _hoverGate = new(1, 1);

    /// <summary>
    /// 마우스를 곡 위에 잠깐(0.35초) 올려 두면 미리 받기 시작 — 누를 때 yt-dlp 를 기다리지 않게.
    /// 동시에 1곡까지만 (훑고 지나가며 yt-dlp 를 여러 개 띄우지 않게)
    /// </summary>
    public static void HoverPrefetch(UIElement el, Func<string?> videoId)
    {
        DispatcherQueueTimer? timer = null;
        el.PointerEntered += (_, _) =>
        {
            timer ??= DispatcherQueue.GetForCurrentThread().CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(350);
            timer.IsRepeating = false;
            timer.Tick -= Fire;
            timer.Tick += Fire;
            timer.Start();
        };
        el.PointerExited += (_, _) => timer?.Stop();
        el.PointerPressed += (_, _) => timer?.Stop();
        void Fire(DispatcherQueueTimer t, object o)
        {
            var id = videoId();
            if (string.IsNullOrEmpty(id)) return;
            lock (Instance._audio) if (Instance._audio.ContainsKey(id)) return;
            if (!Instance._hoverGate.Wait(0)) return;
            _ = Instance.PrefetchHover(id);
        }
    }

    /// <summary>다음 곡을 미리 받아 둔다 (곡이 바뀔 때 바로 시작되게)</summary>
    internal async Task<Stream> PrepareNext(string id)
    {
        Task<AudioFile> task;
        lock (_audio)
        {
            foreach (var (key, other) in _audio.ToArray())
                if (key != id) StopUnused(key, other);
            task = Acquire(id, false, false).Complete;
        }
        if (Settings.Current.Normalize) _ = Loudness(id);
        return (await task.ConfigureAwait(false)).Stream();
    }

    private async Task PrefetchHover(string videoId)
    {
        try
        {
            Task<AudioFile> audio;
            lock (_audio)
            {
                if (ImageCache.Paused || _audio.Values.Any(j => !j.Complete.IsCompleted)) return;
                audio = Acquire(videoId, false, false).Complete;
            }
            await audio.ConfigureAwait(false);
        }
        catch { /* 실제로 재생할 때 다시 시도 */ }
        finally { _hoverGate.Release(); }
    }

    /// <summary>
    /// 2MB 조각으로 나눠 동시에 6개씩 받는다.
    /// YouTube 는 큰 파일을 한 번에 달라고 하면 재생 속도 정도로 느리게 줘서, 30분 넘는 곡은 시간 안에 다 못 받았다
    /// </summary>
    private async Task<AudioFile> Download(string videoId, bool fresh, AudioJob job, bool progressive)
    {
        var ct = job.Stop.Token;
        ct.ThrowIfCancellationRequested();
        // 오프라인 저장한 곡이면 인터넷 없이
        if (!fresh && await Offline.Instance.Open(videoId) is { } saved)
        {
            job.RetryHighAt = long.MaxValue;
            var head = new byte[4];
            using (var file = saved.Stream()) await file.ReadExactlyAsync(head, ct);
            lock (_quality) _quality[videoId] = ("저장할 때 받은 음질", WebM.Is(head) ? "Opus · WebM" : "AAC · M4A", "오프라인 저장", null);
            return saved;
        }
        // 전에 들었던 곡이면 디스크 캐시에서 (yt-dlp · 인터넷 없이 바로)
        bool wantHigh = !fresh && PremiumReady;
        if (!fresh && await AudioCache.Read(videoId, wantHigh) is { } cached)
        {
            return Cached(cached, IsHigh(cached.Tag) ? long.MaxValue : 0);
        }
        AudioFile Cached((AudioFile Bytes, string Tag) c, long retryAt)
        {
            Log.Info($"오디오 캐시에서 {videoId}: {c.Bytes.Length / 1024} KB (itag {c.Tag})");
            job.RetryHighAt = retryAt;
            SetQuality(videoId, c.Tag, null);
            return c.Bytes;
        }
        ct.ThrowIfCancellationRequested();
        string? url = null;
        try { url = await Resolve(videoId, fresh, ct); }
        catch (Exception) when (wantHigh && !ct.IsCancellationRequested)
        {
            // 인터넷이 없거나 막혔으면 어떤 음질이든 캐시로
            if (await AudioCache.Read(videoId, false) is { } any) return Cached(any, Environment.TickCount64 + 120_000);
            throw;
        }
        ct.ThrowIfCancellationRequested();
        // 이번엔 높은 음질을 못 받았는데 예전에 받아 둔 256k 가 있으면 그게 낫다
        if (wantHigh && !IsHigh(AudioTag(url)) && await AudioCache.ReadAac(videoId) is { } old)
            return Cached(old, Environment.TickCount64 + 120_000);
        var sw = Stopwatch.StartNew();
        void Ready(ProgressiveBuffer buffer)
        {
            job.Ready.TrySetResult(buffer);
            Log.Info($"성능: 주소 확보 → 재생 버퍼 준비 {sw.ElapsedMilliseconds} ms");
        }
        Task<AudioFile> Fetch(string address)
        {
            // Record before Ready can release playback, including a retry with a new URL.
            SetQuality(videoId, AudioTag(address), address);
            return AudioDownload.Receive(_media, address, address.Contains("c=ANDROID_VR") ? VrAgent : null, ct,
                progressive ? Ready : null);
        }
        AudioFile bytes;
        try { bytes = await Fetch(url); }
        catch (Exception e) when (!fresh && !ct.IsCancellationRequested && !job.Ready.Task.IsCompleted &&
            e is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        {
            Log.Warn($"오디오 받기 실패 ({e.Message}) → 새 주소로");
            url = await Resolve(videoId, true, ct);
            bytes = await Fetch(url);
        }
        ct.ThrowIfCancellationRequested();
        var fixedCount = job.Ready.Task.IsCompleted ? 0 : bytes.Fix();
        var client = System.Text.RegularExpressions.Regex.Match(url, @"[?&]c=([^&]+)").Groups[1].Value;
        Log.Info($"오디오 받음 {videoId}: {bytes.Length / 1024} KB / {sw.ElapsedMilliseconds} ms (클라이언트 {client}){(fixedCount > 0 ? " (편집 목록 정리)" : "")}");
        var itag = AudioTag(url);
        job.RetryHighAt = IsHigh(itag) ? long.MaxValue : wantHigh ? Environment.TickCount64 + 120_000 : 0;
        if (itag == "140" || IsHigh(itag)) AudioCache.Write(videoId, bytes, itag);
        return bytes;
    }

    /// <summary>
    /// 파일로 내려받을 AAC(m4a). 재생은 Opus(webm)를 먼저 쓰지만, webm 은 탐색기 · 다른 음악 앱에서 앨범아트와 곡 정보가 잘 안 보인다.
    /// m4a 가 아예 없는 곡이면 webm 이 올 수도 있다
    /// </summary>
    internal async Task<byte[]> M4a(string videoId, CancellationToken ct = default)
    {
        async Task<byte[]> Fetch(string address)
        {
            var bytes = await AudioDownload.Read(_media, address, address.Contains("c=ANDROID_VR") ? VrAgent : null, ct);
            if (!WebM.Is(bytes)) Mp4Fix.NeutralizeEditLists(bytes);
            return bytes;
        }
        if (!PremiumReady)
        {
            var bytes = await Audio(videoId, false, ct);
            return WebM.Is(bytes) ? await Fetch(await Resolve(videoId, true, ct)) : bytes;
        }
        if (await AudioCache.ReadAac(videoId) is { } cached) return await cached.Bytes.Bytes();
        if (!InnerTube.Instance.LoggedOut)
        {
            try
            {
                await EnsureYtDlp(ct);
                return await Fetch(await ViaColdPremium(videoId, ct, AacFormat));
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { Log.Warn($"AAC 256k 받기 실패 ({videoId}): {e.Message} → 보통 음질"); }
        }
        return await Fetch(await Resolve(videoId, true, ct));
    }

    private async Task<byte[]> VideoHeader(string url)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 32767);
        if (url.Contains("c=ANDROID_VR")) req.Headers.TryAddWithoutValidation("User-Agent", VrAgent);
        using var res = await _media.SendAsync(req);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadAsByteArrayAsync();
    }

    /// <summary>전문 통계용 — 음질 · 포맷 · 크기 · 출처</summary>
    public List<(string, string)> Info(string videoId)
    {
        var list = new List<(string, string)>();
        string? url;
        lock (_quality)
        {
            if (!_quality.TryGetValue(videoId, out var info)) return list;
            list.Add(("음질", info.Label));
            list.Add(("포맷", info.Format));
            list.Add(("출처", info.Source));
            url = info.Url;
        }
        if (url != null)
        {
            var q = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
            if (q["clen"] is { } clen && long.TryParse(clen, out var n)) list.Add(("크기", $"{n / 1024.0 / 1024.0:0.0} MB"));
            if (q["dur"] is { } dur) list.Add(("길이", $"{dur} 초"));
            if (q["expire"] is { } exp && long.TryParse(exp, out var e))
                list.Add(("주소 만료", DateTimeOffset.FromUnixTimeSeconds(e).ToLocalTime().ToString("HH:mm")));
        }
        lock (_audio)
            if (_audio.TryGetValue(videoId, out var a) && a.Complete.IsCompletedSuccessfully)
                list.Add((a.Complete.Result.Memory == null ? "디스크" : "메모리", $"{a.Complete.Result.Length / 1024.0 / 1024.0:0.0} MB"));
        return list;
    }

    public async Task<string> Resolve(string videoId, bool useFallback, CancellationToken ct)
    {
        bool preferHigh = !useFallback && PremiumReady;
        lock (_cache)
        {
            // 스트림 주소는 몇 시간 유효 — 1시간 안이면 다시 쓴다
            if (!useFallback && _cache.TryGetValue(videoId, out var c) && CanReuse(c.Url, DateTime.UtcNow - c.At, preferHigh))
                return c.Url;
        }
        string url;
        // 1차: YouTube 내부 API 를 직접 (0.2~0.5초). yt-dlp 는 실행할 때마다 압축을 풀고 페이지를 받느라 2~3초 걸린다
        // ⚠️ 꺼 둠: 주소는 0.1초에 오지만 YouTube 가 그 주소의 첫 바이트를 3.8초쯤 붙잡고 있어서 결국 더 느렸다
        if (!useFallback && !preferHigh && UseDirectPlayerApi)
        {
            try
            {
                var fast = await ViaInnerTube(videoId, ct);
                if (fast != null)
                {
                    Remember(videoId, fast);
                    return fast;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { Log.Warn($"빠른 주소 받기 실패 ({videoId}): {e.Message} → yt-dlp"); }
        }
        // 시작 직후엔 쿠키가 낡아 세션 복구가 도는 경우가 많다 — 낡은 쿠키로 프리미엄을 물으면 'Premium 회원만' 으로 2~3초 버린다.
        // 복구 중이면 잠깐(2초까지) 기다리고, 그래도 로그아웃 상태면 프리미엄은 건너뛴다
        if (!useFallback && PremiumReady && Auth.Recovering is { IsCompleted: false } rec)
            await Task.WhenAny(rec, Task.Delay(2000, ct));
        // 프리미엄: 로그인 쿠키 + web_music 클라이언트로 Opus 256k(774) · AAC 256k(141). 안 되면 아래 보통 길(128k)
        if (!useFallback && PremiumReady && !InnerTube.Instance.LoggedOut && Auth.Recovering is not { IsCompleted: false })
        {
            try
            {
                var hq = await ViaPremium(videoId, ct);
                Remember(videoId, hq);
                return hq;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { Log.Warn($"높은 음질 주소 실패 ({videoId}): {e.Message} → 보통 음질"); }
        }
        try { url = await ViaYtDlp(videoId, ct); }
        catch (Exception e) when (e is not OperationCanceledException and not UnplayableException &&
                                  Interlocked.Exchange(ref _updatedAfterFail, 1) == 0)
        {
            // YouTube 가 바뀌어서 옛 yt-dlp 가 실패하는 경우가 많다 → 한 번 새 버전으로 올리고 다시
            Log.Warn($"yt-dlp 실패 → 업데이트 후 다시: {e.Message}");
            await UpdateYtDlp();
            url = await ViaYtDlp(videoId, ct);
        }
        Remember(videoId, url);
        return url;
    }

    private readonly HttpClient _player = new(Net.Handler()) { Timeout = TimeSpan.FromSeconds(6) };

    // ── 음질 ──
    private readonly Dictionary<string, (string Label, string Format, string Source, string? Url)> _quality = new();

    private static string AudioTag(string url) => Regex.Match(url, @"[?&]itag=(\d+)(?:&|$)").Groups[1].Value;

    private static bool IsHigh(string tag) => tag is "774" or "141";

    // 높은 음질은 Opus 먼저, 없는 곡은 AAC
    private const string AacFormat = "141/bestaudio[ext=m4a]";
    private const string HighFormat = "774/" + AacFormat;

    internal static bool CanReuse(string url, TimeSpan age, bool preferHigh) =>
        age < TimeSpan.FromHours(1) && (!preferHigh || IsHigh(AudioTag(url)));

    /// <summary>전문 통계의 '음질' · '포맷' 줄 (itag 로 비트레이트 · 코덱)</summary>
    private void SetQuality(string videoId, string itag, string? url)
    {
        var (q, format) = itag switch
        {
            "774" => ("높음 · 256kbps 48kHz (프리미엄)", "Opus · WebM (itag 774)"),
            "141" => ("높음 · 256kbps 44.1kHz (프리미엄)", "AAC · M4A (itag 141)"),
            "140" => ("보통 · 128kbps 44.1kHz", "AAC · M4A (itag 140)"),
            "251" => ("보통 · 128kbps 48kHz", "Opus · WebM (itag 251)"),
            "139" => ("낮음 · 48kbps", "HE-AAC · M4A (itag 139)"),
            "" => ("알 수 없음", "알 수 없음"),
            _ => ("알 수 없음", $"itag {itag}"),
        };
        var source = url == null ? FromCache :
            url.Contains("c=WEB_REMIX") ? "YouTube Music" : "YouTube";
        lock (_quality)
        {
            _quality[videoId] = (q, format, source, url);
            if (_quality.Count > 256)
                _quality.Remove(_quality.Keys.First(id => id != videoId));
        }
    }

    /// <summary>높은 음질을 쓸 수 있나 — 설정 켜짐 + 로그인 + JS 실행기 (yt-dlp 가 web_music 서명을 풀 때 필요)</summary>
    public bool PremiumReady => Settings.Current.HighQuality && Auth.IsLoggedIn && JsRuntime != null;

    private static readonly Lazy<string?> Js = new(FindJsRuntime);

    /// <summary>yt-dlp 가 쓸 JS 실행기 ("node:경로" / "deno:경로"), 없으면 null</summary>
    private static string? JsRuntime => Js.Value;

    private static string? FindJsRuntime()
    {
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Append(IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs"))
                .Append(IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".deno", "bin"))
                .ToList();
            foreach (var (name, exe) in new[] { ("deno", "deno.exe"), ("node", "node.exe") })
                foreach (var d in dirs)
                {
                    try
                    {
                        var path = IOPath.Combine(d.Trim('"'), exe);
                        if (File.Exists(path)) return $"{name}:{path}";
                    }
                    catch { /* 이상한 PATH 항목 */ }
                }
            Log.Info("JS 실행기(node · deno) 없음 → 높은 음질 못 씀");
            return null;
    }

    /// <summary>
    /// 프리미엄 256k 주소 — 로그인 쿠키를 잠깐 파일로 써서 yt-dlp web_music 클라이언트로 받는다 (쿠키 파일은 바로 지움).
    /// 제공되는 형식은 곡마다 달라서 다른 곡의 결과로 계정 음질을 판단하지 않는다.
    /// </summary>
    private async Task<string> ViaPremium(string videoId, CancellationToken ct)
    {
        await EnsureYtDlp(ct);
        var url = await ViaWarm(videoId, ct) ?? await ViaColdPremium(videoId, ct);
        ct.ThrowIfCancellationRequested();
        Log.Info($"높은 음질 요청 결과: itag {AudioTag(url)}");
        return url;
    }

    private async Task<string> ViaColdPremium(string videoId, CancellationToken ct, string format = HighFormat)
    {
        var cookies = IOPath.Combine(Log.AppDataDir, $"yt-cookies-{Guid.NewGuid():N}.txt");
        try { Auth.WriteNetscape(cookies); }
        catch { try { File.Delete(cookies); } catch { } throw; }
        return await RunYtDlp(videoId,
                $"-f \"{format}\" -g --no-warnings --no-playlist --js-runtimes \"{JsRuntime}\" --cookies \"{cookies}\" " +
                $"--extractor-args \"youtube:player_client=web_music\" \"https://music.youtube.com/watch?v={videoId}\"", ct, cookies);
    }

    // ── 켜 둔 yt-dlp ──
    // 곡마다 yt-dlp 를 새로 켜면 시작에만 1초 넘게 들어서, 플러그인으로 한 번 켜 두고 곡 ID 만 넘긴다 (주소 약 4.4초 → 1.8초).
    // 쿠키는 메모리로 읽은 뒤 바로 지운다. 앱을 켤 때 미리 켜 두고, 쿠키가 낡기 전에(9분) 또는 계정이 바뀌면 뒤에서 다시 켠다.
    // 다시 켜는 걸 기다리면 새로 켜는 것보다 느려서, 준비 안 됐으면 기다리지 않고 ViaColdPremium
    // 곡마다 되풀이하던 일도 한 번만 한다 (아래 speed_up): 유튜브 플레이어 코드 분석은 켜 둔 Node.js 에 남기고, 설정 페이지는 기억해 둔다.
    // 어느 쪽이든 안 되면 yt-dlp 가 원래 하던 방식으로 넘어간다
    private const string WarmPlugin = """"
        import json, os, subprocess, sys, threading, time
        from yt_dlp.extractor.common import InfoExtractor

        out_lock = threading.Lock()

        def send(text):
            with out_lock:
                sys.stdout.write(text.replace('\n', ' ') + '\n'); sys.stdout.flush()

        # yt-dlp 의 풀이 코드(yt_dlp_ejs)를 그대로 쓰고, 분석한 플레이어만 메모리에 남긴다
        NODE = r"""
        const rl = require('readline').createInterface({ input: process.stdin, crlfDelay: Infinity });
        let jsc, url, prep;
        rl.on('line', line => {
          let o;
          try {
            const m = JSON.parse(line);
            if (m.lib) {
              jsc = new Function(m.lib + ';\nconst L = (lib && lib.lib) || lib; const require = n => L[n];\n' + m.core + ';\nreturn jsc;')().default;
              o = { type: 'ready' };
            } else if (m.player) {
              o = jsc({ type: 'player', player: m.player, requests: m.requests, output_preprocessed: true });
              if (o.preprocessed_player) { url = m.url; prep = o.preprocessed_player; delete o.preprocessed_player; }
            } else if (prep && url === m.url) o = jsc({ type: 'preprocessed', preprocessed_player: prep, requests: m.requests });
            else o = { type: 'miss' };
          } catch (e) { o = { type: 'error', error: String(e) }; }
          process.stdout.write(JSON.stringify(o) + '\n');
        });
        """

        class Solver:
            def __init__(self):
                self.lock, self.node, self.fails = threading.Lock(), None, 0

            def ask(self, msg):
                # 답이 없으면 끝내서 읽기가 풀리게 한다
                stop = threading.Timer(6, self.node.kill)
                stop.start()
                try:
                    self.node.stdin.write(json.dumps(msg) + '\n'); self.node.stdin.flush()
                    return json.loads(self.node.stdout.readline())
                finally:
                    stop.cancel()

            def solve(self, provider, player, url, requests):
                with self.lock:
                    if self.fails >= 3:
                        raise RuntimeError('off')
                    try:
                        if self.node is None or self.node.poll() is not None:
                            info = provider.runtime_info
                            allow = ['--permission'] if info.version_tuple >= (23, 5, 0) else ['--experimental-permission', '--no-warnings=ExperimentalWarning']
                            self.node = subprocess.Popen([info.path, *allow, '-e', NODE], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                                         stderr=subprocess.DEVNULL, text=True, encoding='utf-8', creationflags=0x08000000)
                            if self.ask({'lib': provider._lib_script.code, 'core': provider._core_script.code})['type'] != 'ready':
                                raise RuntimeError('not ready')
                        reply = self.ask({'url': url, 'requests': requests})
                        if reply['type'] == 'miss':
                            reply = self.ask({'url': url, 'player': player, 'requests': requests})
                        if reply['type'] != 'result' or any(x['type'] != 'result' for x in reply['responses']):
                            raise RuntimeError('no result')
                        self.fails = 0
                        return json.dumps(reply)
                    except BaseException:
                        self.fails += 1
                        if self.node is not None:
                            self.node.kill()
                            self.node = None
                        raise

        job = threading.local()  # plain 이면 이 스레드는 yt-dlp 원래 방식 그대로
        state = {'premium': False, 'off': False, 'fails': 0}

        def plain():
            return state['off'] or getattr(job, 'plain', False)

        def speed_up():
            from yt_dlp.extractor.youtube import YoutubeIE
            from yt_dlp.extractor.youtube.jsc._builtin.node import NodeJCP

            solver = Solver()
            download_data, is_premium = YoutubeIE._download_initial_data, YoutubeIE._is_premium_subscriber
            construct, run, download = NodeJCP._construct_stdin, NodeJCP._run_js_runtime, YoutubeIE._download_ytcfg

            def new_construct(self, player, preprocessed, requests):
                job.args = (player, preprocessed, requests)
                return ''

            def new_run(self, stdin):
                player, preprocessed, requests = job.args
                job.args = None
                if plain():
                    return run(self, construct(self, player, preprocessed, requests))
                try:
                    if preprocessed:
                        raise RuntimeError('preprocessed')
                    return solver.solve(self, player, requests[0].input.player_url,
                                        [{'type': r.type.value, 'challenges': r.input.challenges} for r in requests])
                except Exception as e:
                    send('LOG solver ' + repr(e)[:150])
                    return run(self, construct(self, player, preprocessed, requests))

            configs, config_lock = {}, threading.Lock()

            def new_download(self, client, video_id):
                if plain():
                    return download(self, client, video_id)
                with config_lock:
                    if not configs.get(client):
                        configs[client] = download(self, client, video_id)
                    return configs[client]

            NodeJCP._construct_stdin, NodeJCP._run_js_runtime = new_construct, new_run
            YoutubeIE._download_ytcfg = new_download

            # 곡 정보(next)는 재생에 안 쓰지만 yt-dlp 가 여기서 프리미엄 계정인지 읽는다 — 아니라고 보면 web_music 주소를 버린다.
            # 진짜 응답에서 프리미엄으로 확인되면 기억하고, 그 뒤로는 받지 않는다 (계정이 바뀌면 프로세스도 새로 켠다)
            def new_download_data(self, *args, **kwargs):
                return {} if state['premium'] and not plain() else download_data(self, *args, **kwargs)

            def new_is_premium(self, initial_data):
                if state['premium'] and not plain():
                    return True
                found = bool(is_premium(self, initial_data))
                if found:
                    state['premium'] = True
                return found

            YoutubeIE._download_initial_data, YoutubeIE._is_premium_subscriber = new_download_data, new_is_premium

        def prepare(ydl):
            """첫 곡도 빠르게 — 프리미엄 확인, 설정 · 플레이어 코드 분석을 미리 해 둔다"""
            def premium(ie):
                try:
                    # 계정 정보는 어느 곡의 응답에나 똑같이 들어 있어 공개 곡 하나로 묻는다 (정보만 — 재생 기록에 안 남는다)
                    data = ie._download_initial_data('dQw4w9WgXcQ', None, 'web', ie._get_default_ytcfg('web'))
                    send(f'LOG premium {bool(ie._is_premium_subscriber(data))}')
                except BaseException as e:
                    send('LOG premium ' + repr(e)[:150])

            try:
                from yt_dlp.extractor.youtube.jsc.provider import JsChallengeRequest, JsChallengeType, NChallengeInput
                t = time.time()
                ie = ydl.get_info_extractor('Youtube')
                ie.initialize()
                asking = threading.Thread(target=premium, args=(ie,), daemon=True)
                asking.start()
                client = ie._configuration_arg('player_client')[0]
                url = ie._extract_player_url(ie._download_ytcfg(client, None))
                ie._jsc_director.bulk_solve([JsChallengeRequest(JsChallengeType.N, NChallengeInput(url, ['AbCdEfGhIjKlMnOp']))])
                asking.join(10)
                send(f'LOG prepared {(time.time() - t) * 1000:.0f} ms')
            except BaseException as e:
                send('LOG prepare ' + repr(e)[:150])

        class OneMusicDaemonIE(InfoExtractor):
            IE_NAME = 'onemusic'
            _VALID_URL = r'onemusic:daemon'

            def _real_extract(self, url):
                ydl = self._downloader
                ydl.cookiejar  # 쿠키 파일이 지워지기 전에 읽어 둔다
                ydl.params['ignoreerrors'] = False  # 기본값이면 실패해도 None 만 와서 이유를 알 수 없다
                try:
                    speed_up()
                except Exception as e:
                    send('LOG speed_up ' + repr(e)[:150])

                def get(vid):
                    return ydl.extract_info('https://music.youtube.com/watch?v=' + vid, download=False)['url']

                def work(vid):
                    try:
                        try:
                            found = get(vid)
                        except Exception:
                            if state['off']:
                                raise
                            # 줄인 방식 탓일 수 있다 — 같은 프로세스에서 원래 방식으로 한 번 더. 두 번 그러면 계속 원래 방식
                            job.plain = True
                            found = get(vid)
                            state['fails'] += 1
                            state['off'] = state['fails'] >= 2
                            send(f"LOG plain worked, off={state['off']}")
                        send('OK ' + vid + ' ' + found)
                    except BaseException as e:
                        send('ERR ' + vid + ' ' + str(e).replace('\n', ' ')[:200])

                send('READY')
                threading.Thread(target=prepare, args=(ydl,), daemon=True).start()
                for line in sys.stdin:
                    vid = line.strip()
                    if vid:
                        threading.Thread(target=work, args=(vid,), daemon=True).start()
                os._exit(0)  # 정상 종료하면 yt-dlp 가 쿠키를 파일로 다시 쓴다
        """";

    private readonly SemaphoreSlim _warmGate = new(1, 1);
    /// <summary>켜 둔 yt-dlp 하나 — 여러 곡을 동시에 물어보고, 답은 곡 ID 로 짝을 맞춘다</summary>
    private sealed class WarmProcess(Process process, CookieContainer jar)
    {
        public readonly Process Process = process;
        public readonly CookieContainer Jar = jar;
        public readonly long At = Environment.TickCount64;
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<string?>> Waiting = new();
        public volatile bool Dead;

        public async Task Read()
        {
            try
            {
                while (await Process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
                    if (line.StartsWith("LOG ")) Log.Info($"켜 둔 yt-dlp: {line[4..]}");
                    else if (line.Split(' ', 3) is { Length: 3 } parts && Waiting.TryRemove(parts[1], out var reply)) reply.TrySetResult(line);
            }
            catch { /* 끝난 프로세스 */ }
            Dead = true;
            foreach (var id in Waiting.Keys)
                if (Waiting.TryRemove(id, out var reply)) reply.TrySetResult(null);
        }
    }

    private WarmProcess? _warm;
    private int _warmFails;
    private long _warmFailedAt;
    private Task? _warmStart;

    /// <summary>앱을 켤 때 미리 켜 둔다 (첫 곡도 빠르게)</summary>
    public void WarmUp()
    {
        if (!PremiumReady || !_warmGate.Wait(0)) return;
        try { KeepWarm(); }
        finally { _warmGate.Release(); }
    }

    private void KeepWarm()
    {
        // 세 번 이어 실패하면 쉬었다가 다시 — 인터넷이 잠깐 끊긴 것 때문에 앱을 끌 때까지 느려지지 않게
        if (_warmFails >= 3 && Environment.TickCount64 - Interlocked.Read(ref _warmFailedAt) < 10 * 60_000) return;
        if (_warmStart is { IsCompleted: false }) return;
        if (_warm is { Dead: false } w && w.Jar == Auth.Cookies && Environment.TickCount64 - w.At < 9 * 60_000) return;
        _warmStart = StartWarm();
    }

    /// <summary>
    /// 켜 둔 yt-dlp 로 주소를 받는다 — 못 받으면 null (이어서 새로 켜는 길로).
    /// 다음 곡을 미리 받는 중이어도 기다리지 않고 바로 물어본다 (예전엔 한 번에 한 곡이라, 곡을 빨리 넘기면 새로 켜느라 4~6초 걸렸다)
    /// </summary>
    private async Task<string?> ViaWarm(string videoId, CancellationToken ct)
    {
        WarmProcess? w = null;
        try
        {
            var sw = Stopwatch.StartNew();
            Task<string?> reply;
            await _warmGate.WaitAsync(ct);
            try
            {
                KeepWarm();
                if (_warm is not { Dead: false } current || current.Jar != Auth.Cookies) return null;
                w = current;
                var mine = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                var shared = w.Waiting.GetOrAdd(videoId, mine);
                reply = shared.Task;
                if (shared == mine)
                {
                    await w.Process.StandardInput.WriteLineAsync(videoId);
                    await w.Process.StandardInput.FlushAsync();
                }
                if (w.Dead) mine.TrySetResult(null);
            }
            finally { _warmGate.Release(); }
            var line = await reply.WaitAsync(TimeSpan.FromSeconds(12), ct);
            var ok = $"OK {videoId} ";
            if (line == null || !line.StartsWith(ok)) throw new InvalidOperationException(line ?? "응답 없음");
            Interlocked.Exchange(ref _warmFails, 0);
            Log.Info($"켜 둔 yt-dlp 주소 {videoId}: {sw.ElapsedMilliseconds} ms · itag {Regex.Match(line, @"itag=(\d+)").Groups[1].Value}");
            return line[ok.Length..];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Interlocked.Increment(ref _warmFails);
            Interlocked.Exchange(ref _warmFailedAt, Environment.TickCount64);
            Log.Warn($"켜 둔 yt-dlp 실패 ({videoId}): {e.Message}");
            // 다음 곡은 새로 켠 것으로
            if (w != null && Interlocked.CompareExchange(ref _warm, null, w) == w) _ = Retire(w);
            return null;
        }
    }

    private async Task StartWarm()
    {
        var cookies = IOPath.Combine(Log.AppDataDir, $"yt-cookies-{Guid.NewGuid():N}.txt");
        Process? p = null;
        try
        {
            await EnsureYtDlp(CancellationToken.None);
            var plugins = IOPath.Combine(Log.AppDataDir, "yt-dlp-plugins");
            var dir = IOPath.Combine(plugins, "onemusic", "yt_dlp_plugins", "extractor");
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(IOPath.Combine(dir, "onemusic.py"), WarmPlugin);
            PremiumFastArgs();
            if (_accountArgs != null) await Task.WhenAny(_accountArgs, Task.Delay(5000));
            var jar = Auth.Cookies;
            Auth.WriteNetscape(cookies);
            p = Process.Start(new ProcessStartInfo(YtDlpPath,
                $"--ignore-config --plugin-dirs \"{plugins}\" -q -f \"{HighFormat}\" --no-warnings --no-playlist --js-runtimes \"{JsRuntime}\" --cookies \"{cookies}\" " +
                $"--extractor-args \"youtube:player_client=web_music{PremiumFastArgs()}\" onemusic:daemon")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            }) ?? throw new InvalidOperationException("실행 실패");
            p.BeginErrorReadLine();
            var ready = await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (ready != "READY") throw new InvalidOperationException("준비 안 됨");
            var next = new WarmProcess(p, jar);
            p = null;
            _ = next.Read();
            await _warmGate.WaitAsync();
            var old = _warm;
            _warm = next;
            _warmGate.Release();
            _ = Retire(old);
        }
        catch (Exception e)
        {
            Interlocked.Increment(ref _warmFails);
            Interlocked.Exchange(ref _warmFailedAt, Environment.TickCount64);
            Log.Warn($"yt-dlp 켜 두기 실패: {e.Message}");
        }
        finally
        {
            Kill(p);
            try { File.Delete(cookies); } catch { }
        }
    }

    /// <summary>더 쓰지 않을 yt-dlp 를 끈다 — 받는 중인 다른 곡이 끊기지 않게 답을 다 받은 뒤에 (최대 15초)</summary>
    private static async Task Retire(WarmProcess? w)
    {
        if (w == null) return;
        var until = Environment.TickCount64 + 15_000;
        while (!w.Dead && !w.Waiting.IsEmpty && Environment.TickCount64 < until) await Task.Delay(200).ConfigureAwait(false);
        await Task.Run(() => Kill(w.Process)).ConfigureAwait(false);
    }

    private static void Kill(Process? p)
    {
        if (p == null) return;
        try
        {
            p.Kill(true);
            p.WaitForExit(2000);
            p.Dispose();
        }
        catch { /* 이미 끝남 */ }
    }

    private Task<string?>? _accountArgs;
    private CookieContainer? _accountJar;

    /// <summary>yt-dlp 가 웹페이지를 건너뛰게 넘길 계정 식별값 (configs 까지 건너뛰면 YouTube 가 음원 주소를 안 준다, 2026-12. initial_data 를 여기서 빼면 프리미엄 계정인지 몰라 774 주소를 버린다 — WarmPlugin 이 한 번만 받는다). 뒤에서 받고, 준비되기 전이면 빈 값 → 원래 방식</summary>
    private string PremiumFastArgs()
    {
        if (_accountJar != Auth.Cookies)
        {
            _accountJar = Auth.Cookies;
            _accountArgs = AccountArgs();
        }
        return _accountArgs is { IsCompletedSuccessfully: true } t ? t.Result ?? "" : "";
    }

    private static async Task<string?> AccountArgs()
    {
        try
        {
            var h = Net.Handler();
            h.CookieContainer = Auth.Cookies;
            h.UseCookies = true;
            using var http = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
            var html = await http.GetStringAsync("https://music.youtube.com/");
            var sync = Regex.Match(html, "\"DATASYNC_ID\":\"([^\"]+)\"").Groups[1].Value;
            var visitor = Regex.Match(html, "\"VISITOR_DATA\":\"([^\"]+)\"").Groups[1].Value;
            return sync.Length > 0 && visitor.Length > 0 ? $";player_skip=webpage;visitor_data={visitor};data_sync_id={sync}" : null;
        }
        catch (Exception e)
        {
            Log.Warn($"계정 식별값 받기 실패: {e.Message}");
            return null;
        }
    }

    private const bool UseDirectPlayerApi = false;
    private const string VrVersion = "1.65.10";
    private const string VrAgent = "com.google.android.apps.youtube.vr.oculus/" + VrVersion +
                                   " (Linux; U; Android 12L; eureka-user Build/SQ3A.220605.009.A1) gzip";

    /// <summary>
    /// YouTube 내부 player API 를 ANDROID_VR 클라이언트로 불러 오디오 주소를 바로 받는다
    /// (이 클라이언트는 서명 풀기 · PoToken 이 필요 없는 주소를 준다 — yt-dlp 도 같은 방법을 쓴다).
    /// 재생할 수 없는 응답이면 null → yt-dlp 로
    /// </summary>
    /// <summary>ANDROID_VR player 응답 (주소 · 소리 크기). 실패하면 null</summary>
    private async Task<JsonNode?> VrPlayer(string videoId, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["context"] = new JsonObject
            {
                ["client"] = new JsonObject
                {
                    ["clientName"] = "ANDROID_VR",
                    ["clientVersion"] = VrVersion,
                    ["deviceMake"] = "Oculus",
                    ["deviceModel"] = "Quest 3",
                    ["androidSdkVersion"] = 32,
                    ["osName"] = "Android",
                    ["osVersion"] = "12L",
                    ["hl"] = "ko",
                    ["gl"] = "KR",
                },
            },
            ["videoId"] = videoId,
            ["contentCheckOk"] = true,
            ["racyCheckOk"] = true,
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.youtube.com/youtubei/v1/player?prettyPrint=false")
        {
            Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("User-Agent", VrAgent);
        req.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", "28");
        req.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", VrVersion);
        // 방문자 식별값이 없으면 YouTube 가 '로그인 필요(봇 확인)'로 막는다
        var visitor = InnerTube.Instance.VisitorData;
        if (visitor != null)
        {
            ((JsonObject)body["context"]!["client"]!)["visitorData"] = visitor;
            req.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
            req.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", visitor);
        }
        using var res = await _player.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) return null;
        return JsonNode.Parse(await res.Content.ReadAsStringAsync(ct));
    }

    private readonly Dictionary<string, double> _loudness = LoadLoudness();
    private readonly Dictionary<string, Task<double?>> _pendingLoudness = new();
    private double? _typicalLoudness;
    private Timer? _loudnessSave;

    private static Dictionary<string, double> LoadLoudness()
    {
        try
        {
            if (File.Exists(LoudnessFile))
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(LoudnessFile)) ?? new();
        }
        catch (Exception e) { Log.Warn($"소리 크기 기록 읽기 실패: {e.Message}"); }
        return new();
    }

    /// <summary>들었던 곡들의 소리 크기 가운데값 — 아직 모르는 곡을 이걸로 시작한다 (기록이 없으면 0)</summary>
    public double TypicalLoudness
    {
        get
        {
            lock (_loudness)
            {
                if (_loudness.Count == 0) return 0;
                return _typicalLoudness ??= _loudness.Values.Order().ElementAt(_loudness.Count / 2);
            }
        }
    }

    private void SaveLoudnessSoon()
    {
        _loudnessSave ??= new Timer(_ =>
        {
            try
            {
                string text;
                lock (_loudness) text = System.Text.Json.JsonSerializer.Serialize(_loudness);
                var tmp = LoudnessFile + ".tmp";
                File.WriteAllText(tmp, text);
                File.Move(tmp, LoudnessFile, true);
            }
            catch (Exception e) { Log.Warn($"소리 크기 기록 저장 실패: {e.Message}"); }
        });
        _loudnessSave.Change(2000, Timeout.Infinite);
    }

    /// <summary>
    /// 곡의 소리 크기 (YouTube 가 재 둔 loudnessDb — 기준보다 몇 dB 큰지, 음수면 작은 곡). 음량 표준화에 쓴다.
    /// 받은 값은 디스크(loudness.json)에 남긴다 — 앱을 켜자마자 캐시에서 곡을 틀 때는 아직 방문자 값이 없어서
    /// YouTube 가 '로그인 필요'로 막아 값을 못 받고, 그 실패(null)를 기억해 두는 바람에 그 곡이 0 dB(귀 테러)로 굳었다.
    /// 그래서 이제 못 받은 건 기억하지 않는다 (다음에 다시 묻는다). 못 받으면 null
    /// </summary>
    public Task<double?> Loudness(string videoId, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<double?>(ct);
        lock (_loudness)
        {
            if (_loudness.TryGetValue(videoId, out var known)) return Task.FromResult<double?>(known);
            if (!_pendingLoudness.TryGetValue(videoId, out var task))
            {
                task = _pendingLoudness[videoId] = Task.Run(() => FetchLoudness(videoId));
                _ = task.ContinueWith(_ =>
                {
                    lock (_loudness) _pendingLoudness.Remove(videoId);
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            return task.WaitAsync(ct);
        }
    }

    private async Task<double?> FetchLoudness(string videoId)
    {
        double? db = null;
        try
        {
            var json = await VrPlayer(videoId, CancellationToken.None);
            var n = json.P("playerConfig", "audioConfig", "loudnessDb") ?? json.P("streamingData", "adaptiveFormats").FindFirst("loudnessDb");
            if (n != null && double.TryParse(n.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) db = v;
            else Log.Info($"소리 크기 없음 ({videoId}): {json.P("playabilityStatus", "status").Str() ?? "응답 없음"}");
        }
        catch (Exception e) { Log.Warn($"소리 크기 받기 실패 ({videoId}): {e.Message}"); }
        if (db is { } got)
        {
            lock (_loudness)
            {
                _loudness[videoId] = got;
                _typicalLoudness = null;
                SaveLoudnessSoon();
            }
        }
        return db;
    }

    private async Task<string?> ViaInnerTube(string videoId, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var json = await VrPlayer(videoId, ct);
        if (json == null) return null;
        var status = json.P("playabilityStatus", "status").Str();
        if (status != "OK")
        {
            Log.Info($"빠른 주소: {videoId} 재생 불가 ({status}, 방문자 {(InnerTube.Instance.VisitorData != null ? "있음" : "없음")}) → yt-dlp");
            return null;
        }
        if (json.P("streamingData", "adaptiveFormats") is not JsonArray formats) return null;
        // 서명 없이 바로 쓸 수 있는 주소가 있는 오디오만, Windows 재생기가 확실히 여는 AAC(mp4) 우선
        var audio = formats
            .Where(f => (f.P("mimeType").Str() ?? "").StartsWith("audio/") && f.P("url").Str() != null)
            .OrderByDescending(f => (f.P("mimeType").Str() ?? "").StartsWith("audio/mp4") ? 1 : 0)
            .ThenByDescending(f => (long?)f?["bitrate"]?.GetValue<double>() ?? 0)
            .FirstOrDefault();
        var url = audio.P("url").Str();
        if (url == null || !(audio.P("mimeType").Str() ?? "").StartsWith("audio/mp4")) return null;
        Log.Info($"빠른 주소 받음 {videoId}: itag {audio.P("itag").Str()} / {sw.ElapsedMilliseconds} ms");
        return url;
    }

    private void Remember(string id, string url)
    {
        lock (_cache)
        {
            // 한 시간 지난 주소는 어차피 다시 받으니 버린다
            if (_cache.Count > 200)
                foreach (var k in _cache.Where(x => DateTime.UtcNow - x.Value.At > TimeSpan.FromHours(1)).Select(x => x.Key).ToList())
                    _cache.Remove(k);
            _cache[id] = (url, DateTime.UtcNow);
        }
    }

    private int _updateChecked;
    private int _updatedAfterFail;

    /// <summary>yt-dlp 가 사흘 넘게 묵었으면 뒤에서 조용히 새 버전으로 (YouTube 가 막는 방식을 바꿔도 계속 재생되게)</summary>
    private void MaybeUpdate()
    {
        if (Interlocked.Exchange(ref _updateChecked, 1) != 0) return;
        try
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(YtDlpPath) < TimeSpan.FromDays(3)) return;
        }
        catch { return; }
        _ = Task.Run(UpdateYtDlp);
    }

    private async Task UpdateYtDlp()
    {
        await _warmGate.WaitAsync();
        var warm = _warm;
        _warm = null;
        _warmGate.Release();
        await Retire(warm);
        await _ytdlpGate.WaitAsync();
        try
        {
            var psi = new ProcessStartInfo(YtDlpPath, "-U --no-warnings")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return;
            var output = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            // 이미 최신이어도 다음 확인은 사흘 뒤
            try { File.SetLastWriteTimeUtc(YtDlpPath, DateTime.UtcNow); } catch { }
            Log.Info($"yt-dlp 업데이트 확인: {output.Trim().Split('\n').LastOrDefault()}");
        }
        catch (Exception e) { Log.Warn($"yt-dlp 업데이트 실패: {e.Message}"); }
        finally { _ytdlpGate.Release(); }
    }

    /// <summary>
    /// 뮤직비디오 재생용 DASH 목록(MPD). 소리 · 화면이 한 파일에 든 mp4(18)는 이제 주소가 막혀서(403)
    /// 화면(avc1 mp4, 1080p 까지)과 소리(m4a)를 따로 두고 Windows 재생기(AdaptiveMediaSource)가 맞춰 흘려 받는다.
    /// (HLS 는 YouTube 소리 조각을 Windows 가 못 열어서 안 된다)
    /// </summary>
    public async Task<string> VideoManifest(string videoId, CancellationToken ct)
    {
        var key = "v:" + videoId;
        lock (_cache)
            if (_cache.TryGetValue(key, out var c) && DateTime.UtcNow - c.At < TimeSpan.FromHours(1)) return c.Url;
        var json = JsonNode.Parse(await ViaYtDlp(videoId, ct, "-f \"bestvideo[ext=mp4][vcodec^=avc1][height<=1080]+bestaudio[ext=m4a]\" -j"));
        if (json.P("requested_formats") is not JsonArray formats || formats.Count != 2)
            throw new InvalidOperationException("영상 · 소리 포맷을 못 찾음");
        var ranges = await Task.WhenAll(formats.Select(f => BoxRanges(f.P("url").Str()!)));
        var sets = new System.Text.StringBuilder();
        for (var i = 0; i < formats.Count; i++)
        {
            var f = formats[i]!;
            var video = f.P("vcodec").Str() is { } vc && vc != "none";
            var (initEnd, idxStart, idxEnd) = ranges[i];
            var size = video ? $" width=\"{f.P("width").Str()}\" height=\"{f.P("height").Str()}\"" : "";
            var bandwidth = (long)((f["tbr"]?.GetValue<double>() ?? 128) * 1000);
            sets.Append($"<AdaptationSet mimeType=\"{(video ? "video" : "audio")}/mp4\" startWithSAP=\"1\" segmentAlignment=\"true\">")
                .Append($"<Representation id=\"{f.P("format_id").Str()}\" codecs=\"{(video ? f.P("vcodec").Str() : f.P("acodec").Str())}\" bandwidth=\"{bandwidth}\"{size}>")
                .Append($"<BaseURL>{System.Net.WebUtility.HtmlEncode(f.P("url").Str())}</BaseURL>")
                .Append($"<SegmentBase indexRange=\"{idxStart}-{idxEnd}\"><Initialization range=\"0-{initEnd}\"/></SegmentBase>")
                .Append("</Representation></AdaptationSet>");
        }
        var duration = json!["duration"]?.GetValue<double>() ?? 0;
        var mpd = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" profiles=\"urn:mpeg:dash:profile:isoff-on-demand:2011\" " +
                  $"type=\"static\" minBufferTime=\"PT1.5S\" mediaPresentationDuration=\"PT{duration.ToString(System.Globalization.CultureInfo.InvariantCulture)}S\"><Period>{sets}</Period></MPD>";
        Remember(key, mpd);
        return mpd;
    }

    /// <summary>mp4 앞부분의 상자 위치 — moov 끝까지가 Initialization, sidx 가 indexRange</summary>
    private async Task<(long InitEnd, long IdxStart, long IdxEnd)> BoxRanges(string url)
    {
        var b = await VideoHeader(url);
        long pos = 0, initEnd = -1;
        while (pos + 8 <= b.Length)
        {
            long size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan((int)pos));
            if (size < 8) break;
            var type = System.Text.Encoding.ASCII.GetString(b, (int)pos + 4, 4);
            if (type == "moov") initEnd = pos + size - 1;
            else if (type == "sidx" && initEnd > 0) return (initEnd, pos, pos + size - 1);
            pos += size;
        }
        throw new InvalidOperationException("영상 색인(sidx)을 못 찾음");
    }

    /// <param name="what">yt-dlp 에 넘길 포맷 · 출력 (-g = 주소, -j = 정보 JSON)</param>
    private async Task<string> ViaYtDlp(string videoId, CancellationToken ct, string what = "-f \"bestaudio[ext=m4a]/bestaudio\" -g")
    {
        await EnsureYtDlp(ct);
        var url = $"\"https://www.youtube.com/watch?v={videoId}\"";
        var common = $"{what} --no-warnings --no-playlist";
        // 빠른 길: 웹페이지 · 설정 받기를 건너뛰고 방문자 식별값을 직접 넘긴다 (요청 2~3개 줄어듦)
        var visitor = InnerTube.Instance.VisitorData;
        if (visitor != null && !_skipFastArgs && (Settings.Current.YtDlpFastBroken is not { } broken || broken != YtDlpStamp()))
        {
            try
            {
                return await RunYtDlp(videoId, $"{common} --extractor-args \"youtube:player_skip=webpage,configs;visitor_data={visitor}\" {url}", ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (UnplayableException) { /* 빠른 길에서만 '없는 영상'이라 할 수도 있어서 원래 방식으로 한 번 더 확인 */ }
            catch (Exception e)
            {
                _skipFastArgs = true; // 이번 실행 동안은 원래 방식으로
                // 이 yt-dlp 파일에선 다음 실행에도 건너뛴다 (매번 2~3초 버렸다). yt-dlp 가 바뀌면 다시 시도
                Settings.Current.YtDlpFastBroken = YtDlpStamp();
                Settings.Current.SaveSoon();
                Log.Warn($"yt-dlp 빠른 길 실패 → 원래 방식: {e.Message}");
            }
        }
        return await RunYtDlp(videoId, $"{common} {url}", ct);
    }

    private volatile bool _skipFastArgs;

    /// <summary>지금 쓰는 yt-dlp 파일 표시 (크기 · 수정 시각) — 버전을 물으려 실행하지 않아도 업데이트를 알아챈다</summary>
    private static string? YtDlpStamp()
    {
        try
        {
            var f = new FileInfo(YtDlpPath);
            return f.Exists ? $"{f.Length}:{f.LastWriteTimeUtc.Ticks}" : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// 짝 영상이 없는 음원의 원본 영상 찾기 — 누가 유튜브 영상 소리를 음원으로 따로 올린 곡(예: 'Main Theme' ← 'Playlist) 오버워치 2026 OWCS KOREA Main Theme').
    /// '앨범 제목' · '(같은 앨범 원본을 올린 채널) 제목' · '제목 가수' 로 찾아서, 제목이 들어 있고 길이가 ±3초 안이고 '- Topic'(음원 채널)이 아닌 첫 영상
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex NotOriginal = new(
        @"lyric|가사|cover|커버|reaction|리액션|karaoke|노래방|MR|inst(rumental)?|sped ?up|slowed|nightcore|8d audio|1 ?hour|1시간|loop|live|라이브|stage|무대|교차|fancam|직캠|piano|피아노|remix",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public async Task<string?> FindOriginalVideo(Track t, CancellationToken ct = default)
    {
        var queries = new List<string>();
        if (!string.IsNullOrWhiteSpace(t.Album) && t.Album != t.Title) queries.Add($"{t.Album} {t.Title}");
        if (!string.IsNullOrWhiteSpace(t.Album) && VideoMeta.AlbumChannel(t.Album) is { } ch) queries.Add($"{ch} {t.Title}");
        queries.Add($"{t.Title} {t.Artist}".Trim());
        var artist = t.Artist?.Split(',', '&')[0].Trim() ?? "";
        var keepAll = NotOriginal.IsMatch(t.Title); // 곡 이름부터 'Live' · 'Remix' 면 거르지 않는다
        foreach (var q in queries.Distinct())
        {
            // 가사 · 커버 · 라이브 같은 남의 영상은 빼고, 가수 이름 채널(공식)을 먼저
            var hit = (await SearchVideos(q, ct)).Where(h =>
                h.Id != t.VideoId && !h.Channel.EndsWith("- Topic") && (keepAll || !NotOriginal.IsMatch(h.Title)) &&
                h.Duration > 0 && Math.Abs(h.Duration - t.DurationSec) <= 3 &&
                h.Title.Contains(t.Title, StringComparison.OrdinalIgnoreCase))
                .OrderBy(h => artist.Length > 0 && h.Channel.Contains(artist, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .FirstOrDefault();
            if (hit != null)
            {
                VideoMeta.Set(hit);
                if (!string.IsNullOrWhiteSpace(t.Album) && hit.Channel.Length > 0) VideoMeta.SetAlbumChannel(t.Album, hit.Channel);
                Log.Info($"원본 영상 찾음: {t.Title} → {hit.Id} ({hit.Title})");
                return hit.Id;
            }
        }
        return null;
    }

    /// <summary>영상 하나의 제목 · 채널 (yt-dlp, 받지는 않음) — 기억해 둔 게 없을 때만</summary>
    public async Task<VideoHit?> VideoInfo(string videoId, CancellationToken ct = default)
    {
        if (VideoMeta.Get(videoId) is { } known) return known;
        await EnsureYtDlp(ct);
        var psi = new ProcessStartInfo(YtDlpPath, $"--skip-download --no-warnings --encoding utf-8 --print \"%(title)s	%(duration)s	%(channel)s\" \"https://www.youtube.com/watch?v={videoId}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("yt-dlp 실행 실패");
        _ = p.StandardError.ReadToEndAsync(ct);
        var f = (await p.StandardOutput.ReadToEndAsync(ct)).Trim().Split('	');
        await p.WaitForExitAsync(ct);
        if (f.Length < 3 || f[0].Length == 0) return null;
        double.TryParse(f[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dur);
        var h = new VideoHit(videoId, f[0], f[2] == "NA" ? "" : f[2], dur);
        VideoMeta.Set(h);
        return h;
    }

    /// <summary>유튜브 동영상 검색 (yt-dlp ytsearch, 목록만 — 2~4초) — 동영상 연결 고르기</summary>
    public async Task<List<VideoHit>> SearchVideos(string query, CancellationToken ct = default)
    {
        await EnsureYtDlp(ct);
        var q = query.Replace("\"", " ");
        var psi = new ProcessStartInfo(YtDlpPath, $"--flat-playlist --no-warnings --encoding utf-8 --print \"%(id)s\t%(title)s\t%(duration)s\t%(channel)s\" \"ytsearch10:{q}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("yt-dlp 실행 실패");
        _ = p.StandardError.ReadToEndAsync(ct);
        var output = await p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        var list = new List<VideoHit>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = line.Split('\t');
            if (f.Length < 4 || f[0].Length != 11) continue;
            double.TryParse(f[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dur);
            list.Add(new VideoHit(f[0], f[1], f[3] == "NA" ? "" : f[3], dur));
        }
        return list;
    }

    private Task<string> RunYtDlp(string videoId, string args, CancellationToken ct, string? cookies = null)
    {
        var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Drain();
        return ready.Task;

        async Task Drain()
        {
            try { ready.TrySetResult(await Extract(videoId, args, ct, ready).ConfigureAwait(false)); }
            catch (OperationCanceledException) { ready.TrySetCanceled(ct); }
            catch (Exception e) { ready.TrySetException(e); }
            finally { if (cookies != null) try { File.Delete(cookies); } catch { } }
        }
    }

    private async Task<string> Extract(string videoId, string args, CancellationToken ct, TaskCompletionSource<string> ready)
    {
        var psi = new ProcessStartInfo(YtDlpPath, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        var swYt = Stopwatch.StartNew();
        ct.ThrowIfCancellationRequested();
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("yt-dlp 실행 실패");
        using var cancel = ct.Register(() => { try { p.Kill(true); } catch { } });
        var stderr = p.StandardError.ReadToEndAsync();
        string? result = null;
        while (await p.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (result != null || string.IsNullOrWhiteSpace(line)) continue;
            result = line.Trim();
            if (!ct.IsCancellationRequested && Uri.TryCreate(result, UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps)
            {
                ready.TrySetResult(result);
                Log.Info($"주소 준비 {videoId}: {swYt.ElapsedMilliseconds} ms");
            }
        }
        var err = await stderr;
        await p.WaitForExitAsync();
        ct.ThrowIfCancellationRequested();
        // Keep draining the process after handing off its first complete URL.
        if (string.IsNullOrEmpty(result) || !(result.StartsWith("http") || result.StartsWith('{')))
        {
            // 지역 제한 · 삭제된 곡 — 어떤 클라이언트 · 로그인으로도 안 열린다 (yt-dlp 를 올려도 소용없음)
            if (err.Contains("Video unavailable") || err.Contains("This video is not available") || err.Contains("content isn't available"))
                throw new UnplayableException(err.Trim());
            throw new InvalidOperationException($"yt-dlp 실패: {err.Trim()}");
        }
        Log.Info($"yt-dlp 주소 {videoId}: {swYt.ElapsedMilliseconds} ms{(args.Contains("player_skip") ? " (빠른 길)" : "")}{(YtDlpPath == YtDlpDirExe ? " · 폴더판" : "")}");
        return result;
    }

    private async Task EnsureYtDlp(CancellationToken ct)
    {
        if (File.Exists(YtDlpDirExe))
        {
            MaybeUpdate();
            return;
        }
        await _ytdlpGate.WaitAsync(ct);
        try
        {
            if (File.Exists(YtDlpDirExe)) return;
            try
            {
                Log.Info("yt-dlp 폴더판 내려받는 중…");
                var zip = await _http.GetByteArrayAsync("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp_win.zip", ct);
                var dir = IOPath.GetDirectoryName(YtDlpDirExe)!;
                var tmp = dir + ".part";
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                using (var ms = new MemoryStream(zip))
                    System.IO.Compression.ZipFile.ExtractToDirectory(ms, tmp, true);
                // 압축 안에 폴더가 하나 더 있으면 그 안의 것을 쓴다
                var exe = Directory.GetFiles(tmp, "yt-dlp.exe", SearchOption.AllDirectories).FirstOrDefault()
                          ?? throw new InvalidOperationException("압축 안에 yt-dlp.exe 없음");
                var root = IOPath.GetDirectoryName(exe)!;
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                Directory.Move(root, dir);
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Log.Info($"yt-dlp 폴더판 준비됨 ({zip.Length / 1024 / 1024} MB)");
                return;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.Warn($"yt-dlp 폴더판 실패 → 한 파일판: {e.Message}"); }
            if (File.Exists(YtDlpOneFile)) return;
            Log.Info("yt-dlp 내려받는 중…");
            var bytes = await _http.GetByteArrayAsync(
                "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe", ct);
            var part = YtDlpOneFile + ".part";
            await File.WriteAllBytesAsync(part, bytes, ct);
            File.Move(part, YtDlpOneFile, true);
            Log.Info($"yt-dlp 준비됨 ({bytes.Length / 1024 / 1024} MB)");
        }
        finally
        {
            _ytdlpGate.Release();
        }
    }
}

/// <summary>이 지역에서 막혔거나 지워진 곡 — 다시 해도 안 열리니 건너뛴다</summary>
public sealed class UnplayableException(string message) : Exception(message);
