// Phos: the "Keys and mouse" list (F1), About Phos, and the getting-started steps shown before a songs folder is chosen.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Phos
{
    public partial class OperatorWindow
    {
        /// <summary>"1.2.0": the version as people say it (About Phos and the log).</summary>
        internal static string VersionText
        {
            get { var v = typeof(Program).Assembly.GetName().Version; return v.Major + "." + v.Minor + "." + v.Build; }
        }

        /// <summary>The project's web page, shown in About Phos when there is one.</summary>
        const string Website = "https://github.com/Smithey-Lab/Phos";

        const string GlyphCheck = "\uE73E", GlyphMouse = "\uE962";

        // ============================================================ the one list of keys
        //  Everything F1 shows comes from this table, and --help-test runs every "Tests" entry against the real key
        //  handling, so the list cannot say something the program does not do.
        //  Keys: "|" between keys that do the same thing (shown as "or"), "+" between keys pressed together or one after
        //  the other ("Ctrl+Enter", "3+Enter"). A row with no keys is a mouse action.
        //  Tests: "<steps> => <expected>", steps in --shot syntax run after Setup on a fresh window; every expected
        //  word must be in the state line ("!word" must not be).

        sealed class HelpRow
        {
            public string Group, Keys, Text, Setup;
            public string[] Tests;
            public HelpRow(string group, string keys, string text, string setup, params string[] tests)
            { Group = group; Keys = keys; Text = text; Setup = setup; Tests = tests; }
        }

        static readonly HelpRow[] HelpRows =
        {
            new HelpRow("Find a song", "245+Enter", "Type the song number, then Enter", "",
                "101{Enter} => mode=Show song=101 live=1"),
            new HelpRow("Find a song", "A–Z+Enter", "Or part of its name, or a line of it, then Enter", "",
                "amaz{Enter} => mode=Show song=004", "when peace like a river{Enter} => mode=Show song=015 live=1"),
            new HelpRow("Find a song", "↓|↑", "Pick another song from the list", "jesus",
                "{Enter} => song=019", "{Down}{Enter} => mode=Show song=41", "{Down}{Down}{Up}{Enter} => song=41"),
            new HelpRow("Find a song", "F|Tab", "Find another song while one is showing", "101{Enter}",
                "f|| => mode=Find", "{Tab} => mode=Find"),
            new HelpRow("Find a song", "Esc", "Clear the search. Again: back to the slides", "101{Enter}||f||sing",
                "{Escape} => mode=Find search=''", "{Escape}{Escape} => mode=Show search=''"),
            new HelpRow("Find a song", null, "Click a song in the list to show it", null),
            new HelpRow("Find a song", "F4", "Settings and operator profiles", "",
                "{F4} => overlay=settings", "{F4}{Escape} => !overlay"),
            new HelpRow("Find a song", "F2", "Open or close Today's service", "",
                "101{Ctrl+Enter}229{Ctrl+Enter}101{Enter}||{F2} => song=101 live=1 overlay=plan",
                "101{Enter}||{F2}{F2} => song=101 live=1 !overlay"),
            new HelpRow("Find a song", "Ctrl+P", "Preview the selected song privately. Arrows browse, Esc closes.", "",
                "101{Enter}||{Right}||{F}245{Ctrl+P}{Right}{Enter} => song=101 live=2 overlay=preview private=2",
                "101{Enter}||{F}245{Ctrl+P}{Right}{Escape} => song=101 live=1 !overlay search='245'",
                "101{Enter}||{F}245{Ctrl+P}{Ctrl+Enter} => song=101 live=1 today=245@-1 !overlay",
                "101{Enter}||b||{F}245{Ctrl+P}{Right}{Click:openPreview} => song=245 live=1 cover=black !overlay"),

            new HelpRow("During the song", "→|Space", "Next slide (a clicker's Page Down too)", "101{Enter}",
                "{Right} => live=2", "{Space} => live=2", "{Next} => live=2"),
            new HelpRow("During the song", "←|Backspace", "Previous slide (Page Up too)", "101{Enter}||{Right}||{Right}",
                "{Left} => live=2", "{Prior} => live=2", "{Back} => live=2"),
            new HelpRow("During the song", "2+Tab", "Jump to verse 2. A number and Enter selects a slide by default.", "003{Enter}",
                "2{Tab} => mode=Show song=003 live=5", "2{Enter} => mode=Show song=003 live=2",
                "3{Tab} => mode=Show song=003 live=8", "9{Tab} => mode=Show song=003 live=1",
                "2{Tab}{Right} => mode=Show song=003 live=6", "2{Divide} => mode=Find search='2'"),
            new HelpRow("During the song", "Ctrl+2", "Restore and sing verse 2 now when Choose verses is on", "{ProfileVerses}003{Enter}", "{Ctrl+D2} => live=5"),
            new HelpRow("During the song", "Ctrl+Shift+2", "Queue verse 2 next. Works with verses 1 through 9.", null),
            new HelpRow("During the song", "Ctrl+Z", "Undo the last slide or song change", "101{Enter}||{Right}", "{Ctrl+Z} => live=1"),
            new HelpRow("During the song", "Ctrl+H", "Hold or release projector output", null),
            new HelpRow("During the song", "F8", "Manage hymnals, checks and backups", "", "{F8} => overlay=manage"),
            new HelpRow("During the song", "Ctrl+G", "Type a slide number next, then Enter", "{ProfileNumbers}101{Enter}",
                "{Ctrl+G}3{Enter} => song=101 live=3", "{Ctrl+G}{Enter} => live=1"),
            new HelpRow("During the song", "Ctrl+Backspace", "Return to the previous song and slide", "101{Enter}||3{Enter}||245{Enter}",
                "{Ctrl+Back} => song=101 live=3"),
            new HelpRow("During the song", "F6", "Choose verses when enabled in Settings", "{ProfileVerses}101{Enter}",
                "{F6} => overlay=verses"),
            new HelpRow("During the song", "3+Enter", "Slide 3 by default, or song 3 in Song numbers first", "101{Enter}",
                "3{Enter} => live=3"),
            new HelpRow("During the song", "Home|End", "First or last slide", "101{Enter}||{Right}",
                "{End} => live=6", "{Home} => live=1"),
            new HelpRow("During the song", null, "Click a slide or a verse button to show it", null),
            new HelpRow("During the song", null, "Click the Up next picture to advance", "101{Enter}",
                "{Click:next} => live=2"),

            new HelpRow("Blank the screen", "B|.", "Black screen (again: the slide comes back)", "101{Enter}",
                "b|| => cover=black", "{OemPeriod} => cover=black", "b||b|| => cover=none"),
            new HelpRow("Blank the screen", "W|,", "White screen (again: the slide comes back)", "101{Enter}",
                "w|| => cover=white", "{OemComma} => cover=white"),
            new HelpRow("Blank the screen", "L", "Church logo (again: the slide comes back). Needs logo.png in the songs folder", "{TestLogo}||101{Enter}",
                "l|| => cover=logo", "l||l|| => cover=none", "l||{Right} => cover=none live=1", "l||229{Enter} => song=229 cover=logo",
                "{NoLogo}l => mode=Find search='l' cover=none"),
            new HelpRow("Blank the screen", null, "Black, White and Logo at the top do the same", null),

            new HelpRow("Today's list", "Ctrl+Enter", "Add the song to Today's list", "",
                "101{Ctrl+Enter} => today=101@-1", "101{Enter}||{Ctrl+Enter} => today=101@0"),
            new HelpRow("Today's list", "Ctrl+→", "Show the next song on the list", "101{Enter}||{Ctrl+Enter}||229{Ctrl+Enter}",
                "{Ctrl+Right} => song=229 today=101,229@1"),
            new HelpRow("Today's list", "Ctrl+←", "Show the song before it", "101{Enter}||{Ctrl+Enter}||229{Ctrl+Enter}||{Ctrl+Right}",
                "{Ctrl+Left} => song=101 today=101,229@0"),
            new HelpRow("Today's list", null, "Right-click a Today button to move it or take it off", null),
            new HelpRow("Today's list", null, "Drag a Today button to change the order", "101{Ctrl+Enter}||229{Ctrl+Enter}",
                "{TodayDrag:0:1} => today=229,101@-1", "{TodayNudge:1} => song=229 today=101,229@1"),
            new HelpRow("Today's list", "Ctrl+O|Ctrl+S", "Open or save a Today list (one song per line)", "101{Ctrl+Enter}",
                "{Ctrl+O} => today=101@-1 search='' !overlay", "{Ctrl+S} => today=101@-1 search='' !overlay"),
            new HelpRow("Today's list", null, "More (after Clear list): save, open, paste or copy the list", null),

            new HelpRow("Projector", "F5", "Refresh an active output. Start output turns it on.", "",
                "{F5} => projector=none"),
            new HelpRow("Projector", "Esc", "Songs covering this window? Esc moves them to a small window", null),
            new HelpRow("Projector", null, "Choose a display, then Start output. Stop output releases the display.", null),
            new HelpRow("Projector", "F1|?", "Show or hide this list", "",
                "{F1} => overlay=help", "? => overlay=help", "{F1}{F1} => !overlay"),
        };

        /// <summary>The list must never get in the way during a service: these are checked by --help-test too.</summary>
        static readonly string[] HelpSafetyTests =
        {
            "101{Enter}||{Right}||{Click:theme}{Click:theme} => mode=Show song=101 live=2 cover=none",
            "101{Enter}||{F}245{Click:theme} => song=101 search='245' mode=Find",
            "101{Enter}||{F}245{Ctrl+P}{Click:theme}{Right} => song=101 live=1 overlay=preview private=2",
            "101{Enter}||{F1}||{Right} => live=2 overlay=help",        // the clicker still moves the slides
            "101{Enter}||{F1}||{Next} => live=2 overlay=help",
            "101{Enter}||{Right}||{F1}||{Left}{Right}{Right} => live=3 overlay=help",
            "101{Enter}||{F1}||b|| => cover=black overlay=help",       // and still blanks the screen
            "101{Enter}||{F1}||{OemPeriod} => cover=black overlay=help",
            "101{Enter}||3{Enter}||{F1}||{Escape} => mode=Show live=3 !overlay", // Esc closes it and does nothing else
            "101{Enter}||{F1}||? => mode=Show !overlay",
            "101{Enter}||? => mode=Show search='' overlay=help",      // "?" no longer starts a search
            "{F1}||amaz{Enter} => mode=Show song=004 !overlay",         // typing closes it and is not lost
            "101{Enter}||{F1}||229{Enter} => song=229 !overlay",
            "101{Enter}||{F1}||{Ctrl+Enter} => today=101@0 !overlay",
            "{F1}||{Click:search} => !overlay",
            "sing||? => search='sing?' !overlay",                       // a "?" typed in a search stays in the search
            "{Click:about} => overlay=about",
            "{Click:about}||{F1} => overlay=help",
            "{Click:about}||{Escape} => !overlay",
            "101{Enter}||{Click:about}||{Right} => live=2 overlay=about",
        };

        // ============================================================ overlay (Keys and mouse / About Phos)
        //  Not a separate window and not modal: it covers the song list and the slides, never the Live and Next pictures,
        //  and never takes the keyboard. The clicker and the slide and blank keys keep working while it is up; Esc, F1
        //  or "?" close it; typing, Enter, Tab or Ctrl+key close it and then do what they always do.

        Border overlay;
        TextBlock overlayTitle;
        ContentControl overlayBody;
        string overlayKind; // null, "help" or "about"
        UIElement helpContent;

        UIElement BuildOverlay()
        {
            var dock = new DockPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
            var close = new Button();
            StyleButton(close, "Close");
            close.Margin = new Thickness(0);
            close.Click += (s, e) => { CloseOverlay(); RestoreFocus(); };
            System.Windows.Automation.AutomationProperties.SetName(close, "Close");
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            overlayTitle = new TextBlock { FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Fg, VerticalAlignment = VerticalAlignment.Center };
            head.Children.Add(overlayTitle);
            DockPanel.SetDock(head, Dock.Top);
            dock.Children.Add(head);
            var rule = new Border { Height = 1, Background = Line, Margin = new Thickness(0, 0, 0, 16) };
            DockPanel.SetDock(rule, Dock.Top);
            dock.Children.Add(rule);
            overlayBody = new ContentControl { Focusable = false };
            overlayScroll = new ScrollViewer { Content = overlayBody, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
            var body = new Grid();
            body.Children.Add(overlayScroll);
            body.Children.Add(BuildPrivatePreview());
            dock.Children.Add(body);
            overlay = new Border { Child = dock, Background = BgDark, Padding = new Thickness(18, 12, 18, 0), Visibility = Visibility.Collapsed };
            Grid.SetColumnSpan(overlay, 2);
            return overlay;
        }

        void ShowHelp() { ShowOverlay("help"); }
        void ShowAbout() { ShowOverlay("about"); }

        void ShowOverlay(string kind)
        {
            CloseOverlay();
            overlayKind = kind;
            overlayScroll.ScrollToTop();
            overlayTitle.Text = kind == "help" ? "Keys and mouse" : "About Phos";
            overlayBody.Content = kind == "help" ? (helpContent ?? (helpContent = BuildHelpContent())) : BuildAboutContent();
            overlay.Visibility = Visibility.Visible;
            RestoreFocus(); // the keyboard stays with the search box or the slides
        }

        void CloseOverlay()
        {
            if (patternActive) RemovePattern();
            if (overlayKind == null) return;
            if (overlayKind == "preview") EndPreview();
            if (overlayKind == "connect") { roomPreview=null; previewFrame=null; roomInfo=null; }
            overlayBody.Content = null;
            overlayKind = null;
            overlay.Visibility = Visibility.Collapsed;
        }

        string OverlayState() { return overlayKind == null ? "" : " overlay=" + overlayKind + (privateDeck == null ? "" : " private=" + privateSlide); }

        static bool IsInside(object source, DependencyObject container)
        {
            var d = source as DependencyObject;
            while (d != null)
            {
                if (d == container) return true;
                d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return false;
        }

        /// <summary>Called first for every key. True when the key was used here (F1, or Esc closing the list).</summary>
        bool OverlayKeyDown(Key key, ModifierKeys mods, KeyEventArgs e)
        {
            if (key == Key.F2)
            {
                if (!e.IsRepeat) { if (overlayKind == "plan") CloseOverlay(); else ShowPlan(); }
                e.Handled = true; return true;
            }
            if (key == Key.F1)
            {
                if (!e.IsRepeat) { if (overlayKind == "help") CloseOverlay(); else ShowHelp(); }
                e.Handled = true; return true;
            }
            if (overlayKind == null) return false;
            if (key == Key.Escape) { CloseOverlay(); e.Handled = true; return true; }
            // keys that start something new close it, then do their usual job (typing closes it in OverlayTextInput)
            bool modifierOnly = key == Key.LeftShift || key == Key.RightShift || key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt || key == Key.CapsLock;
            if (key == Key.Enter || key == Key.Tab || key == Key.F3 || key == Key.F5 || ((mods & ModifierKeys.Control) != 0 && !modifierOnly)) CloseOverlay();
            return false;
        }

        /// <summary>"?" when nothing is being typed opens or closes the list; any other typing closes it.</summary>
        bool OverlayTextInput(TextCompositionEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Text)) return false;
            if (e.Text == "?" && gotoDigits.Length == 0 && (mode == Mode.Show || search.Text.Length == 0))
            {
                if (overlayKind == "help") CloseOverlay(); else ShowHelp();
                e.Handled = true; return true;
            }
            CloseOverlay();
            return false;
        }

        UIElement BuildHelpContent()
        {
            var wrap = new WrapPanel();
            foreach (var g in HelpRows.Select(r => r.Group).Distinct())
            {
                var col = new StackPanel { Width = 404, Margin = new Thickness(0, 0, 28, 22) };
                var cap = Caption(g); cap.Margin = new Thickness(0, 0, 0, 8);
                col.Children.Add(cap);
                foreach (var r in HelpRows.Where(x => x.Group == g)) col.Children.Add(HelpLine(r));
                wrap.Children.Add(col);
            }
            return wrap;
        }

        static UIElement HelpLine(HelpRow r)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(126) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var keys = new WrapPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 8, 0) };
            if (r.Keys == null)
                keys.Children.Add(new TextBlock { Text = GlyphMouse, FontFamily = IconFont, FontSize = 14, Foreground = FgDim, Margin = new Thickness(2, 2, 0, 0) });
            else
            {
                var alts = r.Keys.Split('|');
                for (int i = 0; i < alts.Length; i++)
                {
                    if (i > 0) keys.Children.Add(new TextBlock { Text = "or", FontSize = 12.5, Foreground = FgFaint, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 5, 1) });
                    var together = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
                    foreach (var k in alts[i].Split('+')) together.Children.Add(KeyCap(k));
                    keys.Children.Add(together);
                }
            }
            grid.Children.Add(keys);
            var text = new TextBlock { Text = r.Text, FontSize = 14, Foreground = Fg, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) };
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            return grid;
        }

        UIElement BuildAboutContent()
        {
            var p = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
            p.Children.Add(new TextBlock { Text = "Phos " + VersionText, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Fg });
            p.Children.Add(new TextBlock { Text = "Shows worship song lyrics from PowerPoint files on a projector.", FontSize = 14, Foreground = FgDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 20) });

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            Action<string, UIElement> row = (label, value) =>
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                int n = grid.RowDefinitions.Count - 1;
                var l = new TextBlock { Text = label, FontSize = 13, Foreground = FgDim, Margin = new Thickness(0, 1, 12, 12) };
                Grid.SetRow(l, n); grid.Children.Add(l);
                var fe = (FrameworkElement)value; fe.Margin = new Thickness(0, 0, 0, 12);
                Grid.SetRow(value, n); Grid.SetColumn(value, 1); grid.Children.Add(value);
            };
            Func<string, TextBlock> val = t => new TextBlock { Text = t, FontSize = 14, Foreground = Fg, TextWrapping = TextWrapping.Wrap };

            var logPart = new StackPanel();
            logPart.Children.Add(val(Log.FilePath));
            var open = new Button();
            StyleButton(open, IconText(GlyphFolder, "Open log folder", false));
            open.Margin = new Thickness(0, 8, 0, 0); open.HorizontalAlignment = HorizontalAlignment.Left;
            open.ToolTip = "The log notes what happened, for whoever helps when something goes wrong";
            open.Click += (s, e) => OpenLogFolder();
            logPart.Children.Add(open);
            row("Log file", logPart);
            row("Settings file", val(Settings.Where));
            row("License", val("MIT · See LICENSE.txt"));
            if (Website.Length > 0) row("Website", val(Website));
            p.Children.Add(grid);
            p.Children.Add(new TextBlock { Text = "Copyright © Phos contributors", FontSize = 13, Foreground = FgFaint, Margin = new Thickness(0, 6, 0, 0) });
            return p;
        }

        void OpenLogFolder()
        {
            try
            {
                string dir = Path.GetDirectoryName(Log.FilePath);
                Directory.CreateDirectory(dir);
                if (!TestMode) System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception ex) { Log.Write(ex); ShowError("Could not open the log folder: " + ex.Message); }
            RestoreFocus();
        }

        // ============================================================ getting started (no songs folder yet)

        Border firstRunPanel;
        readonly TextBlock[] firstRunMarks = new TextBlock[3];
        readonly Button firstRun43 = new Button(), firstRun169 = new Button();
        bool aspectPicked; // a shape was clicked since the program started

        UIElement BuildFirstRun()
        {
            var p = new StackPanel { MaxWidth = 660, HorizontalAlignment = HorizontalAlignment.Left };
            p.Children.Add(new TextBlock { Text = "Getting started", FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Fg, Margin = new Thickness(0, 0, 0, 4) });
            p.Children.Add(new TextBlock { Text = "Three things to set up once on this computer.", FontSize = 14, Foreground = FgDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });

            var choose = new Button();
            StyleButton(choose, IconText(GlyphFolder, "Choose folder", false));
            choose.Margin = new Thickness(0);
            choose.Click += (s, e) => ChooseFolder();
            p.Children.Add(FirstRunStep(0, StepTitle("Pick your songs folder"),
                "The folder with your song PowerPoint files (.pptx). Folders inside it are included.", choose));

            var shape = new StackPanel { Orientation = Orientation.Horizontal };
            StyleButton(firstRun43, "4:3"); firstRun43.Click += (s, e) => SetAspect("4:3");
            StyleButton(firstRun169, "16:9"); firstRun169.Click += (s, e) => SetAspect("16:9");
            firstRun43.Margin = firstRun169.Margin = new Thickness(0);
            firstRun43.MinWidth = firstRun169.MinWidth = 52; firstRun43.Height = firstRun169.Height = 36;
            shape.Children.Add(firstRun43); shape.Children.Add(firstRun169);
            p.Children.Add(FirstRunStep(1, StepTitle("Choose 4:3 or 16:9"),
                "The shape of the projector screen: 4:3 is squarer, 16:9 is wide. It can be changed later at the top.", shape));

            p.Children.Add(FirstRunStep(2,StepTitle("Select a display and start output"),
                "Use Windows+P and Extend. Choose a screen under Displays. Songs stay private until you click Start output.",null));

            firstRunPanel = new Border { Child = p, Margin = new Thickness(0, 2, 0, 0) };
            UpdateFirstRun();
            return firstRunPanel;
        }

        static TextBlock StepTitle(string text)
        {
            return new TextBlock { Text = text, FontSize = 15, Foreground = Fg, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        }

        UIElement FirstRunStep(int i, UIElement title, string detail, UIElement action)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var mark = firstRunMarks[i] = new TextBlock { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(2, 1, 0, 0) };
            g.Children.Add(mark);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(title);
            text.Children.Add(new TextBlock { Text = detail, FontSize = 13, Foreground = FgDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            if (action != null)
            {
                var fe = (FrameworkElement)action;
                fe.VerticalAlignment = VerticalAlignment.Center; fe.Margin = new Thickness(20, 0, 0, 0);
                Grid.SetColumn(action, 2);
                g.Children.Add(action);
            }
            return new Border { Child = g, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, i == 2 ? 1 : 0), Padding = new Thickness(0, 14, 0, 14) };
        }

        /// <summary>Shows the steps while no songs folder has been chosen, and ticks off the ones that are done.</summary>
        void UpdateFirstRun()
        {
            if (firstRunPanel == null) return;
            bool show = string.IsNullOrEmpty(settings.SongsFolder) && song == null;
            firstRunPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            songTitle.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            if (!show) return;
            bool wide = settings.Aspect == "16:9";
            firstRun43.Background = wide ? BgItem : Selected;
            firstRun169.Background = wide ? Selected : BgItem;
            MarkStep(0, false);
            MarkStep(1, aspectPicked);
            MarkStep(2, display != null && display.Monitor != null);
        }

        void MarkStep(int i, bool done)
        {
            var m = firstRunMarks[i];
            m.Text = done ? GlyphCheck : (i + 1).ToString();
            m.FontFamily = done ? IconFont : UiFont;
            m.FontSize = done ? 14 : 15;
            m.FontWeight = done ? FontWeights.Normal : FontWeights.SemiBold;
            m.Foreground = done ? FocusRing : FgDim;
            System.Windows.Automation.AutomationProperties.SetName(m, done ? "Done" : "Step " + (i + 1));
        }

        public string TestFirstRun()
        {
            if (firstRunPanel == null || firstRunPanel.Visibility != Visibility.Visible) return "hidden";
            return string.Join(",", firstRunMarks.Select(m => m.Text == GlyphCheck ? "done" : "todo"));
        }

        // ============================================================ --help-test

        /// <summary>Runs every test in the key list (and the safety checks) on a fresh window. Prints one line per check.</summary>
        public static int HelpTest(string folder)
        {
            var cases = new List<string[]>();
            foreach (var r in HelpRows)
                if (r.Tests != null)
                    foreach (var t in r.Tests) cases.Add(new[] { (r.Keys ?? "click") + "  " + r.Text, r.Setup ?? "", t });
            foreach (var t in HelpSafetyTests) cases.Add(new[] { "while the list is up", "", t });
            if (Application.Current != null) Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown; // one window after another
            int fails = 0;
            foreach (var c in cases)
            {
                int arrow = c[2].IndexOf("=>");
                string steps = c[2].Substring(0, arrow).Trim(), expect = c[2].Substring(arrow + 2).Trim();
                var w = new OperatorWindow { TestMode = true, Left = -4000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
                Native.Disable(w);
                w.Show();
                w.UseFolder(folder);
                string script = (c[1].Length > 0 ? c[1] + "||" : "") + steps;
                foreach (var step in script.Split(new[] { "||" }, StringSplitOptions.None)) { w.TestKeys(step); w.TestPause(); }
                w.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                string state = " " + w.TestState() + " projector=" + w.TestDisplayMonitor() + " ";
                var missing = expect.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(tok =>
                {
                    bool not = tok.StartsWith("!");
                    string word = not ? tok.Substring(1) : tok;
                    bool has = word.Contains("=") ? state.Contains(" " + word + " ") : state.Contains(" " + word + "=");
                    return has == not;
                }).ToList();
                bool ok = missing.Count == 0;
                if (!ok) fails++;
                Console.WriteLine((ok ? "ok    " : "FAIL  ") + c[0] + "  |  " + script + " => " + expect + (ok ? "" : "   got:" + state.TrimEnd()));
                w.Close();
            }
            Console.WriteLine("help: " + (cases.Count - fails) + "/" + cases.Count + " passed");
            return fails == 0 ? 0 : 1;
        }
    }
}
