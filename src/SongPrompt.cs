using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Phos
{
    public partial class OperatorWindow
    {
        readonly Grid songPrompt = new Grid { Visibility = Visibility.Collapsed };
        readonly TextBlock promptNumber = new TextBlock(), promptTitle = new TextBlock(), promptDetail = new TextBlock();
        readonly WrapPanel promptActions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };

        UIElement BuildSongPrompt()
        {
            var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 30) };
            foreach (var text in new[] { promptNumber, promptTitle, promptDetail })
            {
                text.TextAlignment = TextAlignment.Center;
                text.TextWrapping = TextWrapping.Wrap;
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                text.Margin = new Thickness(0, 0, 0, 8);
                panel.Children.Add(text);
            }
            promptNumber.Foreground = Accent;
            promptNumber.FontSize = 36;
            promptNumber.FontWeight = FontWeights.SemiBold;
            promptTitle.FontSize = 25;
            promptTitle.MaxHeight = 102;
            promptTitle.FontWeight = FontWeights.SemiBold;
            promptDetail.Foreground = FgDim;
            promptDetail.MaxWidth = 390;
            promptDetail.MaxHeight = 65;
            promptActions.Margin = new Thickness(0, 10, 0, 0);
            var open = PlanAction("Open song", LoadSelected);
            open.Background = open.BorderBrush = Mark;
            open.Foreground = Brushes.White;
            promptActions.Children.Add(open);

            panel.Children.Add(promptActions);
            songPrompt.Children.Add(panel);
            return songPrompt;
        }

        void UpdateSongPrompt()
        {
            if (song != null) return;
            bool ready = library.Count > 0 && !string.IsNullOrEmpty(settings.SongsFolder);
            bool searching = !Library.IsBlankQuery(search.Text);
            var pick = results.SelectedItem as SongEntry;
            bool plan = ready && !Pref.Simple && today.Count > 0 && !searching && pick == null;
            songPrompt.Visibility = ready && !plan ? Visibility.Visible : Visibility.Collapsed;
            servicePlan.Visibility = plan ? Visibility.Visible : Visibility.Collapsed;
            if (ready) songTitle.Visibility = Visibility.Collapsed;
            if (!ready || plan) return;
            promptNumber.Text = pick == null ? "" : pick.ShownNumber;
            promptNumber.Visibility = promptNumber.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            promptTitle.Text = pick != null ? pick.Title : searching ? "Select a song" : "Ready for a song";
            promptDetail.Text = pick != null ? pick.Tip : searching ? countText.Text :
                "Type the number called and press Enter, or choose a song from the list.";
            promptActions.Visibility = pick == null ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
