using System;
using System.Windows;
using System.Windows.Controls;

namespace Phos
{
    public partial class OperatorWindow
    {
        readonly ScrollViewer servicePlan = new ScrollViewer {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
            Background = BgDark, Visibility = Visibility.Collapsed
        };

        static Button PlanAction(string title, Action run)
        {
            var b = new Button();
            StyleButton(b, title);
            b.Margin = new Thickness(0, 0, 8, 8);
            b.Padding = new Thickness(10, 6, 10, 6);
            b.Click += (s, e) => run();
            return b;
        }

        void ShowPlan()
        {
            if (library.Count == 0) { SetStatus("Choose a songs folder first."); return; }
            CloseOverlay();
            overlayKind = "plan";
            overlayTitle.Text = "Today's service";
            overlayBody.Content = PlanContent(false);
            overlayScroll.ScrollToTop();
            overlay.Visibility = Visibility.Visible;
        }

        void RefreshPlan()
        {
            if (overlayKind == "plan") overlayBody.Content = PlanContent(false);
            UpdateSongPrompt();
            if (today.Count == 0 || song != null || library.Count == 0 || string.IsNullOrEmpty(settings.SongsFolder))
            {
                servicePlan.Visibility = Visibility.Collapsed;
                servicePlan.Content = null;
                return;
            }
            servicePlan.Content = PlanContent(true);
            UpdateSongPrompt();
        }

        UIElement PlanContent(bool startup)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 8, 12) };
            if (startup) panel.Children.Add(new TextBlock { Text = "Today's service", FontSize = 22, FontWeight = FontWeights.SemiBold });
            panel.Children.Add(new TextBlock { Text = startup ? "Choose a song from the list on the left, or type the number called." : "Preview a song here without changing the projector.",
                Margin = new Thickness(0, 6, 0, 14), TextWrapping = TextWrapping.Wrap, Foreground = FgDim });
            var actions = new WrapPanel();
            actions.Children.Add(PlanAction("Open list", OpenTodayFile));
            actions.Children.Add(PlanAction("Paste list", PasteToday));
            if (today.Count > 0) actions.Children.Add(PlanAction("Save list", SaveTodayFile));
            if(today.Count>0) actions.Children.Add(PlanAction("Check songs",CheckService));
            panel.Children.Add(actions);
            for (int i = 0; i < today.Count; i++)
            {
                var entry = TodayEntry(i);
                var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
                if (entry != null)
                {
                    var preview = PlanAction("Preview", () => PreviewSong(entry));
                    preview.Margin = new Thickness(6, 0, 0, 0);
                    DockPanel.SetDock(preview, Dock.Right);
                    row.Children.Add(preview);
                }
                if (entry != null && (todayMark[i] != 0 || (i == todayPos && songEntry != null && songEntry.Path == entry.Path)))
                {
                    bool current = i == todayPos && songEntry != null && songEntry.Path == entry.Path;
                    var state = new TextBlock { Text = current ? "Open" : "Sung", Foreground = current ? FocusRing : FgDim, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(state, Dock.Right);
                    row.Children.Add(state);
                }
                row.Children.Add(new TextBlock { Text = (i + 1).ToString("00"), Foreground = FgFaint, Width = 36, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = entry == null ? "Missing   " + MissingName(today[i]) : entry.ToString(),
                    Foreground = entry == null ? Warn : Fg, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0), Child = row });
            }
            if (startup) return panel;
            var tools = new WrapPanel();
            tools.Children.Add(PlanAction("Check songs folder", OpenCheckWindow));
            tools.Children.Add(PlanAction("Song use report", OpenSongUseWindow));
            panel.Children.Add(new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0),
                Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(0, 16, 0, 0), Child = tools });
            return panel;
        }
    }
}
