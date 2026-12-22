using System.Text;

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

    internal static async Task<List<LyricLine>> TranslateAsync(List<LyricLine> lines, CancellationToken ct,
        Func<string, CancellationToken, Task<string>>? request = null)
    {
        request ??= SendAsync;
        var translations = new Dictionary<string, string>(StringComparer.Ordinal);
        var batch = new List<string>();
        int length = 0;
        async Task Flush()
        {
            if (batch.Count == 0) return;
            ct.ThrowIfCancellationRequested();
            var response = await request(string.Join('\n', batch), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var parts = response.TrimEnd('\r', '\n').ReplaceLineEndings("\n").Split('\n');
            // Never attach a shifted translation to another timestamp.
            if (parts.Length != batch.Count || parts.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("Unexpected translation line count");
            for (int i = 0; i < parts.Length; i++) translations[batch[i]] = parts[i].Trim();
            batch.Clear();
            length = 0;
        }

        foreach (var line in lines)
        {
            ct.ThrowIfCancellationRequested();
            var text = line.Text.Trim();
            var count = Count(text);
            if (count.Letters == 0 || count.Korean * 4 >= count.Letters || !translations.TryAdd(text, text)) continue;
            if (text.Length > 3000 || text.Contains('\n') || text.Contains('\r')) throw new InvalidDataException();
            if (length + text.Length + 1 > 3000) await Flush().ConfigureAwait(false);
            batch.Add(text);
            length += text.Length + 1;
        }
        await Flush().ConfigureAwait(false);
        return lines.Select(line => translations.TryGetValue(line.Text.Trim(), out var text)
            ? new LyricLine(line.TimeMs, text) : line).ToList();
    }

    private static async Task<string> SendAsync(string text, CancellationToken ct)
    {
        const string endpoint = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=ko&dt=t";
        using var body = new FormUrlEncodedContent(new Dictionary<string,string> { ["q"] = text });
        using var response = await Client.Value.PostAsync(endpoint, body, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (JsonNode.Parse(json)?[0] is not JsonArray segments) throw new InvalidDataException();
        var result = new StringBuilder();
        foreach (var segment in segments)
            if (segment?[0]?.GetValue<string>() is { } part) result.Append(part);
        return result.ToString();
    }
}
