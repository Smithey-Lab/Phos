using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Text.RegularExpressions;

namespace Phos
{
    public partial class OperatorWindow
    {
        bool slideCommand;
        SongEntry previousEntry;
        int previousSlide;
        HashSet<int> previousSkips;
        HashSet<int> omitted = new HashSet<int>();
        readonly Button songMenu = new Button(), versesButton = new Button();
        readonly StackPanel songTools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };

        void BuildSongTools(DockPanel head)
        {
            StyleButton(songMenu, IconText("\uE712", "Song", true));
            songMenu.Padding = new Thickness(6,5,6,5);
            songMenu.Click += (s,e) =>
            {
                var menu = new ContextMenu { PlacementTarget = songMenu, Placement = PlacementMode.Bottom, FontSize = 15 };
                if (previousEntry != null) MenuAction(menu, "Return to " + previousEntry + " (slide " + previousSlide + ")", ReturnSong);
                MenuAction(menu,"Undo last step",UndoStep);
                MenuAction(menu,Pref.Locked ? "Unlock song changes" : "Lock song changes",()=>{ Pref.Locked=!Pref.Locked; settings.Save(); RefreshSongTools(); });
                AddSongActions(menu, songEntry);
                menu.IsOpen = true;
            };
            StyleButton(versesButton, "Verses");
            versesButton.Padding = new Thickness(7,5,7,5);
            versesButton.Click += (s,e) => ChooseVerses(songEntry);
            StyleButton(holdTool,"Hold");
            holdTool.Padding=new Thickness(6,5,6,5);
            holdTool.Click+=(s,e)=>ToggleHold();
            songTools.Children.Add(holdTool);
            songTools.Children.Add(versesButton);
            songTools.Children.Add(songMenu);
            DockPanel.SetDock(songTools, Dock.Right);
            head.Children.Add(songTools);
        }

        void RefreshSongTools()
        {
            holdTool.Visibility=Settings.Practice || !outputEnabled ? Visibility.Collapsed : Visibility.Visible;
            songMenu.Content=Pref.Locked ? "Locked" : "Song ▾";
            songTools.Visibility = song == null ? Visibility.Collapsed : Visibility.Visible;
            versesButton.Visibility = Pref.SelectVerses ? Visibility.Visible : Visibility.Collapsed;
            versesButton.Content = omitted.Count == 0 ? (order==null ? "Verses" : "Verse order") : omitted.Count + " skipped";
            versesButton.Foreground = omitted.Count == 0 ? Fg : Warn;
        }

        static void MenuAction(ContextMenu menu, string label, Action run)
        {
            var item = new MenuItem { Header = label.Replace("_","__") };
            item.Click += (s,e) => run();
            menu.Items.Add(item);
        }

        void AddSongActions(ContextMenu menu, SongEntry entry)
        {
            if (entry == null) return;
            MenuAction(menu, "Song information", () => SongInformation(entry));
            if (Pref.SelectVerses) MenuAction(menu, "Choose verses", () => ChooseVerses(entry));
            MenuAction(menu,"Report correction",()=>ReportIssue(entry));
            if (Pref.PowerPoint && !Settings.Practice) MenuAction(menu, "Open in PowerPoint", () => OpenPowerPoint(entry));
        }

        void ReturnSong()
        {
            if (previousEntry == null) { SetStatus("There is no previous song yet."); return; }
            LoadAt(previousEntry, previousSlide, previousSkips, null,previousOrder,previousCursor);
        }

        void OpenPowerPoint(SongEntry e)
        {
            if (TestMode || Settings.Practice || !Pref.PowerPoint) return;
            try
            {
                string file = System.IO.Path.GetFullPath(e.Path);
                if (!Library.IsSongFile(file) || !File.Exists(file)) { ShowError("The song file is missing."); return; }
                const string key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\POWERPNT.EXE";
                string exe = (Microsoft.Win32.Registry.GetValue(key, "", "") as string ?? "").Trim('"');
                if (!File.Exists(exe)) { ShowError("Desktop PowerPoint was not found. Check the Office installation."); return; }
                if (MessageBox.Show(this, "Open " + e + " in PowerPoint?\n\nPowerPoint will take the keyboard. A slide show file may start immediately. Phos will keep its current output until you change it.",
                    "Phos", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "\"" + file + "\"") { UseShellExecute = false });
            }
            catch (Exception ex) { Log.Write(ex); ShowError("Could not start PowerPoint. Check the installation and the song file."); }
        }

        Presentation InspectSong(SongEntry entry)
        {
            if (songEntry != null && entry.Path == songEntry.Path) return song;
            try { var p=new Presentation(entry.Path);ApplyMap(entry,p);return p; }
            catch (Exception ex) { Log.Write(ex); return null; }
        }

        void SongInformation(SongEntry entry)
        {
            var panel = new StackPanel();
            GroupLabel(panel, entry.ToString());
            var path = CopyLine(System.IO.Path.GetFullPath(entry.Path));
            panel.Children.Add(path);
            var deck = InspectSong(entry);
            if (deck == null) panel.Children.Add(CopyLine("Phos could not read this deck. Check the file or use the PowerPoint fallback."));
            else
            {
                panel.Children.Add(CopyLine(deck.Slides.Count + " slides   /   " + deck.Slides.Count(x=>x.Hidden) + " hidden   /   " +
                    deck.Slides.Count(x=>x.Animated) + " with click animations"));
                GroupLabel(panel, "Parts found in slide notes");
                if (deck.Sections.Count == 0) panel.Children.Add(CopyLine("No verse markers found. Jump by slide number instead."));
                foreach (var part in deck.Sections) panel.Children.Add(CopyLine(PartName(part.Name) + "      " + SlideList(part.Slides, 30)));
            }
            var bar = new WrapPanel();
            bar.Children.Add(PlanAction("Preview", () => PreviewSong(entry)));
            if(deck!=null) bar.Children.Add(PlanAction("Verse map",()=>EditMap(entry,deck)));
            foreach(var alt in library.Where(x=>x.Path!=entry.Path && ((entry.Number!="" && x.Number==entry.Number) || x.Title==entry.Title)))
                bar.Children.Add(PlanAction("Preview "+alt.Tip,()=>PreviewSong(alt)));
            if (Pref.PowerPoint && !Settings.Practice) bar.Children.Add(PlanAction("Open in PowerPoint", () => OpenPowerPoint(entry)));
            panel.Children.Add(bar);
            OpenPanel("info", "Song information", panel);
        }

        void ResetVerses()
        {
            if (omitted.Count == 0 && order==null) return;
            order=null; cursor=-1;
            omitted.Clear();
            UpdateRoute();
        }

        void UpdateRoute()
        {
            RefreshSongTools();
            BuildSections();
            BuildThumbs();
            RefreshNavigation();
            SaveRecovery();
        }

        // Only pair a chorus with its verse when the file actually repeats the chorus.
        // Single shared choruses and unmarked pages remain available for manual selection.
        internal static List<int> PartSlides(Presentation deck, Section part)
        {
            var numbers = new SortedSet<int>(part.Slides);
            if (Regex.IsMatch(part.Name, @"^(verse|stanza|v\s*\d)", RegexOptions.IgnoreCase))
            {
                int next = numbers.Max + 1;
                var chorus = deck.Sections.FirstOrDefault(x => x.Slides.Contains(next) &&
                    Regex.IsMatch(x.Name, @"^(c|ch|chorus|ref|refrain)$", RegexOptions.IgnoreCase));
                if (chorus != null && chorus.Slides.Count(x => !chorus.Slides.Contains(x - 1)) > 1)
                    while (chorus.Slides.Contains(next)) numbers.Add(next++);
            }
            return numbers.Where(n => n >= 1 && n <= deck.Slides.Count && !deck.Slides[n-1].Hidden).ToList();
        }

        void ChooseVerses(SongEntry entry)
        {
            if (!Pref.SelectVerses) { SetStatus("Enable Choose verses in Settings and profiles first."); return; }
            if (entry == null) { SetStatus("Select a song first."); return; }
            bool current = songEntry != null && songEntry.Path == entry.Path;
            var deck = InspectSong(entry);
            if (deck == null || deck.Slides.Count == 0) { ShowError("Unable to read the slides for " + entry + "."); return; }
            var sequence = current ? CopyOrder(order) : null;
            var draft = current ? new HashSet<int>(omitted) : new HashSet<int>();
            var panel = new StackPanel { Margin = new Thickness(0,0,12,12) };
            GroupLabel(panel, entry.ToString());
            panel.Children.Add(CopyLine("Check the slide order before applying. During the song, click a skipped verse to sing it now or right-click to sing it next."));
            var parts = new WrapPanel();
            var slides = new WrapPanel();
            var summary = CopyLine("");
            var toggles = new List<Action>();
            var actions = new WrapPanel();
            var apply = PlanAction(current ? "Apply selection" : "Open selected slides", () =>
            {
                if (!deck.Slides.Any(s => !s.Hidden && !draft.Contains(s.Number))) return;
                CloseOverlay();
                if (current) { RememberStep(); omitted = draft; SetOrder(sequence,-1,live); UpdateRoute(); EnterShow(); }
                else LoadAt(entry, sequence!=null ? sequence[0] : deck.Slides.First(s=>!s.Hidden && !draft.Contains(s.Number)).Number, draft, null,sequence,0);
            });
            apply.Background = apply.BorderBrush = Mark;
            apply.Foreground = Brushes.White;
            Action refresh = () =>
            {
                foreach (var update in toggles) update();
                var route = sequence ?? deck.Slides.Where(x=>!x.Hidden && !draft.Contains(x.Number)).Select(x=>x.Number).ToList();
                apply.IsEnabled = route.Count > 0;
                apply.Opacity = apply.IsEnabled ? 1 : 0.45;
                summary.Text = route.Count == 0 ? "Select at least one slide." : "Slide order    " + string.Join(" → ",route);
            };
            Action<Panel,string,List<int>> add = (parent, label, group) =>
            {
                if (group.Count == 0) return;
                var b = PlanAction(label, () =>
                {
                    if (group.All(n=>!draft.Contains(n))) { draft.UnionWith(group); if(sequence!=null) sequence.RemoveAll(group.Contains); }
                    else { draft.ExceptWith(group); if(sequence!=null) foreach(int n in group) InsertNatural(sequence,n); }
                    refresh();
                });
                b.ToolTip = "Slides " + SlideList(group, 20);
                toggles.Add(() =>
                {
                    bool off = group.All(draft.Contains);
                    b.Content = (off ? "Skip  " : group.Any(draft.Contains) ? "Some  " : "Play  ") + label;
                    b.Background = off ? BgItem : Selected;
                    b.Foreground = off ? FgDim : Accent;
                });
                parent.Children.Add(b);
            };
            foreach (var part in deck.Sections) add(parts, PartName(part.Name), PartSlides(deck, part));
            foreach (var slide in deck.Slides.Where(x=>!x.Hidden)) add(slides, slide.Number.ToString(), new List<int> { slide.Number });
            actions.Children.Add(apply);
            actions.Children.Add(PlanAction("Include all", () => { draft.Clear(); sequence=null; refresh(); }));
            AddPresets(panel,deck,chosen=>{
                sequence=null;
                draft.Clear();
                var include=chosen.ToList();
                foreach(var part in Verses(deck).Except(include)) draft.UnionWith(PartSlides(deck,part));
                foreach(var part in include) draft.ExceptWith(PartSlides(deck,part));
                refresh();
            },seq=>{
                sequence=seq;
                draft=new HashSet<int>(deck.Slides.Where(s=>!s.Hidden && !seq.Contains(s.Number)).Select(s=>s.Number));
                refresh();
            });
            panel.Children.Add(actions);
            panel.Children.Add(summary);
            panel.Children.Add(parts);
            GroupLabel(panel, "Individual slides");
            panel.Children.Add(slides);
            refresh();
            OpenPanel("verses", "Choose verses", panel);
        }

        bool IsControlPanel { get { return overlayKind == "updates" || overlayKind == "outputs" || overlayKind == "manage" || overlayKind == "settings" || overlayKind == "verses" || overlayKind == "info" || overlayKind == "checks"; } }
        bool ExtraKey(Key key, ModifierKeys mods, bool repeat)
        {
            if (VerseKey(key,mods,repeat)) return true;
            if (patternActive) { if (key != Key.LeftShift && key != Key.LeftCtrl) StopPattern(); return true; }
            if (key == Key.F4 && mods == ModifierKeys.None)
            {
                if (!repeat) { if (overlayKind == "settings") CloseOverlay(); else ShowSettings(); }
                return true;
            }
            if (IsControlPanel)
            {
                if (key == Key.Escape) { CloseOverlay(); RestoreFocus(); return true; }
                if (key == Key.F5 || key == Key.F1) return false;
                if (key == Key.OemPeriod || key == Key.B) { if (!repeat) ToggleCover(Brushes.Black); return true; }
                return (mods & ModifierKeys.Alt) == 0;
            }
            if (overlayKind == "preview") return false;
            if(overlayKind==null && (mods==ModifierKeys.Control || mode==Mode.Show || key==Key.F8) && ConsoleKey(key,mods,repeat)) return true;
            if (key == Key.F6 && mods == ModifierKeys.None)
            {
                if (!repeat) ChooseVerses(mode == Mode.Find ? results.SelectedItem as SongEntry : songEntry);
                return true;
            }
            if (mods != ModifierKeys.Control) return false;
            if (key == Key.Back && mode == Mode.Show)
            {
                if (!repeat) { CloseOverlay(); ReturnSong(); }
                return true;
            }
            if (key == Key.G && song != null)
            {
                if (!repeat)
                {
                    CloseOverlay();
                    EnterShow();
                    ClearGoto();
                    slideCommand = true;
                    gotoText.Text = "Type a slide number";
                    gotoBox.Visibility = Visibility.Visible;
                }
                return true;
            }
            return false;
        }
    }
}
