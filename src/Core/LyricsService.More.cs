using System.Net;
using System.Text.RegularExpressions;

namespace OneMusic.Core;

/// <summary>
/// 지니(한국 곡) · 넷이즈(일본 · 해외 곡). 곡 번호로 묻는 게 아니라 검색이라, 가수와 제목이 맞고
/// 라이브 · 리믹스 같은 다른 판이 아닐 때만 쓴다 — 틀린 가사보다 없는 편이 낫다
/// </summary>
public sealed partial class LyricsService
{
    private static readonly Regex GenieRow = new(@"<tr[^>]*\bsongid=""(\d+)"".*?</tr>", RegexOptions.Singleline);
    private static readonly Regex GenieTitle = new(@"class=""title[^""]*""[^>]*\btitle=""([^""]*)""");
    private static readonly Regex GenieArtist = new(@"class=""artist[^""]*""[^>]*>([^<]*)<");

    private async Task<LyricsResult?> Genie(Track t, CancellationToken ct)
    {
        var artists = ArtistNames(t.Artist);
        foreach (var query in Queries(t))
        {
            var html = await _http.GetStringAsync("https://www.genie.co.kr/search/searchSong?query=" + Uri.EscapeDataString(query), ct);
            var ids = GenieRow.Matches(html)
                .Select(m => (Id: m.Groups[1].Value,
                    Title: WebUtility.HtmlDecode(GenieTitle.Match(m.Value).Groups[1].Value).Trim(),
                    Artist: WebUtility.HtmlDecode(GenieArtist.Match(m.Value).Groups[1].Value).Trim()))
                .Where(x => ArtistScore(artists, x.Artist) > 0.9)
                .Select(x => (x.Id, Score: TitleScore(t.Title, x.Title)))
                .Where(x => x.Score > 0).OrderByDescending(x => x.Score).Select(x => x.Id).Distinct().Take(3).ToList();
            foreach (var id in ids)
            {
                var lines = GenieLines(await _http.GetStringAsync("https://dn.genie.co.kr/app/purchase/get_msl.asp?path=a&songid=" + id, ct));
                if (Usable(t, lines)) return Synced(lines);
            }
            if (ids.Count > 0) return null;
        }
        return null;
    }

    /// <summary>null({"밀리초":"가사", …}) — 가사가 없으면 'NOT FOUND LYRICS'</summary>
    internal static List<LyricLine>? GenieLines(string body)
    {
        int from = body.IndexOf('{'), to = body.LastIndexOf('}');
        if (from < 0 || to <= from) return null;
        try
        {
            return JsonNode.Parse(body[from..(to + 1)]) is not JsonObject o ? null : o
                .Where(x => int.TryParse(x.Key, out _))
                .Select(x => new LyricLine(int.Parse(x.Key), WebUtility.HtmlDecode(x.Value.Str() ?? "").Trim()))
                .OrderBy(x => x.TimeMs).ToList();
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private async Task<LyricsResult?> NetEase(Track t, CancellationToken ct)
    {
        var artists = ArtistNames(t.Artist);
        foreach (var query in Queries(t))
        {
            var found = await NetEaseGet("search/get?type=1&limit=10&s=" + Uri.EscapeDataString(query), ct);
            var ids = (found.P("result", "songs") as JsonArray ?? new JsonArray())
                .Where(x => ArtistScore(artists, string.Join(", ", (x.P("artists") as JsonArray ?? new JsonArray()).Select(a => a.P("name").Str()))) > 0.9)
                .Select(x => (Id: x.P("id")?.GetValue<long>() ?? 0, Score: TitleScore(t.Title, x.P("name").Str() ?? ""),
                    Off: t.DurationSec <= 0 ? 0 : Math.Abs((x.P("duration")?.GetValue<double>() ?? 0) / 1000 - t.DurationSec)))
                .Where(x => x.Score > 0 && x.Off <= 5)
                .OrderByDescending(x => x.Score).ThenBy(x => x.Off).Take(3).ToList();
            foreach (var (id, _, _) in ids)
            {
                var lines = NetEaseLines((await NetEaseGet($"song/lyric?id={id}&lv=-1&kv=-1&tv=-1", ct)).P("lrc", "lyric").Str());
                if (Usable(t, lines)) return Synced(lines);
            }
            if (ids.Count > 0) return null;
        }
        return null;
    }

    private async Task<JsonNode?> NetEaseGet(string path, CancellationToken ct)
    {
        var json = JsonNode.Parse(await _http.GetStringAsync("https://music.163.com/api/" + path, ct));
        // 막혔을 때도 200 으로 온다 — '없음' 으로 기억하지 않게 오류로 넘긴다
        if (json.P("code")?.GetValue<int>() is { } code && code != 200) throw new HttpRequestException($"code {code}");
        return json;
    }

    private static readonly Regex Credit = new(
        @"^\s*(?:[^:：]{0,16}(?:作词|作曲|作詞|编曲|編曲|制作|製作|混音|母带|录音|监制|和声|吉他|贝斯|鼓|键盘|出品|发行|企划|词|曲|詞)[^:：]{0,16}|lyrics?|[a-z &/]{2,30} by|OP|SP)\s*[:：]",
        RegexOptions.IgnoreCase);

    private static readonly Regex HeadCredit = new(@"^[^:：]{1,40}(?:：|\s:\s)");

    /// <summary>만든 사람 줄('作词 : …')을 뺀다. 연주곡이면 '纯音乐，请欣赏' 한 줄만 온다</summary>
    internal static List<LyricLine>? NetEaseLines(string? lrc)
    {
        var lines = Parse(lrc);
        if (lines == null || lines.Any(l => l.Text.Contains("纯音乐") || l.Text.Contains("暂无歌词"))) return null;
        // 맨 앞에 이어지는 '맡은 일：이름' 줄은 무슨 말이든 만든 사람이다
        var head = lines.TakeWhile(l => l.Text.Length == 0 || HeadCredit.IsMatch(l.Text)).Count();
        lines.RemoveRange(0, head);
        lines.RemoveAll(l => Credit.IsMatch(l.Text));
        return lines;
    }

    /// <summary>줄이 몇 개는 있고, 원어이고, 곡이 끝난 뒤까지 이어지지 않는지(다른 판의 가사)</summary>
    private static bool Usable(Track t, List<LyricLine>? lines) =>
        lines != null && lines.Count(l => l.Text.Length > 0) >= 4 && lines.Any(l => l.TimeMs > 0) &&
        (t.DurationSec <= 0 || lines.Last(l => l.Text.Length > 0).TimeMs <= (t.DurationSec + 3) * 1000) &&
        ScriptMatches(t, string.Join('\n', lines.Select(l => l.Text)));

    /// <summary>'가수 제목', 안 나오면 제목만</summary>
    private static IEnumerable<string> Queries(Track t)
    {
        var title = Clean(t.Title);
        var artist = Regex.Split(t.Artist, @",| 및 | & |\s*\(")[0].Trim();
        return new[] { $"{artist} {title}".Trim(), title }.Distinct();
    }

    private static readonly Regex Bracket = new(@"\s*[\(\[（]([^\)\]）]*)[\)\]）]");
    private static readonly Regex Version = new(@"\b(live|inst(?:rumental)?|remix|acoustic|demo|sped up|slowed|a cappella|karaoke|mr|piano|orchestral|remaster(?:ed)?|ver(?:sion)?)\b|라이브|리믹스|어쿠스틱|연주|반주|ライブ", RegexOptions.IgnoreCase);

    /// <summary>제목이 같은 곡인지: 3 = 글자 그대로, 2 = 괄호 속 다른 이름까지 보면 같음, 0 = 다른 곡이거나 다른 판(라이브 · 리믹스 …)</summary>
    internal static int TitleScore(string ours, string theirs)
    {
        ours = Clean(ours);
        theirs = Clean(theirs);
        string Kinds(string s) => string.Join(",", Version.Matches(s).Select(m => m.Value.ToLowerInvariant()).Distinct().Order());
        // 리마스터는 가사 시간이 같다
        if (Kinds(ours).Replace("remastered", "").Replace("remaster", "") != Kinds(theirs).Replace("remastered", "").Replace("remaster", "")) return 0;
        if (Letters(ours) is { Length: > 0 } a && a == Letters(theirs)) return 3;
        return Names(ours).Intersect(Names(theirs)).Any() ? 2 : 0;
    }

    /// <summary>'Through the Night (밤편지)' → 두 이름. 판 이름(Live …)은 이름이 아니다</summary>
    private static IEnumerable<string> Names(string s) =>
        Bracket.Matches(s).Select(m => m.Groups[1].Value).Where(x => !Version.IsMatch(x)).Append(Bracket.Replace(s, "")).Select(Letters).Where(x => x.Length > 1);

    private static string Letters(string s) => new(s.Normalize(System.Text.NormalizationForm.FormKC).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
