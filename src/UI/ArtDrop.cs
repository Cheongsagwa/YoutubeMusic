using OneMusic.Core;
using Windows.ApplicationModel.DataTransfer;

namespace OneMusic.UI;

// 드래그를 시작한 동안만 두 목적지를 표시한다.
internal static class ArtDrop
{
    public static void Attach(FrameworkElement art, Func<Track?> current)
    {
        Grid? targets = null;
        void Clear()
        {
            if (targets?.Parent is Grid root) root.Children.Remove(targets);
            targets = null;
        }
        art.DragStarting += (_, e) =>
        {
            Clear();
            if (current() is not { } track || App.MainWin is not { } win) { e.Cancel = true; return; }
            e.AllowedOperations = DataPackageOperation.Copy;
            e.Data.SetText(track.Title);
            var panel = targets = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0,0,0,Theme.BarHeight + 44),
                Background = Theme.BarGlass(), CornerRadius = new CornerRadius(22),
                Padding = new Thickness(6), ColumnSpacing = 4
            };
            void Target(string name, Action action)
            {
                var label = Theme.Text(name, 14, FontWeights.SemiBold, Colors.White);
                var zone = new Border { AllowDrop = true, Child = label, Padding = new Thickness(18,16,18,16),
                    Background = Theme.B(Colors.Transparent), CornerRadius = new CornerRadius(16) };
                Grid.SetColumn(zone, panel.ColumnDefinitions.Count);
                panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                zone.DragOver += (_, args) =>
                {
                    args.AcceptedOperation = DataPackageOperation.Copy;
                    args.DragUIOverride.IsCaptionVisible = false;
                    zone.Background = Theme.B(Theme.Selected);
                    args.Handled = true;
                };
                zone.DragLeave += (_, _) => zone.Background = Theme.B(Colors.Transparent);
                zone.Drop += (_, args) => { args.Handled = true; Clear(); action(); };
                panel.Children.Add(zone);
            }
            if (win.Player.Current?.VideoId != track.VideoId)
                Target("현재 재생목록에 추가", () => { win.Player.AddToQueue(track); Toast.Show("현재 재생목록에 추가됨"); });
            else if (!Auth.IsLoggedIn) { e.Cancel = true; Clear(); return; }
            if (Auth.IsLoggedIn) Target("재생목록에 저장", () => TrackMenu.SaveFromDrop(win.Bar, track));
            win.Root.Children.Add(panel);
            Anim.Appear(panel,0,8);
        };
        art.DropCompleted += (_, _) => Clear();
        art.Unloaded += (_, _) => Clear();
    }
}
