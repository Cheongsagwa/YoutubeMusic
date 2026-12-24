using System.Net;
using System.Text.RegularExpressions;

namespace OneMusic.Core;

internal static class LyricsTranslation
{
    // No account cookies, titles, track IDs or timestamps go to the translation service.
    private static readonly Lazy<HttpClient> Client = new(() =>
    {
        var handler = Net.Handler();
        handler.UseCookies = false;
        handler.AllowAutoRedirect = false;
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 2_000_000 };
    });

    private static (int Korean, int Letters) Count(string text)
    {
        int korean = 0, letters = 0;
        foreach (var ch in text)
        {
            if (!char.IsLetter(ch)) continue;
            letters++;
            if (ch is >= '가' and <= '힣' or >= 'ㄱ' and <= 'ㅣ' or >= '\u1100' and <= '\u11ff') korean++;
        }
        return (korean, letters);
    }

    internal static bool CanTranslate(IEnumerable<LyricLine> lines)
    {
        int korean = 0, letters = 0;
        foreach (var line in lines)
        {
            var count = Count(line.Text);
            korean += count.Korean;
            letters += count.Letters;
        }
        // Ignore punctuation, timestamps and instrumental markers. Hangul syllables
        // contain more information per character than Latin letters in mixed lyrics.
        return letters > 0 && korean * 4 < letters;
    }

    // ── 문장 묶기 ─────────────────────────────────────────────
    // 가사는 한 문장이 여러 줄로 나뉜다. 줄마다 따로 번역하면 뜻이 끊기므로, 이어지는 줄을 묶어 한 문장으로 보내고
    // 줄마다 씌운 표시(<a i=0>)로 번역문을 다시 줄에 나눈다.

    private const int MaxJoin = 4, PauseMs = 9000;

    private static HashSet<string> Words(string words) => new(words.Split(' '), StringComparer.Ordinal);
    /// <summary>이 말로 시작하는 줄은 앞줄에 이어진다</summary>
    private static readonly HashSet<string> Continues = Words("from that to of with in on at for by who whom which where than like into without under over through until 'til til por que de del sin para con en donde pour qui dans avec sans où dass mit ohne von");
    /// <summary>종속절을 여는 말 (~할 때 · ~라면)</summary>
    private static readonly HashSet<string> Opens = Words("when while if because cause 'cause since as cuando si como quand comme wenn weil");
    private static readonly HashSet<string> And = Words("and but so et y");
    /// <summary>이 말로 끝나는 줄은 뒷줄로 이어진다</summary>
    private static readonly HashSet<string> Dangles = Words("the a an of my your our his her their is are was were i'm you're we're and or but than as if when while because way el la los las un una de que le les des du der die das et y");
    private static readonly HashSet<string> Be = Words("was were is are");
    private static readonly HashSet<string> Subjects = Words("i you he she it we they there this that");
    private static readonly Regex SentenceEnd = new(@"[.!?…。！？][""”’')\]]*$", RegexOptions.CultureInvariant);
    private static readonly Regex JapaneseEnd = new("(よ|ね|さ|わ|ぞ|ぜ|な|です|ます|した|だ|だろう|てる|ている|っけ|かな|い)$", RegexOptions.CultureInvariant);

    private static string[] Split(string text) => text.ToLowerInvariant().Replace('’', '\'').Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(w => new string(w.Where(c => char.IsLetterOrDigit(c) || c == '\'').ToArray())).Where(w => w.Length > 0).ToArray();

    private static bool IsClause(string[] w) =>
        Opens.Contains(w[0]) || w.Length > 1 && (w[0] == "every" && w[1] == "time" || And.Contains(w[0]) && Opens.Contains(w[1]));

    private static bool Continued(string previous, string next, bool first, bool cased)
    {
        if (SentenceEnd.IsMatch(previous)) return false;
        var pair = previous + next;
        if (pair.Any(c => c is >= '\u3040' and <= '\u30ff')) return !JapaneseEnd.IsMatch(previous) || previous.EndsWith("ない", StringComparison.Ordinal);
        if (pair.Any(c => c is >= '\u4e00' and <= '\u9fff')) return false;
        string[] a = Split(previous), b = Split(next);
        if (a.Length == 0 || b.Length == 0) return false;
        if (first && IsClause(a)) return true;
        if (IsClause(b)) return Opens.Contains(b[0]) && !IsClause(a);
        if (Be.Contains(b[0])) return b.Length < 2 || !Subjects.Contains(b[1]); // "Is it love" 는 새 문장
        return previous.EndsWith(',') || cased && char.IsLower(next[0]) || Continues.Contains(b[0]) || Dangles.Contains(a[^1]);
    }

    internal static List<int[]> Sentences(IReadOnlyList<LyricLine> lines)
    {
        bool Foreign(string text) => Count(text) is { Letters: > 0 } n && n.Korean * 4 < n.Letters;
        var texts = lines.Select(l => l.Text.Trim()).ToArray();
        // 모두 소문자로 적은 가사에서는 소문자로 시작한다고 이어지는 줄이 아니다
        bool cased = texts.Count(t => t.Length > 0 && char.IsLower(t[0])) * 2 < texts.Length;
        var groups = new List<int[]>();
        var group = new List<int>();
        for (int i = 0; i < texts.Length; i++)
        {
            if (!Foreign(texts[i])) { Close(); continue; }
            if (group.Count > 0 && (group.Count >= MaxJoin || lines[i].TimeMs - lines[i - 1].TimeMs > PauseMs ||
                texts[i] == texts[i - 1] || !Continued(texts[i - 1], texts[i], group.Count == 1, cased))) Close();
            group.Add(i);
        }
        Close();
        return groups;

        void Close()
        {
            if (group.Count > 0) groups.Add(group.ToArray());
            group.Clear();
        }
    }

    // ── 번역문을 줄로 되돌리기 ───────────────────────────────────

    private static readonly Regex Piece = new(@"<a i=""?(\d+)""?>(.*?)</a>|([^<]+)", RegexOptions.CultureInvariant | RegexOptions.Singleline);
    private static readonly Regex AnyTag = new("<[^>]*>", RegexOptions.CultureInvariant);
    /// <summary>줄 경계에서 잘려 나온 앞말의 꼬리 (아프지 | 만 계속)</summary>
    private static readonly Regex Tail = new(@"^(중|만|어|고|지|며|면|던|요|를|을|은|는|니다|습니다)(?=[\s.,!?]|$)", RegexOptions.CultureInvariant);

    private static string Plain(string html) => WebUtility.HtmlDecode(AnyTag.Replace(html, "")).ReplaceLineEndings(" ").Trim();

    internal static string?[] Restore(string html, int count)
    {
        var result = new string?[count];
        int last = -1;
        foreach (Match m in Piece.Matches(html))
        {
            int index = m.Groups[1].Success && int.TryParse(m.Groups[1].Value, out var n) && n < count ? n : -1;
            var text = Plain(m.Groups[1].Success ? m.Groups[2].Value : m.Groups[3].Value);
            if (last >= 0 && text.Length > 0)
            {
                if (Tail.Match(text) is { Success: true } tail && (index < 0 || tail.Length < text.Length))
                {
                    result[last] += (tail.Value == "중" ? " " : "") + tail.Value;
                    text = text[tail.Length..];
                }
                text = text.TrimStart(' ', '.', ',', '!', '?');
            }
            if (text.Length == 0) continue;
            if (index < 0 && last < 0) continue;
            if (index >= 0) last = index;
            result[last] = result[last] is { } old ? old + " " + text : text;
        }
        return result;
    }

    internal static async Task<List<LyricLine>> TranslateAsync(List<LyricLine> lines, CancellationToken ct,
        Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<string>>>? request = null)
    {
        request ??= SendAsync;
        var texts = lines.Select(l => l.Text.Trim()).ToArray();
        if (texts.Any(t => t.Length > 3000 || t.Contains('\n') || t.Contains('\r'))) throw new InvalidDataException();
        string Html(int i) => WebUtility.HtmlEncode(texts[i]);
        var groups = Sentences(lines);
        string Query(int[] g) => g.Length == 1 ? Html(g[0]) : string.Join(' ', g.Select((i, k) => $"<a i={k}>{Html(i)}</a>"));

        var answers = await Ask(groups.Select(Query)).ConfigureAwait(false);
        var result = new string?[lines.Count];
        foreach (var g in groups)
        {
            var html = answers[Query(g)];
            var parts = g.Length == 1 ? [Plain(html)] : Restore(html, g.Length);
            for (int k = 0; k < g.Length; k++) result[g[k]] = parts[k];
        }
        // 묶어 보낸 문장에서 자리를 잃은 줄만 따로 다시 번역한다
        var lost = groups.Where(g => g.Length > 1).SelectMany(g => g).Where(i => string.IsNullOrWhiteSpace(result[i])).ToArray();
        if (lost.Length > 0)
        {
            var again = await Ask(lost.Select(Html)).ConfigureAwait(false);
            foreach (var i in lost) result[i] = Plain(again[Html(i)]);
        }
        if (groups.SelectMany(g => g).Any(i => string.IsNullOrWhiteSpace(result[i]))) throw new InvalidDataException("Empty translation");
        return lines.Select((line, i) => result[i] is { } text ? new LyricLine(line.TimeMs, text) : line).ToList();

        async Task<Dictionary<string, string>> Ask(IEnumerable<string> queries)
        {
            var found = new Dictionary<string, string>(StringComparer.Ordinal);
            var batch = new List<string>();
            int length = 0;
            foreach (var q in queries.Distinct(StringComparer.Ordinal))
            {
                if (batch.Count > 0 && (length + q.Length > 4000 || batch.Count >= 100)) await Flush().ConfigureAwait(false);
                batch.Add(q);
                length += q.Length;
            }
            await Flush().ConfigureAwait(false);
            return found;

            async Task Flush()
            {
                if (batch.Count == 0) return;
                ct.ThrowIfCancellationRequested();
                var response = await request(batch, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                // Never attach a shifted translation to another timestamp.
                if (response.Count != batch.Count) throw new InvalidDataException("Unexpected translation count");
                for (int i = 0; i < batch.Count; i++) found[batch[i]] = response[i];
                batch.Clear();
                length = 0;
            }
        }
    }

    private static readonly Regex NotWords = new(@"@\S+|https?://\S+", RegexOptions.CultureInvariant);

    /// <summary>댓글처럼 줄이 아니라 글 한 덩어리 — 언급(@이름) · 주소는 빼고 본다</summary>
    internal static bool CanTranslate(string text) => CanTranslate([new LyricLine(0, NotWords.Replace(text, ""))]);

    /// <summary>글 한 덩어리 번역. 문단을 통째로 보내고 줄바꿈은 지킨다</summary>
    internal static async Task<string> TranslateTextAsync(string text, CancellationToken ct,
        Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<string>>>? request = null)
    {
        var html = string.Join("<br>", text.ReplaceLineEndings("\n").Split('\n').Select(WebUtility.HtmlEncode));
        var answer = await (request ?? SendAsync)([html], ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (answer.Count != 1) throw new InvalidDataException("Unexpected translation count");
        var result = string.Join('\n', Regex.Split(answer[0], @"\s*<br\s*/?>\s*", RegexOptions.IgnoreCase).Select(Plain)).Trim();
        return result.Length > 0 ? result : throw new InvalidDataException("Empty translation");
    }

    private static async Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        const string endpoint = "https://translate.googleapis.com/translate_a/t?client=gtx&sl=auto&tl=ko&format=html";
        async Task<HttpResponseMessage> Post()
        {
            using var body = new FormUrlEncodedContent(texts.Select(t => new KeyValuePair<string, string>("q", t)));
            var res = await Client.Value.PostAsync(endpoint, body, ct).ConfigureAwait(false);
            try { return res.EnsureSuccessStatusCode(); }
            catch { res.Dispose(); throw; }
        }
        HttpResponseMessage first;
        try { first = await Post().ConfigureAwait(false); }
        catch (HttpRequestException)
        {
            // 잠깐 끊긴 연결은 한 번만 다시
            await Task.Delay(400, ct).ConfigureAwait(false);
            first = await Post().ConfigureAwait(false);
        }
        using var response = first;
        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (JsonNode.Parse(json) is not JsonArray items) throw new InvalidDataException();
        // 원문 언어를 자동으로 찾을 때는 항목마다 [번역, 언어]
        return items.Select(x => (x is JsonArray pair ? pair[0] : x)?.GetValue<string>() ?? "").ToList();
    }
}
