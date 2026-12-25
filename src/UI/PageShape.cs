using System.Text.Json;
using OneMusic.Core;

namespace OneMusic.UI;

/// <summary>ShelvesView.BuildShelf 가 셸프를 그리는 모양</summary>
internal enum ShelfKind { Cards, Two, Quick, Buttons, ButtonGrid, CardGrid, List }

/// <param name="Title">제목 글자 폭 (0 이면 제목 없음)</param>
/// <param name="Text">카드 그림 아래 글자 칸의 높이</param>
internal sealed record ShelfShape(ShelfKind Kind, int Title, int Count, int Text = 36, bool Wide = false, bool Avatar = false, bool Strap = false);

/// <summary>화면의 배치만 — 곡 이름 같은 내용은 담지 않는다</summary>
/// <param name="Chips">칩마다 폭</param>
/// <param name="Heading">화면 제목 글자 폭</param>
internal sealed record PageShape(int[] Chips, ShelfShape[] Shelves, int Heading = 0, int Nav = 0, bool Icons = false)
{
    internal static ShelfKind KindOf(Shelf s) =>
        s.List && s.Tracks is { Count: > 0 } ? ShelfKind.List
        : s.Grid ? s.Buttons != null ? ShelfKind.ButtonGrid : ShelfKind.CardGrid
        : s.Buttons != null ? ShelfKind.Buttons
        : s.Tracks != null && s.Tracks.Count >= 4 && s.Tracks.Count == s.Items.Count ? ShelfKind.Quick
        : s.Strapline != null || s.Title is "다시 듣기" or "Listen again" ? ShelfKind.Two : ShelfKind.Cards;

    private static Size Measure(string text, double size, int lines = 1, double width = double.PositiveInfinity)
    {
        var t = Theme.Text(text, size, FontWeights.Bold, Colors.White, lines);
        t.Measure(new Size(width, double.PositiveInfinity));
        return t.DesiredSize;
    }

    internal static PageShape Of(HomeData page)
    {
        ShelfShape One(Shelf s)
        {
            var kind = KindOf(s);
            var mine = s.Strapline != null && ShelvesView.Me.Length > 0 && s.Strapline == ShelvesView.Me;
            double side = kind == ShelfKind.CardGrid ? 166 : 196, text = 0;
            var wide = kind == ShelfKind.Cards && s.Items.Count > 0 && s.Items[0].Wide;
            if (kind is ShelfKind.Cards or ShelfKind.CardGrid)
                foreach (var c in s.Items.Take(8))
                {
                    var w = wide ? side * 16 / 9 : side;
                    var sub = ShelvesView.WithoutMe(c.Subtitle);
                    text = Math.Max(text, Measure(c.Title, 14, 2, w).Height + (sub.Length > 0 ? 2 + Measure(sub, 14, 2, w).Height : 0));
                }
            var count = kind switch
            {
                ShelfKind.Buttons or ShelfKind.ButtonGrid => s.Buttons!.Count,
                ShelfKind.List => s.Tracks!.Count,
                _ => s.Items.Count,
            };
            return new(kind, s.Title.Length > 0 ? (int)Measure(s.Title, Theme.Heading).Width : 0, Math.Min(count, 24), (int)Math.Round(text),
                wide, s.Avatar != null && !mine, s.Strapline != null && !mine);
        }
        return new(page.Chips.Take(12).Select(c => (int)Measure(c.Text, 14).Width + 32).ToArray(), page.Shelves.Take(4).Select(One).ToArray(),
            string.IsNullOrEmpty(page.Title) ? 0 : (int)Measure(page.Title, 36).Width, Math.Min(page.Buttons.Count, 40),
            page.Buttons.Count is > 0 and <= 4 && page.Buttons.All(b => ShelvesView.NavIcon(b) != null));
    }

    // ── 마지막으로 본 배치 ── 유튜브가 주는 구성은 그때그때 달라서, 지난번 모양이 가장 잘 맞는다
    private static readonly string Path = IOPath.Combine(Log.AppDataDir, "page-shapes.json");
    private static readonly object Gate = new();
    private static Dictionary<string, PageShape>? _seen;
    private static Dictionary<string, PageShape> Seen
    {
        get
        {
            if (_seen != null) return _seen;
            try
            {
                var f = new FileInfo(Path);
                if (f.Exists && f.Length < 262144) _seen = JsonSerializer.Deserialize<Dictionary<string, PageShape>>(File.ReadAllBytes(Path));
            }
            catch { }
            _seen ??= new();
            // 손상된 파일의 빈 칸은 버린다
            foreach (var k in _seen.Where(x => x.Value is not { Chips: not null, Shelves: not null } || x.Value.Shelves.Any(s => s == null)).Select(x => x.Key).ToList()) _seen.Remove(k);
            return _seen;
        }
    }

    private static string Key(string id, string? param) => param == null ? id : id + "|" + param;

    internal static PageShape Get(string id, string? param = null) =>
        Seen.TryGetValue(Key(id, param), out var exact) ? exact : Default(id, param);

    internal static void Remember(string id, string? param, HomeData page)
    {
        // 아티스트마다 다른 주소까지 쌓지 않는다
        if (!id.StartsWith("FEmusic_") || (page.Shelves.Count == 0 && page.Buttons.Count == 0)) return;
        var (seen, key, shape) = (Seen, Key(id, param), Of(page));
        if (!seen.ContainsKey(key) && seen.Count >= 60) seen.Remove(seen.Keys.First());
        seen[key] = shape;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(seen);
        _ = Task.Run(() =>
        {
            try
            {
                lock (Gate)
                {
                    File.WriteAllBytes(Path + ".tmp", bytes);
                    File.Move(Path + ".tmp", Path, true);
                }
            }
            catch { }
        });
    }

    /// <summary>처음 여는 화면</summary>
    private static PageShape Default(string id, string? param)
    {
        static ShelfShape S(ShelfKind kind, int title, int count) => new(kind, title, count);
        int[] chips = [84, 60, 100, 60, 60, 72];
        return id switch
        {
            "FEmusic_home" => new(chips, [S(ShelfKind.Two, 120, 20), S(ShelfKind.Quick, 120, 12)]),
            "FEmusic_explore" => new([], [S(ShelfKind.Cards, 200, 10), S(ShelfKind.Buttons, 190, 24)], Nav: 3, Icons: true),
            "FEmusic_library_landing" => new(chips[..4], [S(ShelfKind.CardGrid, 0, 24)]),
            "FEmusic_history" => new([], [S(ShelfKind.List, 60, 16)]),
            "FEmusic_moods_and_genres" => new([], [S(ShelfKind.ButtonGrid, 190, 12), S(ShelfKind.ButtonGrid, 60, 24)], Heading: 240),
            _ when id.StartsWith("FEmusic_library") || id.StartsWith("FEmusic_liked") => new(chips[..4], [S(ShelfKind.CardGrid, 0, 24)]),
            _ when id.StartsWith("FEmusic_") => new([], [S(ShelfKind.Cards, 200, 10), S(ShelfKind.Cards, 160, 10)], Heading: 200),
            _ => new([], [S(ShelfKind.CardGrid, 0, 24)], Heading: 160), // 아티스트의 앨범 · 싱글 '모두 보기'
        };
    }
}

public static partial class Skeleton
{
    private static readonly Dictionary<double, double> LineHeights = new();
    private static double LineHeight(double size)
    {
        if (LineHeights.TryGetValue(size, out var h)) return h;
        var t = Theme.Text("가A", size, size > 20 ? FontWeights.ExtraBold : FontWeights.Bold, Colors.White);
        t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return LineHeights[size] = t.DesiredSize.Height;
    }

    /// <summary>글자 한 줄 자리 — 칸 높이는 진짜 글자와 같다</summary>
    private static Grid Line(double w, double size)
    {
        var bar = Box(w, Math.Round(size * 0.78), size > 20 ? 8 : 6);
        bar.VerticalAlignment = VerticalAlignment.Center;
        return new Grid { Height = LineHeight(size), Children = { bar } };
    }

    /// <summary>칸 폭을 채우는 자리</summary>
    private static Border Slab(double h, double r)
    {
        var b = Box(double.NaN, h, r);
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        return b;
    }

    private static StackPanel ChipRow(int[] widths, Thickness margin)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = margin };
        foreach (var w in widths) row.Children.Add(Box(w, 36, 18));
        return row;
    }

    /// <summary>칩 줄만 — 저장해 둔 홈을 먼저 보일 때 그 위에 놓는다</summary>
    internal static FrameworkElement Chips(PageShape s)
    {
        var row = ChipRow(s.Chips, new Thickness(ScrollPage.Left, 24, 0, 12));
        Pulse(row);
        return row;
    }

    /// <summary>홈 · 둘러보기 · 보관함 · 모두 보기 — ShelvesView 가 그리는 것과 같은 치수</summary>
    internal static FrameworkElement Page(PageShape s, bool chips = true)
    {
        const double left = ScrollPage.Left, right = ScrollPage.Right;
        var root = new StackPanel { IsHitTestVisible = false };
        if (s.Heading > 0)
        {
            var name = Line(s.Heading, 36);
            name.Margin = new Thickness(left, 8, right, 0);
            root.Children.Add(name);
        }
        if (chips && s.Chips.Length > 0) root.Children.Add(ChipRow(s.Chips, new Thickness(left, 24, 0, 12)));
        if (s.Nav is > 0 and <= 4)
        {
            var g = new Grid { Margin = new Thickness(left, 24, right, 8), ColumnSpacing = 24 };
            for (var i = 0; i < s.Nav; i++) Cell(g, Slab(s.Icons ? 104 : 56, s.Icons ? 16 : 12), 0, i);
            root.Children.Add(g);
        }
        else if (s.Nav > 4)
        {
            var wrap = new WrapPanel { Margin = new Thickness(left, 24, right, 8), HSpacing = 16, VSpacing = 16 };
            for (var i = 0; i < s.Nav; i++) wrap.Children.Add(Box(196, 48, 8));
            root.Children.Add(wrap);
        }
        foreach (var shelf in s.Shelves) root.Children.Add(OneShelf(shelf));
        Pulse(root);
        return root;
    }

    private static void Cell(Grid g, FrameworkElement el, int row, int col)
    {
        while (g.ColumnDefinitions.Count <= col) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        while (g.RowDefinitions.Count <= row) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(el, row);
        Grid.SetColumn(el, col);
        g.Children.Add(el);
    }

    private static StackPanel CardBox(double w, double size, double text, double radius = 18)
    {
        var card = new StackPanel { Width = w, Spacing = 8 };
        card.Children.Add(Box(w, size, radius));
        var lines = new StackPanel { Height = text, Spacing = 2 };
        lines.Children.Add(Line(w * 0.82, 14));
        if (text >= LineHeight(14) * 2) lines.Children.Add(Line(w * 0.52, 14));
        card.Children.Add(lines);
        return card;
    }

    private static FrameworkElement OneShelf(ShelfShape s)
    {
        const double left = ScrollPage.Left, right = ScrollPage.Right;
        var box = new StackPanel { Padding = new Thickness(0, 32, 0, 0) };
        if (s.Title > 0 || s.Kind is not (ShelfKind.List or ShelfKind.CardGrid or ShelfKind.ButtonGrid))
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(left, 0, 0, 16), Spacing = 16 };
            if (s.Avatar) head.Children.Add(Box(56, 56, 28));
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            if (s.Strap) titles.Children.Add(Line(90, 14));
            titles.Children.Add(Line(s.Title, Theme.Heading));
            head.Children.Add(titles);
            // 가로 줄은 ‹ › 버튼(36)이 제목 줄 높이를 정한다
            if (s.Kind is not (ShelfKind.List or ShelfKind.CardGrid or ShelfKind.ButtonGrid)) head.MinHeight = 36;
            box.Children.Add(head);
        }
        if (s.Kind == ShelfKind.List)
        {
            var rows = new TrackColumns();
            for (var i = 0; i < s.Count; i++) rows.Children.Add(Row(i, false));
            box.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(Theme.RadiusCard),
                Background = Theme.B(Color.FromArgb(14, 255, 255, 255)),
                Padding = new Thickness(8),
                Child = rows,
                Margin = new Thickness(left, 0, right, 0),
            });
            return box;
        }
        if (s.Kind == ShelfKind.ButtonGrid)
        {
            var g = new Grid { Margin = new Thickness(left, 0, right, 8), ColumnSpacing = 16, RowSpacing = 16 };
            for (var c = 0; c < 4; c++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < s.Count; i++) Cell(g, Slab(48, 8), i / 4, i % 4);
            box.Children.Add(g);
            return box;
        }
        if (s.Kind == ShelfKind.CardGrid)
        {
            var wrap = new WrapPanel { Margin = new Thickness(left, 0, right, 8), HSpacing = 16, VSpacing = 24 };
            for (var i = 0; i < s.Count; i++) wrap.Children.Add(CardBox(166, 166, s.Text));
            box.Children.Add(wrap);
            return box;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = s.Kind == ShelfKind.Buttons ? 16 : 24, Margin = new Thickness(left, 0, 0, 8) };
        void Columns(int per, int most, double gap, Func<int, FrameworkElement> cell)
        {
            for (var i = 0; i < Math.Min(s.Count, most); i += per)
            {
                var col = new StackPanel { Spacing = gap };
                for (var k = i; k < Math.Min(i + per, s.Count); k++) col.Children.Add(cell(k));
                row.Children.Add(col);
            }
        }
        if (s.Kind == ShelfKind.Quick) Columns(4, 12, 16, i =>
        {
            var line = Row(i, false, 48, 48, 48, time: false);
            line.Width = 436;
            line.Padding = new Thickness(0);
            return line;
        });
        else if (s.Kind == ShelfKind.Buttons) Columns(4, 24, 16, _ => Box(196, 48, 8));
        else if (s.Kind == ShelfKind.Two) Columns(2, 20, 16, _ => { var c = CardBox(164, 164, 36); c.Height = 164 + 92; return c; });
        else Columns(1, 8, 0, _ => CardBox(s.Wide ? 196 * 16 / 9.0 : 196, 196, s.Text));
        box.Children.Add(new Border { Child = row, HorizontalAlignment = HorizontalAlignment.Stretch });
        return box;
    }

    /// <summary>아티스트 화면 — DetailView.BuildHeader · BuildArtistTop 과 같은 치수</summary>
    /// <param name="art">동그란 사진 자리</param>
    /// <param name="name">이미 아는 이름</param>
    internal static FrameworkElement Artist(out Border art, TextBlock? name = null)
    {
        const double left = ScrollPage.Left, right = ScrollPage.Right;
        var root = new StackPanel { IsHitTestVisible = false };
        var head = new Grid { Margin = new Thickness(left, 16, right, 8), ColumnSpacing = 32 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        art = Box(220, 220, 110);
        art.VerticalAlignment = VerticalAlignment.Top;
        head.Children.Add(art);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 6, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        info.Children.Add(Line(190, 15));
        if (name != null) info.Children.Add(name);
        else
        {
            var title = Box(260, 38, 10);
            title.Margin = new Thickness(0, 9, 0, 9);
            info.Children.Add(title);
        }
        var about = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var w in new[] { 520.0, 490, 310 }) about.Children.Add(Line(w, 14));
        info.Children.Add(about);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 14, 0, 0) };
        foreach (var w in new[] { 98.0, 98, 112, 98, 44 }) buttons.Children.Add(Box(w, 44, 22));
        info.Children.Add(buttons);
        Grid.SetColumn(info, 1);
        head.Children.Add(info);
        root.Children.Add(head);

        StackPanel Side(double title, FrameworkElement body)
        {
            var h = new Grid { Height = 40 };
            var t = Line(title, Theme.Heading);
            t.VerticalAlignment = VerticalAlignment.Center;
            h.Children.Add(t);
            var all = Box(88, 32, 16);
            all.HorizontalAlignment = HorizontalAlignment.Right;
            h.Children.Add(all);
            return new StackPanel { Spacing = 12, Children = { h, body } };
        }
        Border Panel(FrameworkElement? child) => new()
        {
            CornerRadius = new CornerRadius(Theme.RadiusCard),
            Background = Theme.B(Color.FromArgb(14, 255, 255, 255)),
            Child = child,
        };
        const int songs = 5;
        const double height = songs * 68 + 16, pad = 14;
        var list = new StackPanel();
        for (var i = 0; i < songs; i++) list.Children.Add(Row(i, i < songs - 1));
        var panel = Panel(list);
        panel.Padding = new Thickness(8);
        var tiles = new Grid { Height = height, ColumnSpacing = 12, RowSpacing = 12 };
        for (var i = 0; i < 2; i++) tiles.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var size = Math.Clamp((height - 12) / 2 - pad * 2 - 52, 48, 120);
        for (var i = 0; i < 4; i++)
        {
            var cover = Box(size, size, 12);
            cover.VerticalAlignment = VerticalAlignment.Top;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Spacing = 2, Children = { Line(110 - i % 3 * 14, 14), Line(72, 14) } };
            var tile = Panel(new Grid { Children = { cover, text } });
            tile.Padding = new Thickness(pad);
            Cell(tiles, tile, i / 2, i % 2);
        }
        var top = new Grid { Margin = new Thickness(left, 24, right, 0), ColumnSpacing = DetailView.TopGap };
        Cell(top, Side(90, panel), 0, 0);
        var albums = Side(60, tiles);
        Cell(top, albums, 0, 1);
        void Fit(double width)
        {
            var beside = width >= DetailView.BesideMin;
            top.ColumnSpacing = beside ? DetailView.TopGap : 0;
            top.ColumnDefinitions[1].Width = beside ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            albums.Visibility = beside ? Visibility.Visible : Visibility.Collapsed;
        }
        top.SizeChanged += (_, e) => Fit(e.NewSize.Width);
        root.Children.Add(top);
        root.Children.Add(OneShelf(new(ShelfKind.Cards, 160, 8)));
        Pulse(root);
        return root;
    }

    /// <summary>검색 결과 — 칩 줄(처음 검색할 때) · 맨 위 결과 카드 · 갈래. 칩으로 걸렀으면 줄만</summary>
    internal static FrameworkElement Search(bool chips, bool filtered)
    {
        var root = new StackPanel { IsHitTestVisible = false };
        // 빈 칩 줄도 아래 여백 16 은 차지한다
        if (chips) root.Children.Add(ChipRow([60, 72, 60, 84, 100, 128], new Thickness(0, -16, 0, 16)));
        void Rows(int n) { for (var i = 0; i < n; i++) root.Children.Add(Row(i, false, 56, 56, 80, time: false)); }
        if (filtered) Rows(8);
        else
        {
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4, Children = { Line(220, 24), Line(170, 15) } };
            root.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(Theme.RadiusCard),
                Background = Theme.B(Color.FromArgb(14, 255, 255, 255)),
                Padding = new Thickness(20),
                Margin = new Thickness(0, 0, 0, 24),
                Child = new StackPanel
                {
                    Spacing = 16,
                    Children =
                    {
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { Box(100, 100, 10), text } },
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Box(112, 36, 18), Box(112, 36, 18) } },
                    },
                },
            });
            Rows(3);
            var title = Line(70, Theme.Heading);
            title.Margin = new Thickness(8, 32, 0, 12);
            root.Children.Add(title);
            Rows(4);
        }
        Pulse(root);
        return root;
    }

    /// <summary>댓글 탭 위쪽 — 개수 한 줄(60) + 입력칸</summary>
    internal static FrameworkElement CommentTop(bool compose)
    {
        var root = new StackPanel { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top };
        var count = Box(96, 18, 7);
        count.VerticalAlignment = VerticalAlignment.Center;
        root.Children.Add(new Grid { Height = 36, Margin = new Thickness(4, 16, 8, 8), Children = { count } });
        if (compose)
        {
            var line = Box(90, 11, 5);
            line.VerticalAlignment = VerticalAlignment.Center;
            root.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(4, 6, 8, 4), Children = { Box(28, 28, 14), line } });
        }
        Pulse(root);
        return root;
    }
}
