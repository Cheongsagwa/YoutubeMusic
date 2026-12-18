namespace OneMusic.Core;

internal static class ArtLayout
{
    internal static string? Thumbnail(string? url, int size)
    {
        if (string.IsNullOrEmpty(url)) return url;
        if (url.StartsWith("//")) url = "https:" + url;
        // 가로·세로를 따로 강제하지 않고 긴 변만 요청한다.
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            (uri.Host.EndsWith(".googleusercontent.com") || uri.Host.EndsWith(".ggpht.com")))
            return System.Text.RegularExpressions.Regex.Replace(url, @"=w\d+-h\d+(?:-c\b)?", $"=s{size}");
        return url;
    }

    internal static (double Width, double Height) Fit(double aspect, double available)
    {
        if (!double.IsFinite(aspect) || aspect <= 0) aspect = 1;
        // 곡 정보 110, 간격 14, 더보기 48을 먼저 확보한다.
        double limit = Math.Clamp(available - 172, 0, 120);
        if (limit < 32) return (0, 0);
        double width = Math.Min(52 * aspect, limit);
        return (width, width / aspect);
    }
}
