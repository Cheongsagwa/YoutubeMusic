namespace OneMusic.Core;

/// <summary>재생목록 안에서 곡 찾기 · 순서 바꾸기 (화면에서만 — 원래 재생목록은 그대로)</summary>
internal static class TrackFind
{
    internal static readonly string[] Orders = ["기본 순서", "역순", "제목순", "가수순"];

    private const string Initials = "ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ";
    private const string Finals = " ㄱㄲㄳㄴㄵㄶㄷㄹㄺㄻㄼㄽㄾㄿㅀㅁㅂㅄㅅㅆㅇㅈㅊㅋㅌㅍㅎ";
    private static readonly StringComparer Names = StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("ko-KR"), true);

    internal static List<T> Sort<T>(IReadOnlyList<T> items, int order, Func<T, Track> track) => order switch
    {
        1 => items.Reverse().ToList(),
        2 => items.OrderBy(x => track(x).Title, Names).ToList(),
        3 => items.OrderBy(x => track(x).Artist, Names).ToList(),
        _ => items.ToList(),
    };

    /// <summary>띄어쓰기 · 대소문자는 가리지 않는다</summary>
    internal static string Clean(string? s) => new((s ?? "").Where(c => !char.IsWhiteSpace(c)).Select(char.ToLowerInvariant).ToArray());

    /// <param name="query">Clean 을 거친 말</param>
    internal static bool Match(Track t, string query) =>
        query.Length == 0 || Has(Clean(t.Title), query) || Has(Clean(t.Artist), query) || Has(Clean(t.Album), query);

    private static bool Has(string text, string query)
    {
        for (var at = 0; at + query.Length <= text.Length; at++)
        {
            var i = 0;
            while (i < query.Length && Same(text, at + i, query[i], i == query.Length - 1)) i++;
            if (i == query.Length) return true;
        }
        return false;
    }

    /// <summary>
    /// 한 글자 비교. 낱자음은 초성으로 본다(ㅂㅍㅈ → 밤편지). 마지막 글자는 아직 치는 중일 수 있다:
    /// '바' 는 '밤' 에, '앙' 은 '아이' 에도 맞는다 (다음 글자의 첫소리가 잠깐 받침으로 붙는다)
    /// </summary>
    private static bool Same(string text, int at, char q, bool last)
    {
        var c = text[at];
        if (c == q) return true;
        if (c is < '가' or > '힣') return false;
        int code = c - '가';
        if (q is >= 'ㄱ' and <= 'ㅎ') return Initials[code / 588] == q;
        if (!last || q is < '가' or > '힣') return false;
        int typed = q - '가', final = typed % 28;
        if (final == 0) return code / 28 == typed / 28;
        return code == typed - final && at + 1 < text.Length && text[at + 1] is >= '가' and <= '힣' and var next && Initials[(next - '가') / 588] == Finals[final];
    }
}
