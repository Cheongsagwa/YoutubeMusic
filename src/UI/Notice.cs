namespace OneMusic.UI;

/// <summary>불러오지 못했을 때 — 까닭 한 줄과 [다시 시도]</summary>
internal static class Notice
{
    /// <summary>서버까지 닿지도 못했으면 인터넷 문제다 (응답 코드가 있으면 서버가 거절한 것)</summary>
    internal static bool Offline(Exception e) => e is TaskCanceledException or TimeoutException or HttpRequestException { StatusCode: null };

    internal static string Say(string what, Exception e) => Offline(e) ? $"{what}. 인터넷 연결 확인 필요" : what;

    internal static FrameworkElement Retry(string text, Action again, Thickness margin = default)
    {
        var box = new StackPanel { Spacing = 12, Margin = margin, HorizontalAlignment = HorizontalAlignment.Left };
        box.Children.Add(Theme.Text(text, 14, FontWeights.SemiBold, Theme.Secondary, 3));
        var button = OneDialog.Button("다시 시도", false, again, 34);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        box.Children.Add(button);
        Anim.Appear(box, 0, 6);
        return box;
    }
}
