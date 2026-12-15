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
var input = System.Text.Encoding.UTF8.GetBytes("[" + string.Join(",", Enumerable.Repeat(shelf, 6)) + "]");
var parse = Core("InnerTube").GetMethod("ParseShelves", BindingFlags.NonPublic | BindingFlags.Static)!;
void Parse()
{
    var shelves = (IList)parse.Invoke(null, [JsonNode.Parse(input), true])!;
    Check(shelves.Count == 6 && ((IList)Core("Shelf").GetProperty("Items")!.GetValue(shelves[5])!).Count == 30, "parse");
}
for (int i = 0; i < 20; i++) Parse();
await Measure("home JSON (180 cards)", 31, () => { Parse(); return Task.CompletedTask; });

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
