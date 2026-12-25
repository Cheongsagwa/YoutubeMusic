using System.Collections;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json.Nodes;

// 두 빌드의 실제 DLL을 각각 새 프로세스에서 검사한다. WinUI 창, 로그인, 외부 통신은 쓰지 않는다.
var variant = args.Single();
if (variant is not ("before" or "after")) throw new ArgumentException("before | after");
var dir = Path.GetFullPath(Path.Combine("obj", variant));
var data = Path.Combine(dir, "isolated-data");
Directory.CreateDirectory(data);
Environment.SetEnvironmentVariable("ONEMUSIC_DATA", data);
File.WriteAllText(Path.Combine(data, "loudness.json"), """{"saved":4.25}""");
var app = Assembly.LoadFrom(Path.Combine(dir, "OneMusic.dll"));
Type Core(string name) => app.GetType("OneMusic.Core." + name, true)!;
const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}
Check((string)Core("Log").GetProperty("AppDataDir")!.GetValue(null)! == data, "isolated Debug build required");
if (variant == "after")
{
    var fitArt = Core("ArtLayout").GetMethod("Fit", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Func<double,double,(double Width,double Height)>>();
    var thumbnail = Core("ArtLayout").GetMethod("Thumbnail", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Func<string,int,string>>();
    Check(thumbnail("//lh3.googleusercontent.com/a=w320-h180-c-rj",156) ==
        "https://lh3.googleusercontent.com/a=s156-rj", "bar request must not crop");
    Check(fitArt(1, 520) == (52d,52d), "square artwork");
    Check(Math.Abs(fitArt(16d/9, 520).Width - 92.44444) < .001, "wide artwork slot");
    foreach (double aspect in new[] { 1, 16d/9, 4d/3, 9d/16, 2.39 })
        for (int available = 120; available <= 900; available++)
        {
            var (width, height) = fitArt(aspect, available);
            if (available < 204) { Check(width == 0 && height == 0, "narrow bar"); continue; }
            Check(width + 172 <= available && height <= 52.0001 &&
                Math.Abs(width / height - aspect) < 0.00001, "bar aspect and title space");
        }
    var capsule = Core("RoundPixels").GetMethod("Capsule", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Func<int,int,Windows.UI.Color,double,byte[]>>();
    var white = Windows.UI.Color.FromArgb(255,255,255,255);
    foreach (double dpi in new[] { 1, 1.25, 1.5, 1.75, 2, 2.5, 3 })
        foreach (var (width, height) in new[] { (5,5), (12,12), (18,18), (52,52), (84,34), (48,28) })
        {
            int w = (int)Math.Round(width * dpi), h = (int)Math.Round(height * dpi);
            var pixels = capsule(w,h,white,0);
            int Alpha(int x, int y) => pixels[(y * w + x) * 4 + 3];
            double area = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int a = Alpha(x,y);
                    Check(a == Alpha(w-1-x,y) && a == Alpha(x,h-1-y), "asymmetric arc");
                    area += a / 255d;
                }
            Check(Alpha(w/2,h/2) == 255 && Alpha(0,0) < 128, "capsule center and corner");
            Check(Math.Abs(area - ((w-h)*h + Math.PI*h*h/4)) < 0.15 * (w+h), "capsule area");
        }
    Console.WriteLine("PASS | bar aspect, title space, capsule symmetry and area at 100-300% DPI");
    var accent = Core("AlbumColor").GetMethod("WaveAccent", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Func<Windows.UI.Color, Windows.UI.Color>>();
    foreach (var sample in new[] { 0x196595, 0x259751, 0xA9181D, 0x909090 })
    {
        var input = Windows.UI.Color.FromArgb(255, (byte)(sample >> 16), (byte)(sample >> 8), (byte)sample);
        var output = accent(input);
        int[] rgb = [output.R, output.G, output.B];
        Check(sample == 0x909090 ? output.Equals(input) : rgb.Max() >= 245 && rgb.Min() <= 55,
            "wave saturation or neutral color");
        Console.WriteLine($"Wave #{sample:X6} -> #{output.R:X2}{output.G:X2}{output.B:X2}");
    }
    {
        var pick = Core("Updater").GetMethod("Pick", BindingFlags.Static | BindingFlags.NonPublic)!;
        string Rel(string tag, bool pre, string asset = "YouTubeMusicSetup.exe", bool draft = false) =>
            $$"""{"tag_name":"{{tag}}","prerelease":{{(pre ? "true" : "false")}},"draft":{{(draft ? "true" : "false")}},"body":"n","assets":[{"name":"{{asset}}","browser_download_url":"u","size":1}]}""";
        string? Got(string json, bool beta, string current)
        {
            var r = pick.Invoke(null, [System.Text.Json.JsonDocument.Parse(json).RootElement, beta, current]);
            return (string?)r?.GetType().GetProperty("Label")!.GetValue(r);
        }
        var stable = Rel("v2.5.16", false);
        var list = $"[{stable},{Rel("v2.5.16.2-beta", true)},{Rel("v2.5.16.1-beta", true)},{Rel("v2.5.15", false)}]";
        var ok = Got(stable, false, "2.5.15") == "2.5.16" && Got(stable, false, "2.5.16.1") == null && Got(Rel("v9.0.0.1-beta", true), false, "2.5.16") == null
            && Got(list, true, "2.5.16") == "2.5.16.2 베타" && Got(list, true, "2.5.16.1") == "2.5.16.2 베타" && Got(list, true, "2.5.16.2") == null
            && Got($"[{Rel("v2.5.17", false)},{Rel("v2.5.16.2-beta", true)}]", true, "2.5.16.2") == "2.5.17"
            // 3.0 부터 시험판은 3.0.0a(태그 v3.0.0-beta) → 3.0.0b → 3.0.0 → 3.0.1a
            && Got($"[{Rel("v3.0.0-beta", true)},{stable}]", true, "2.5.16.13") == "3.0.0a" && Got(Rel("v3.0.0-beta", true), true, "3.0.0a") == null
            && Got($"[{Rel("v3.0.0b", true)},{Rel("v3.0.0-beta", true)}]", true, "3.0.0a") == "3.0.0b"
            && Got($"[{Rel("v3.0.0-beta", true)},{Rel("v3.0.0", false)}]", true, "3.0.0a") == "3.0.0" && Got(Rel("v3.0.0", false), false, "3.0.0b") == "3.0.0"
            // 끝 두 자리 = 정식 번호 + 베타 순번: 3.0.0a → 3.0.01a → 3.0.02a → 3.0.0 → 3.0.11a → 3.0.1
            && Got($"[{Rel("v3.0.01-beta", true)},{Rel("v3.0.0-beta", true)}]", true, "3.0.0a") == "3.0.01a" && Got(Rel("v3.0.01-beta", true), true, "2.5.16.13") == "3.0.01a"
            && Got(Rel("v3.0.02-beta", true), true, "3.0.01a") == "3.0.02a" && Got(Rel("v3.0.0-beta", true), true, "3.0.01a") == null
            && Got($"[{Rel("v3.0.02-beta", true)},{Rel("v3.0.0", false)}]", true, "3.0.01a") == "3.0.0" && Got(Rel("v3.0.02-beta", true), true, "3.0.0") == null
            && Got(Rel("v3.0.11-beta", true), true, "3.0.0") == "3.0.11a" && Got(Rel("v3.0.1", false), true, "3.0.11a") == "3.0.1"
            && Got(Rel("v3.0.0", false), false, "2.5.16") == "3.0.0" && Got($"[{Rel("v3.0.0", false)},{Rel("v3.0.0b", true)}]", true, "3.0.0") == null
            && Got(Rel("v3.0.0b", true), false, "2.5.16") == null && Got($"[{Rel("v3.0.1a", true)},{Rel("v3.0.0", false)}]", true, "3.0.0") == "3.0.1a"
            && Got($"[{Rel("v3.0.0", false, draft: true)},{Rel("v2.9.0", false, "other.zip")},{stable}]", true, "2.5.15") == "2.5.16";
        if (!ok) throw new Exception("업데이트 채널");
        Console.WriteLine("PASS | stable and beta update channels");
    }
    var parseLyrics = Core("LyricsService").GetMethod("Parse")!;
    var sampleLines = (IList)parseLyrics.Invoke(null, ["[offset:100]\n[00:01.00][00:03.00]<00:01.00>안녕 <00:01.50>world<00:02.00>\n[00:06.00]other"])!;
    var lineType = Core("LyricLine");
    Check(sampleLines.Count == 3 && (string)lineType.GetProperty("Text")!.GetValue(sampleLines[0])! == "안녕 world", "enhanced LRC spaces");
    var timedWords = (Array)lineType.GetProperty("Words")!.GetValue(sampleLines[1])!;
    Check(timedWords.Length == 2 && (int)Core("LyricWord").GetProperty("TimeMs")!.GetValue(timedWords.GetValue(1))! == 3600 &&
        (int)Core("LyricWord").GetProperty("Start")!.GetValue(timedWords.GetValue(1))! == 3, "repeat and offset");
    Check(((Array)lineType.GetProperty("Words")!.GetValue(sampleLines[2])!).Length == 0, "ordinary LRC");
    var crest = Core("WaveProfile").GetMethod("Crest", BindingFlags.Static | BindingFlags.NonPublic)!.CreateDelegate<Func<float,double,int,float>>();
    foreach (int hz in new[] {60,120,144})
        for (int layer = 0; layer < 3; layer++)
            for (int i=0; i<hz*20; i++)
            {
                float v = crest(83, i/(double)hz, layer);
                Check(v is >= 0 and <= 1 && Math.Abs(crest(83,(i+1)/(double)hz,layer)-v)<0.06, "wave continuity");
            }
    var waveHeight = Core("WaveProfile").GetMethod("Height", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Func<float,double,int,float,float,float>>();
    // 정상 재생 중 양 끝의 의도적인 페이드 영역을 제외하고 진행선 위에 남는 높이를 검사한다.
    float minimum = float.MaxValue;
    foreach (int end in new[] { 128, 403, 960, 1920, 3840 })
        for (int frame = 0; frame < 600; frame++)
            for (int x = 40; x <= end - 40; x += 4)
            {
                float top = 0;
                for (int layer = 0; layer < 3; layer++)
                    top = Math.Max(top, waveHeight(x, frame * 0.1, layer, 2, 13));
                minimum = Math.Min(minimum, top - 2);
            }
    Check(minimum > 0.75f, "wave obscured by progress stroke");
    Console.WriteLine($"PASS | visible wave minimum {minimum:F2} DIP");
    Console.WriteLine("PASS | enhanced LRC timing, repeat, fallback and waveform at 60/120/144 Hz");
}
var settings = Core("Settings").GetProperty("Current")!.GetValue(null);
Core("Settings").GetProperty("CacheLimitMB")!.SetValue(settings, 0);
var type = Core("StreamResolver");
var resolver = type.GetProperty("Instance")!.GetValue(null);
var media = new Media();
using var http = new HttpClient(media);
type.GetField("_media", Hidden)!.SetValue(resolver, http);
var remember = type.GetMethod("Remember", Hidden)!;
var audio = type.GetMethod("Audio")!;
Task<byte[]> Audio(string id, CancellationToken ct = default)
{
    remember.Invoke(resolver, [id, "https://test.invalid/?itag=140&id=" + id]);
    return (Task<byte[]>)audio.Invoke(resolver, [id, false, ct])!;
}
var loudness = new Loudness();
using var player = new HttpClient(loudness);
type.GetField("_player", Hidden)!.SetValue(resolver, player);
Task<double?> Gain(string id) => (Task<double?>)type.GetMethod("Loudness")!.Invoke(resolver, [id, CancellationToken.None])!;
var saved = await Gain("saved");
Console.WriteLine($"{variant} | restored dB = {saved}, requests = {loudness.Requests}");
var requests = loudness.Requests;
var gains = await Task.WhenAll(Gain("shared"), Gain("shared"), Gain("shared"));
Console.WriteLine($"concurrent loudness calls = {loudness.Requests - requests} requests");
if (variant == "after")
{
    Check(saved == 4.25 && requests == 0, "saved gain not read");
    Check(gains.All(x => x == 2.5) && loudness.Requests == 1, "gain request not shared");
}

// 홈에서 쓰는 실제 ParseShelves. 매번 같은 6줄 × 30개 항목의 UTF-8 입력으로 시작한다.
var card = """{"musicTwoRowItemRenderer":{"title":{"runs":[{"text":"노래"}]},"subtitle":{"simpleText":"가수"},"thumbnailRenderer":{"thumbnail":{"thumbnails":[{"url":"art","width":200,"height":200}]}},"navigationEndpoint":{"watchEndpoint":{"videoId":"test"}}}}""";
var shelf = """{"musicCarouselShelfRenderer":{"header":{"musicCarouselShelfBasicHeaderRenderer":{"title":{"simpleText":"추천"}}},"contents":[""" + string.Join(",", Enumerable.Repeat(card, 30)) + "]}}";
var jsonInput = System.Text.Encoding.UTF8.GetBytes("[" + string.Join(",", Enumerable.Repeat(shelf, 6)) + "]");
var parse = Core("InnerTube").GetMethod("ParseShelves", BindingFlags.NonPublic | BindingFlags.Static)!;
void Parse()
{
    var shelves = (IList)parse.Invoke(null, [JsonNode.Parse(jsonInput), true])!;
    Check(shelves.Count == 6 && ((IList)Core("Shelf").GetProperty("Items")!.GetValue(shelves[5])!).Count == 30, "parse");
}
for (int i = 0; i < 20; i++) Parse();
await Measure("home JSON (180 cards)", 31, () => { Parse(); return Task.CompletedTask; });

if (variant == "after")
{
    var home = Core("HomeCache");
    var jar = (CookieContainer)Core("Auth").GetProperty("Cookies")!.GetValue(null)!;
    jar.Add(new Cookie("SAPISID", "test-session", "/", ".youtube.com"));
    // Local format fixtures only. A standard transfer must not mask an upgraded address.
    var canReuse = type.GetMethod("CanReuse", BindingFlags.Static | BindingFlags.NonPublic)!;
    bool Reuse(string tag, int minutes, bool high) => (bool)canReuse.Invoke(null,
        ["https://test.invalid/?itag=" + tag, TimeSpan.FromMinutes(minutes), high])!;
    Check(Reuse("140", 1, false) && !Reuse("140", 1, true) && !Reuse("1410", 1, true)
        && Reuse("141", 59, true) && !Reuse("141", 60, true) && Reuse("774", 59, true) && !Reuse("774", 60, true), "quality URL policy");
    var preference = Core("Settings").GetProperty("HighQuality")!;
    preference.SetValue(settings, false);
    await Audio("upgrade");
    await Audio("normal2");
    await Audio("normal3");
    preference.SetValue(settings, true);
    if ((bool)type.GetProperty("PremiumReady")!.GetValue(resolver)!)
    {
        remember.Invoke(resolver, ["upgrade", "https://test.invalid/?itag=141&c=WEB_REMIX"]);
        int startRequests = media.Requests;
        await (Task<byte[]>)audio.Invoke(resolver, ["upgrade", false, CancellationToken.None])!;
        var stats = (List<(string,string)>)type.GetMethod("Info")!.Invoke(resolver, ["upgrade"])!;
        Check(media.Requests > startRequests && stats.Contains(("포맷","AAC · M4A (itag 141)")) &&
            stats.Any(x=>x.Item2.Contains("256kbps")), "ordinary memory cache blocked high quality");
        var other = (List<(string,string)>)type.GetMethod("Info")!.Invoke(resolver, ["normal3"])!;
        Check(other.Contains(("포맷","AAC · M4A (itag 140)")) && other.Contains(("출처","YouTube")) &&
            stats.Contains(("출처","YouTube Music")), "cross-track stats");
        Console.WriteLine("PASS | 128 to 256 cache upgrade, independent playback stats");
    }
    var key = (string)home.GetMethod("Key")!.Invoke(null, null)!;
    home.GetMethod("Clear")!.Invoke(null, null);
    home.GetMethod("Save")!.Invoke(null, [key, parse.Invoke(null, [JsonNode.Parse(jsonInput), true])]);
    async Task<IList?> ReadHome(string account)
    {
        var task = (Task)home.GetMethod("Read")!.Invoke(null, [account])!;
        await task;
        return (IList?)task.GetType().GetProperty("Result")!.GetValue(task);
    }
    IList? rows = null;
    for (int i=0; i<100 && rows == null; i++) { await Task.Delay(10); rows = await ReadHome(key); }
    Check(rows?.Count == 2 && ((IList)Core("Shelf").GetProperty("Items")!.GetValue(rows[0])!).Count == 12, "home snapshot bounds");
    Check(await ReadHome("other-account") == null, "cross-account preview");
    // 로그인이 풀린 순간 한 번만 알리고, 살아났다가 또 풀리면 다시 알린다
    {
        var lost = 0;
        Action count = () => lost++;
        var tube = Core("InnerTube").GetProperty("Instance")!.GetValue(null)!;
        var set = Core("InnerTube").GetMethod("SetLoggedOut", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var signal = Core("Auth").GetEvent("SessionLost")!;
        signal.AddEventHandler(null, count);
        foreach (var value in new[] { true, true, false, false, true }) set.Invoke(tube, new object[] { value });
        set.Invoke(tube, new object[] { false });
        signal.RemoveEventHandler(null, count);
        if (lost != 2) throw new Exception($"session lost {lost}");
        Console.WriteLine("PASS session lost signal");
    }
    Core("Auth").GetMethod("Logout")!.Invoke(null, null);
    Check(await ReadHome(key) == null, "logout cache clear");
    string url = "https://test.invalid/cover";
    var dirArt = Directory.CreateDirectory(Path.Combine(data, "cache", "art"));
    var artPath = Path.Combine(dirArt.FullName, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url))));
    File.WriteAllBytes(artPath, [1,2,3]);
    var art = await (Task<byte[]>)Core("ImageCache").GetMethod("Get")!.Invoke(null,[url])!;
    Check(art.SequenceEqual(new byte[]{1,2,3}), "art disk hit");
    Console.WriteLine("PASS | bounded home preview, account isolation, logout, cover cache");
}
await Audio("warmup");
var seq = 0;
await Measure("audio (6 MiB, 40 ms per body)", 11, async () =>
{
    var response = await Audio("test" + seq++);
    Check(response.AsSpan().SequenceEqual(media.Bytes), "byte mismatch");
});
var before = media.Requests;
using var source = new CancellationTokenSource();
var first = Audio("shared");
var second = Audio("shared", source.Token);
source.Cancel();
try { await second; } catch (OperationCanceledException) { }
var shared = await first;
Check(ReferenceEquals(shared, await Audio("shared")), "cache miss");
Check(media.Requests == before + 3, "duplicate download");
Console.WriteLine($"cancelled one caller = {second.IsCanceled}, shared download intact");
if (variant == "after")
{
    Check(second.IsCanceled, "cancelled wait");
    var read = Core("AudioDownload").GetMethod("Read")!;
    Task<byte[]> Download(string test) => (Task<byte[]>)read.Invoke(null, [http, "https://test.invalid/" + test, null, CancellationToken.None])!;
    foreach (var test in new[] { "whole", "retry", "tail", "small" })
    {
        var result = await Download(test);
        Check(result.Length == media.Size("/" + test) && result.AsSpan().SequenceEqual(media.Bytes.AsSpan(0, result.Length)), test);
    }
    foreach (var test in new[] { "bad-range", "truncated" })
    {
        try { await Download(test); throw new Exception(test + " accepted"); }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { }
    }
    var state = Core("SessionState");
    for (var i = 0; i < 30; i++)
    {
        var snapshot = Activator.CreateInstance(state);
        state.GetProperty("Position")!.SetValue(snapshot, (double)i);
        state.GetMethod(i == 29 ? "Save" : "SaveInBackground")!.Invoke(snapshot, null);
    }
    await Task.Delay(150);
    var last = state.GetMethod("Load")!.Invoke(null, null);
    Check((double)state.GetProperty("Position")!.GetValue(last)! == 29, "old session overwrote final position");
    Console.WriteLine("PASS | range, retry, truncation, cancellation, cache, loudness, session");
    var open = type.GetMethod("OpenAudio")!;
    Task<Stream> Start(string id, CancellationToken token = default)
    {
        remember.Invoke(resolver, [id, "https://test.invalid/" + id + "?itag=140"]);
        return ((Task<Stream>)open.Invoke(resolver, [id, false, token])!).WaitAsync(TimeSpan.FromSeconds(5));
    }
    // Both reads wait on the same unfinished range. They must advance one shared cursor.
    var known = Enumerable.Range(0,64).Select(i => (byte)i).ToArray();
    var backing = Activator.CreateInstance(Core("AudioFile"), [known])!;
    var bufferType = Core("ProgressiveBuffer");
    var buffer = Activator.CreateInstance(bufferType, [backing, new int[] { 0,16,64 }])!;
    var ranges = Activator.CreateInstance(bufferType, [backing, new int[]{0,16,32,64}])!;
    using (var rangeReader = (Stream)bufferType.GetMethod("Open")!.Invoke(ranges, null)!)
    {
        double Loaded() => (double)rangeReader.GetType().GetProperty("BufferedFraction")!.GetValue(rangeReader)!;
        void Ready(int i) => bufferType.GetMethod("Publish")!.Invoke(ranges, [i]);
        Ready(2); Check(Loaded()==0, "tail is not continuous");
        Ready(0); Check(Loaded()==0.25, "buffer gap");
        Ready(1); Check(Loaded()==1, "buffer complete");
        Console.WriteLine("PASS | out-of-order buffer display");
    }
    using (var reader = (Stream)bufferType.GetMethod("Open")!.Invoke(buffer, null)!)
    {
        reader.Position = 16;
        var pair = new byte[16];
        var a = reader.ReadAsync(pair, 0, 8);
        var b = reader.ReadAsync(pair, 8, 8);
        bufferType.GetMethod("Publish")!.Invoke(buffer, [1]);
        await Task.WhenAll(a,b).WaitAsync(TimeSpan.FromSeconds(3));
        Check(reader.Position == 32 && pair.AsSpan().SequenceEqual(known.AsSpan(16,16)), "duplicate pending read");
        Console.WriteLine("PASS | concurrent readers on one cursor returned 16..23 and 24..31");
    }
    var gate = new GatedAudio();
    using var network = new HttpClient(gate);
    type.GetField("_media", Hidden)!.SetValue(resolver, network);
    using (var input = await Start("boundary"))
    {
        Check(input.CanSeek && input.Length == gate.Data.Length, "length");
        var header = new byte[256 * 1024];
        await input.ReadExactlyAsync(header);
        Check(header.AsSpan(12, 4).SequenceEqual("free"u8), "edit list not neutralized");
        input.Position = header.Length - 37;
        var crossing = new byte[513];
        var across = input.ReadAsync(crossing).AsTask();
        var following = new byte[127];
        var consecutive = input.ReadAsync(following).AsTask();
        await Task.Delay(180);
        Console.WriteLine($"Delayed boundary first read = {(across.IsCompletedSuccessfully ? across.Result : -1)}, next pending = {!consecutive.IsCompleted}");
        gate.Next.TrySetResult();
        await Task.WhenAll(across, consecutive).WaitAsync(TimeSpan.FromSeconds(3));
        Check(across.Result == crossing.Length && consecutive.Result == following.Length &&
            crossing.AsSpan().SequenceEqual(gate.Data.AsSpan(header.Length - 37, crossing.Length)) &&
            following.AsSpan().SequenceEqual(gate.Data.AsSpan(header.Length - 37 + crossing.Length, following.Length)), "boundary continuity");
        Console.WriteLine("PASS | delayed range boundary and simultaneous reads");
        gate.Rest.TrySetResult();
        await Audio("boundary");
    }
    gate = new GatedAudio();
    using var seekNetwork = new HttpClient(gate);
    type.GetField("_media", Hidden)!.SetValue(resolver, seekNetwork);
    using (var input = await Start("seek"))
    {
        input.Seek(17 << 20, SeekOrigin.Begin);
        var tail = new byte[300];
        var pending = input.ReadExactlyAsync(tail).AsTask();
        Check(!pending.IsCompleted, "unwritten bytes available");
        gate.Next.TrySetResult();
        await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Check(tail.AsSpan().SequenceEqual(gate.Data.AsSpan(17 << 20, 300)), "seek");
        input.Seek(0, SeekOrigin.End);
        Check(input.ReadByte() == -1, "EOF");
        gate.Rest.TrySetResult();
        var full = await Audio("seek");
        Check(full.AsSpan(20).SequenceEqual(gate.Data.AsSpan(20)), "full bytes");
        Check(gate.Requests == 13, "unexpected duplicate");
    }
    using (var stop = new CancellationTokenSource())
    using (var input = await Start("skip", stop.Token))
    {
        input.Position = 300000;
        await gate.Skipping.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var readLater = input.ReadAsync(new byte[50]).AsTask();
        stop.Cancel();
        try { await readLater.WaitAsync(TimeSpan.FromSeconds(3)); throw new Exception("skip did not abort"); }
        catch (IOException) { }
        Check(gate.Canceled > 0, "HTTP work not canceled");
    }
    var beforeLarge = GC.GetTotalAllocatedBytes(true);
    var slow = Start("late");
    await gate.Pending.Task.WaitAsync(TimeSpan.FromSeconds(3));
    Check(!slow.IsCompleted, "incomplete moov opened");
    gate.Finish.TrySetResult();
    using (var input = await slow) Check(input.CanSeek && input.Length == gate.Data.Length && input is not MemoryStream, "disk fallback");
    var allocatedLarge = GC.GetTotalAllocatedBytes(true) - beforeLarge;
    Console.WriteLine($"20 MiB late moov managed allocations = {allocatedLarge / 1024} KiB");
    Check(allocatedLarge < (8 << 20), "unexpected whole-file allocation");
    Console.WriteLine("PASS | 20 MiB prefix before completion, edit list, seek priority, EOF, shared save, skip, late moov");
    foreach (var name in new[] { "sample", "dash", "long", "opus" })
    {
        var webm = name == "opus";
        var fixture = $"obj/{name}.{(webm ? "webm" : "m4a")}";
        if (!File.Exists(fixture)) continue;
        var mime = webm ? "audio/webm" : "audio/mp4";
        gate.Sample = new(TaskCreationOptions.RunContinuationsAsynchronously);
        gate.Data = File.ReadAllBytes(fixture);
        if (name == "long")
        {
            Core("Settings").GetProperty("CacheLimitMB")!.SetValue(settings, 512);
            await (Task)Core("AudioCache").GetMethod("ClearAsync")!.Invoke(null, null)!;
        }
        using var sample = await Start(name);
        var prefix = new byte[256 * 1024];
        await sample.ReadExactlyAsync(prefix);
        File.WriteAllBytes("obj/prefix.m4a", prefix);
        sample.Position = 0;
        var clock = Stopwatch.StartNew();
        using var sourceStream = sample.AsRandomAccessStream();
        using var winSource = Windows.Media.Core.MediaSource.CreateFromStream(sourceStream, mime);
        var opening = winSource.OpenAsync().AsTask();
        var early = await Task.WhenAny(opening, Task.Delay(2500)) == opening;
        gate.Sample.TrySetResult();
        await opening.WaitAsync(TimeSpan.FromSeconds(6));
        Console.WriteLine($"Windows MediaSource {name} early={early}, elapsed={clock.ElapsedMilliseconds} ms, duration={winSource.Duration}");
        Check(winSource.Duration?.TotalSeconds > 115, "duration");
        Check(early, "Windows waited for the middle of the file");
        using var completed = await ((Task<Stream>)type.GetMethod("PrepareNext", Hidden)!.Invoke(resolver, [name])!);
        if (name == "long") Check(completed is not MemoryStream && completed.Length > (8 << 20), "disk-backed next track");
        using var file = File.Create("obj/rebuilt.m4a");
        await completed.CopyToAsync(file);
        Check(file.Length == gate.Data.Length, "sample size");
        completed.Position = 0;
        using var fullStream = completed.AsRandomAccessStream();
        using var fullSource = Windows.Media.Core.MediaSource.CreateFromStream(fullStream, mime);
        await fullSource.OpenAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(6));
        var item = new Windows.Media.Playback.MediaPlaybackItem(fullSource);
        Check(item.Source.Duration == fullSource.Duration, "prepared item duration");
        Console.WriteLine($"Full file duration={fullSource.Duration}");
        Check(winSource.Duration == fullSource.Duration, "duration changed");
        if (name == "long")
        {
            var cache = Core("AudioCache");
            for (var i=0; i<100 && (long)cache.GetMethod("Size")!.Invoke(null,null)! == 0; i++) await Task.Delay(30);
            Check((long)cache.GetMethod("Size")!.Invoke(null,null)! == gate.Data.Length, "disk cache write");
            var requestsBefore = gate.Requests;
            using var replay = await (Task<Stream>)open.Invoke(Activator.CreateInstance(type, true), [name, false, CancellationToken.None])!;
            Check(replay is not MemoryStream && replay.Length == gate.Data.Length && requestsBefore == gate.Requests, "disk cache replay");
            await (Task)cache.GetMethod("ClearAsync")!.Invoke(null,null)!;
            replay.Position = replay.Length - 1;
            Check(replay.ReadByte() == gate.Data[^1], "cache clear interrupted reader");
            Console.WriteLine("PASS | large pre-open, cache replay, clear during playback");
        }
    }
    {
        // 음질별 캐시: 774 → 새 141 → (높은 음질만 볼 땐 제외) 예전 141 → 140
        var cache = Core("AudioCache");
        await (Task)cache.GetMethod("ClearAsync")!.Invoke(null, null)!;
        Core("Settings").GetProperty("CacheLimitMB")!.SetValue(settings, 512);
        var folder = Directory.CreateDirectory(Path.Combine(data, "cache", "audio")).FullName;
        var readCache = cache.GetMethods(Hidden | BindingFlags.Static).Single(m => m.Name == "Read" && m.GetParameters()[1].ParameterType == typeof(bool));
        async Task<string?> Tag(bool high)
        {
            var task = (Task)readCache.Invoke(null, ["tier", high])!;
            await task;
            var hit = task.GetType().GetProperty("Result")!.GetValue(task);
            return (string?)hit?.GetType().GetField("Item2")!.GetValue(hit);
        }
        void Put(string ext) => File.WriteAllBytes(Path.Combine(folder, "tier" + ext), known);
        Put(".m4a");
        Check(await Tag(true) == null && await Tag(false) == "140", "128k cache tier");
        Put(".hq.m4a");
        Check(await Tag(true) == null && await Tag(false) == "141", "old 256k cache tier");
        Put(".aac.m4a");
        Check(await Tag(true) == "141", "aac cache tier");
        cache.GetMethod("Write", Hidden | BindingFlags.Static)!.Invoke(null, ["tier", backing, "774"]);
        for (var i = 0; i < 100 && File.Exists(Path.Combine(folder, "tier.hq.m4a")); i++) await Task.Delay(30);
        Check(await Tag(true) == "774" && !File.Exists(Path.Combine(folder, "tier.hq.m4a")), "opus cache tier");
        Check((long)cache.GetMethod("Size")!.Invoke(null, null)! == known.Length * 3, "cache size includes webm");
        await (Task)cache.GetMethod("ClearAsync")!.Invoke(null, null)!;
        Console.WriteLine("PASS | opus, aac, old aac, 128k cache tiers");
        // 주소가 없는 디스크 캐시에서도 포맷이 보인다
        foreach (var (tag, format) in new[] { ("774", "Opus · WebM (itag 774)"), ("140", "AAC · M4A (itag 140)") })
        {
            type.GetMethod("SetQuality", Hidden)!.Invoke(resolver, ["fmt" + tag, tag, null]);
            var shown = (List<(string, string)>)type.GetMethod("Info")!.Invoke(resolver, ["fmt" + tag])!;
            Check(shown.Contains(("포맷", format)) && shown.Contains(("출처", "디스크 캐시")), "format row " + tag);
        }
        Console.WriteLine("PASS | format row for cached tracks");
    }
}

static async Task Measure(string title, int n, Func<Task> run)
{
    var ms = new double[n];
    var allocated = new long[n];
    for (int i = 0; i < n; i++)
    {
        var b = GC.GetTotalAllocatedBytes(true);
        var start = Stopwatch.GetTimestamp();
        await run();
        ms[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        allocated[i] = GC.GetTotalAllocatedBytes(true) - b;
    }
    Console.WriteLine($"{title} n={n} | median {ms.Order().ElementAt(n / 2):F2} ms | median allocated {allocated.Order().ElementAt(n / 2) / 1024.0:F1} KiB");
}

sealed class GatedAudio : HttpMessageHandler
{
    public byte[] Data = new byte[20 << 20];
    public int Requests, Canceled;
    public readonly TaskCompletionSource Next = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource Rest = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Sample = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource Skipping = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public GatedAudio()
    {
        new Random(42).NextBytes(Data);
        byte[] prefix = [0,0,0,20,109,111,111,118,0,0,0,12,101,100,116,115,0,0,0,0];
        prefix.CopyTo(Data, 0);
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        Interlocked.Increment(ref Requests);
        var path = req.RequestUri!.AbsolutePath;
        var range = req.Headers.Range!.Ranges.Single();
        int start = (int)range.From!.Value, end = Math.Min((int)range.To!.Value, Data.Length - 1);
        if (start == 0 && path == "/late") Data[0] = 1;
        if (start != 0)
        {
            if (path == "/late") Pending.TrySetResult();
            if (path == "/skip") Skipping.TrySetResult();
            var wait = path switch
            {
                "/skip" => Task.Delay(Timeout.Infinite, ct),
                "/late" => Finish.Task,
                "/dash" when end == Data.Length - 1 => Task.CompletedTask,
                "/sample" or "/long" or "/dash" or "/opus" => Sample.Task,
                "/seek" when start <= (17 << 20) && end >= (17 << 20) => Task.CompletedTask,
                _ when start == 262144 => Next.Task,
                _ when end == Data.Length - 1 => Task.CompletedTask,
                _ => Rest.Task
            };
            try { await wait.WaitAsync(ct); }
            catch (OperationCanceledException) { Interlocked.Increment(ref Canceled); throw; }
        }
        var content = new ByteArrayContent(Data, start, end - start + 1);
        content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, Data.Length);
        return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
    }
}

sealed class Loudness : HttpMessageHandler
{
    public int Requests;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        Interlocked.Increment(ref Requests);
        await Task.Delay(30, ct);
        return new(HttpStatusCode.OK) { Content = new StringContent("""{"playerConfig":{"audioConfig":{"loudnessDb":2.5}}}""") };
    }
}

sealed class Media : HttpMessageHandler
{
    public readonly byte[] Bytes = new byte[6 << 20];
    public int Requests;
    private int _retry;
    public Media() => new Random(2026).NextBytes(Bytes);
    public int Size(string path) => path switch { "/small" => 700, "/tail" => Bytes.Length - 317, _ => Bytes.Length };
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        Interlocked.Increment(ref Requests);
        var path = req.RequestUri!.AbsolutePath;
        var n = Size(path);
        var r = req.Headers.Range!.Ranges.Single();
        var start = (int)r.From!.Value;
        var end = path == "/whole" ? n - 1 : Math.Min((int)r.To!.Value, n - 1);
        if (path == "/retry" && start > 0 && Interlocked.Increment(ref _retry) == 1)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var size = end - start + 1;
        var body = new StreamContent(new DelayedBody(Bytes, start, path == "/truncated" ? size - 1 : size));
        body.Headers.ContentLength = size;
        if (path != "/whole") body.Headers.ContentRange = new ContentRangeHeaderValue(path == "/bad-range" ? 1 : start, end, n);
        return Task.FromResult(new HttpResponseMessage(path == "/whole" ? HttpStatusCode.OK : HttpStatusCode.PartialContent) { Content = body });
    }
}

sealed class DelayedBody(byte[] bytes, int start, int length) : MemoryStream(bytes, start, length, false)
{
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        await Task.Delay(40, ct);
        return Read(buffer.Span);
    }
    public override async Task CopyToAsync(Stream target, int bufferSize, CancellationToken ct)
    {
        await Task.Delay(40, ct);
        base.WriteTo(target);
    }
}
