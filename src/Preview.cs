using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Phos
{
    public partial class OperatorWindow
    {
        // The private deck has its own cursor. Only Open calls the normal live loader.
        Presentation privateDeck;
        SongEntry privateEntry;
        int privateSlide;
        ScrollViewer overlayScroll;
        readonly DockPanel privatePanel = new DockPanel { Visibility = Visibility.Collapsed };
        readonly Viewbox privatePicture = new Viewbox { Stretch = Stretch.Uniform };
        readonly TextBlock privateInfo = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly Button previewOpen = new Button();

        UIElement BuildPrivatePreview()
        {
            var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 14) };
            Action<Button, string, Dock, Action> add = (b, text, side, action) =>
            {
                StyleButton(b, text);
                b.Margin = side == Dock.Left ? new Thickness(0, 0, 6, 0) : new Thickness(6, 0, 0, 0);
                b.Padding = new Thickness(9, 7, 9, 7);
                b.Click += (s, e) => action();
                DockPanel.SetDock(b, side);
                bar.Children.Add(b);
            };
            add(new Button(), "Previous", Dock.Left, () => BrowsePrivate(privateSlide - 1));
            add(new Button(), "Next", Dock.Left, () => BrowsePrivate(privateSlide + 1));
            add(previewOpen, "Open song", Dock.Right, () =>
            {
                var entry = privateEntry;
                if (entry == null) return;
                CloseOverlay();
                LoadSong(entry);
            });
            previewOpen.Background = Mark;
            previewOpen.Foreground = Brushes.White;
            previewOpen.BorderBrush = Mark;
            previewOpen.ToolTip = "Open at the first slide. The output switch and screen cover stay as they are.";
            add(new Button(), "Add to Today", Dock.Right, QueuePrivate);
            bar.Children.Add(privateInfo);
            DockPanel.SetDock(bar, Dock.Bottom);
            privatePanel.Children.Add(bar);
            privatePanel.Children.Add(new Border { Child = privatePicture, Background = Brushes.Black });
            return privatePanel;
        }

        void AddPreviewMenu(ContextMenu menu, SongEntry entry)
        {
            if (entry == null) return;
            var item = new MenuItem { Header = "Preview song" };
            item.Click += (s, e) => PreviewSong(entry);
            menu.Items.Add(item);
        }

        void PreviewSong(SongEntry entry)
        {
            if (entry == null) { SetStatus("Type a song number or name, then use Down to select a song to preview."); return; }
            CloseOverlay();
            letterTimer.Stop();
            pendingLetter = rescueLetter = (char)0;
            ClearGoto();
            try
            {
                privateDeck = new Presentation(entry.Path) { TargetAspect = AspectValue };
                ApplyMap(entry,privateDeck);
                if (privateDeck.Slides.Count == 0) throw new InvalidOperationException("No slides");
                privateEntry = entry;
                overlayTitle.Text = "Private · clicker controls preview     " + entry;
                overlayTitle.TextTrimming = TextTrimming.CharacterEllipsis;
                overlayScroll.Visibility = Visibility.Collapsed;
                privatePanel.Visibility = Visibility.Visible;
                overlayKind = "preview";
                overlay.Visibility = Visibility.Visible;
                BrowsePrivate(entry.LyricSlide > 0 ? entry.LyricSlide : 1);
            }
            catch (Exception ex)
            {
                Log.Write(ex);
                EndPreview();
                CloseOverlay();
                ShowError("Can't preview this song. Check that the file is available and saved as .pptx.");
            }
        }

        void BrowsePrivate(int n)
        {
            if (privateDeck == null || n < 1 || n > privateDeck.Slides.Count) return;
            try
            {
                var slide = privateDeck.Slides[n - 1];
                privatePicture.Child = privateDeck.BuildSlide(n);
                privateSlide = n;
                privateInfo.Text = n + " of " + privateDeck.Slides.Count + (slide.Hidden ? "  (hidden)" : "") + "   " + PartName(slide.Label);
                privateInfo.ToolTip = privateInfo.Text;
            }
            catch (Exception ex)
            {
                Log.Write(ex);
                CloseOverlay();
                ShowError("Could not preview slide " + n + ". The output is unchanged.");
            }
        }

        void QueuePrivate()
        {
            if (privateEntry != null && AddToday(privateEntry.Original ?? privateEntry)) CloseOverlay();
        }

        bool PreviewCommand(Key key, ModifierKeys mods, bool repeat)
        {
            if (key == Key.Escape || key == Key.F1 || key == Key.F2 || key == Key.F5 || key == Key.System || (mods & ModifierKeys.Alt) != 0) return false;
            if (repeat) return true;
            if(mods==ModifierKeys.None && key.ToString()==Pref.Forward) BrowsePrivate(privateSlide+1);
            else if(mods==ModifierKeys.None && key.ToString()==Pref.Backward) BrowsePrivate(privateSlide-1);
            else if(mods==ModifierKeys.None && key.ToString()==Pref.Blank) ToggleCover(Brushes.Black);
            else if (key == Key.Enter && mods == ModifierKeys.Control) QueuePrivate();
            else if (key == Key.Home) BrowsePrivate(1);
            else if (key == Key.End) BrowsePrivate(privateDeck.Slides.Count);
            else if (key == Key.Right || key == Key.Down || key == Key.Space || key == Key.PageDown) BrowsePrivate(privateSlide + 1);
            else if (key == Key.Left || key == Key.Up || key == Key.Back || key == Key.PageUp) BrowsePrivate(privateSlide - 1);
            else if (key == Key.OemPeriod || key == Key.Decimal || key == Key.B) ToggleCover(Brushes.Black);
            else if (key == Key.OemComma || key == Key.W) ToggleCover(Brushes.White);
            else if (key == Key.L && LogoKey) ToggleCover(LogoCover);
            return true;
        }

        void EndPreview()
        {
            privatePicture.Child = null;
            privateDeck = null;
            privateEntry = null;
            privateSlide = 0;
            privatePanel.Visibility = Visibility.Collapsed;
            overlayScroll.Visibility = Visibility.Visible;
        }
    }
}
