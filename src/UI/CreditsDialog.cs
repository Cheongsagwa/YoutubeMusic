using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>노래 크레딧 — 곡 정보와 역할마다 이름을 블록으로 (YT Music 의 크레딧 대화상자 내용)</summary>
public static class CreditsDialog
{
    private static int _gen;

    public static async void Show(string browseId)
    {
        var my = ++_gen;
        SongCredits? credits;
        try { credits = await InnerTube.Instance.Credits(browseId); }
        catch (Exception e)
        {
            Log.Warn($"크레딧 불러오기 실패: {e.Message}");
            if (my == _gen) Toast.Show("크레딧을 불러오지 못함");
            return;
        }
        if (my != _gen) return;
        if (credits == null) { Toast.Show("크레딧 정보가 없는 곡"); return; }
        var blocks = (Grid)Build(credits);
        await OneDialog.Show(credits.Heading, EdgeMask.PanelViewport(new ScrollViewer
        {
            Content = blocks,
            MaxHeight = OneDialog.Room - 110,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        }), "", close: "", width: 480, parts: blocks.Children);
    }

    /// <summary>곡 정보 블록 + 역할마다 한 블록 (두 칸씩, 하나 남으면 넓게)</summary>
    internal static FrameworkElement Build(SongCredits c)
    {
        var g = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
        for (var i = 0; i < 2; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Add(FrameworkElement content, int row, int col, int span, double pad)
        {
            while (g.RowDefinitions.Count <= row) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var block = new Border { CornerRadius = new CornerRadius(18), Background = Theme.B(Theme.Chip), Padding = new Thickness(pad), Child = content };
            Grid.SetRow(block, row);
            Grid.SetColumn(block, col);
            Grid.SetColumnSpan(block, span);
            g.Children.Add(block);
        }
        var first = 0;
        if (c.Title.Length > 0)
        {
            var song = new Grid { ColumnSpacing = 14 };
            song.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            song.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            song.Children.Add(new Cover(c.Thumb, 72, 72, 128, 12) { VerticalAlignment = VerticalAlignment.Top });
            // 제목이 짧으면 그림 가운데, 길면 그림 첫 줄부터 아래로 늘어난다
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            text.Children.Add(Whole(c.Title, 16, FontWeights.Bold, Theme.OnSurface));
            foreach (var line in new[] { c.Artist, c.Kind })
                if (line.Length > 0) text.Children.Add(Whole(line, 14, FontWeights.Normal, Theme.Secondary));
            Grid.SetColumn(text, 1);
            song.Children.Add(text);
            Add(song, 0, 0, 2, 12);
            first = 1;
        }
        for (var i = 0; i < c.Rows.Count; i++)
        {
            var (role, names) = c.Rows[i];
            var box = new StackPanel { Spacing = 6 };
            if (role.Length > 0)
            {
                var head = new Grid { ColumnSpacing = 7 };
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var icon = Theme.Icon(IconOf(role), 18, Theme.Secondary, stroke: true);
                icon.VerticalAlignment = VerticalAlignment.Top;
                head.Children.Add(icon);
                var label = Whole(role, 13, FontWeights.SemiBold, Theme.Secondary);
                Grid.SetColumn(label, 1);
                head.Children.Add(label);
                box.Children.Add(head);
            }
            box.Children.Add(Whole(names, 15, FontWeights.Bold, Theme.OnSurface));
            var alone = i % 2 == 0 && i == c.Rows.Count - 1;
            Add(box, first + i / 2, i % 2, alone ? 2 : 1, 14);
        }
        return g;
    }

    /// <summary>자르지 않는 글자 — 단어째로 다음 줄에 넘기고, 한 줄보다 긴 단어만 중간에서 바꾼다 (Wrap)</summary>
    private static TextBlock Whole(string text, double size, Windows.UI.Text.FontWeight weight, Color color)
    {
        var t = Theme.Text(text, size, weight, color, 0);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        return t;
    }

    private static string IconOf(string role)
    {
        bool Has(params string[] words) => words.Any(w => role.Contains(w, StringComparison.OrdinalIgnoreCase));
        return Has("메타데이터", "metadata") ? Icons.Building
            : Has("작곡", "작사", "written", "compos") ? Icons.Note
            : Has("프로듀", "produc") ? Icons.Tune
            : Has("연주", "보컬", "perform") ? Icons.Mic
            : Icons.Person;
    }
}
