// Phos - today's list (the order of service): the Today row, Ctrl+Right, and saving, opening, pasting and copying a list.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Phos
{
    /// <summary>A list of songs as plain text, one per line ("245 - Great Is Your Mercy"), so a leader can type it,
    /// e-mail it, or paste it from a bulletin. Reading it never changes anything: the window decides what to do with it.</summary>
    public static class TodayListText
    {
        public class Line
        {
            public int Number;        // line number in the text, from 1
            public string Text;       // the line as written (trimmed)
            public SongEntry Song;    // null: no song matches it
            public string Problem;    // why nothing matched
            public string Check;      // matched, but worth a look ("song 245 is Holy Holy Holy, the list says Amazing Grace")
        }

        /// <summary>The line a song is saved as: "245 - Great Is Your Mercy", or just the name when it has no number.</summary>
        public static string LineFor(SongEntry e)
        {
            return e.Number.Length > 0 ? e.ShownNumber + " - " + e.Title : e.Title;
        }

        /// <summary>Reads the bytes of a text file whatever program wrote it: UTF-8 (with or without BOM), UTF-16
        /// (Notepad's "Unicode", with or without BOM), or the PC's own code page (old Notepad, "ANSI").</summary>
        public static string Decode(byte[] b)
        {
            if (b == null || b.Length == 0) return "";
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
            // UTF-16 without a BOM: text in Latin letters has a zero in every other byte
            int n = Math.Min(b.Length, 4000), zeroOdd = 0, zeroEven = 0;
            for (int i = 0; i < n; i++) if (b[i] == 0) { if (i % 2 == 1) zeroOdd++; else zeroEven++; }
            if (n >= 4 && zeroOdd > n / 4 && zeroEven == 0) return Encoding.Unicode.GetString(b);
            if (n >= 4 && zeroEven > n / 4 && zeroOdd == 0) return Encoding.BigEndianUnicode.GetString(b);
            try { return new UTF8Encoding(false, true).GetString(b); }
            catch (DecoderFallbackException) { return Encoding.Default.GetString(b); } // "Señor" saved by old Notepad
        }

        static bool NumberIs(SongEntry e, string q)
        {
            return e.Number.Length > 0 && string.Equals(e.Number.TrimStart('0'), q.TrimStart('0'), StringComparison.OrdinalIgnoreCase);
        }

        static string Plain(string s) { return Library.Normalize(s).Trim(); }

        // song names already made plain (every line compares against every song: 40 lines x 1,000 songs)
        static readonly Dictionary<string, string> plainTitles = new Dictionary<string, string>();
        static string PlainTitle(SongEntry e)
        {
            string p;
            if (!plainTitles.TryGetValue(e.Title, out p)) { p = Plain(e.Title); if (plainTitles.Count < 20000) plainTitles[e.Title] = p; }
            return p;
        }

        // "245 - Name", "245. Name", "245: Name", "245) Name", "245 Name", "0245 Name"; not "10,000 Reasons", "12-24 Candlelight"
        static readonly Regex NumFirst = new Regex(@"^([0-9]+[A-Za-z]?)(?=$|[\s\-–—.:)_])(?![-–—./,][0-9])[\s\-–—.:)_]*(.*)$");
        // "Great Is Your Mercy - 245"
        static readonly Regex NumLast = new Regex(@"^(.*[^\s\-–—#])\s*[-–—]\s*#?\s*([0-9]{1,4}[A-Za-z]?)\s*$");

        /// <summary>The song a name means, or null with the reason. Exact name first; then a search that finds one song only.</summary>
        static SongEntry ByTitle(List<SongEntry> library, string title, out string problem)
        {
            problem = null;
            string nt = Plain(title);
            if (nt.Length == 0) { problem = "no song name"; return null; }
            var exact = library.FirstOrDefault(e => PlainTitle(e) == nt);
            if (exact != null) return exact;
            bool approx;
            var found = Library.Find(library, title, out approx);
            // the search finds one song only ("be still" for "Be Still and Know"). A near miss (a typo, a wrong word)
            // is never taken: a wrong song on the plan is worse than an amber "?" that says what to fix.
            if (found.Count == 1 && !approx) return found[0];
            problem = approx ? "not found; closest: " + string.Join(", ", found.Take(2).Select(LineFor)) + (found.Count > 2 ? "…" : "")
                : found.Count > 1 ? found.Count + " songs match it (" + string.Join(", ", found.Take(2).Select(LineFor)) + (found.Count > 2 ? "…" : "") + ")"
                : "not found";
            return null;
        }

        /// <summary>Does this song's name fit what the list says (a word left out or a letter wrong is fine)?</summary>
        static bool NameFits(SongEntry e, string title)
        {
            string a = PlainTitle(e), b = Plain(title);
            if (b.Length == 0 || a == b || (" " + a + " ").Contains(" " + b + " ") || (" " + b + " ").Contains(" " + a + " ")) return true;
            return Library.Find(new List<SongEntry> { e }, title).Count > 0;
        }

        public static Line MatchLine(List<SongEntry> library, string raw, int lineNo)
        {
            var r = new Line { Number = lineNo, Text = raw.Trim() };
            string s = r.Text.Trim('\uFEFF', '\u200B', '\u00A0', ' ', '\t');
            s = Regex.Replace(s, @"^[-*•·–—]\s+", ""); // a bullet list
            // a whole path or file name ("C:\Songs\245 - Name.pptx")
            int slash = s.LastIndexOfAny(new[] { '\\', '/' });
            if (slash >= 0 && Regex.IsMatch(s, @"\.pp(?:tx|sx|tm|t|s)$", RegexOptions.IgnoreCase)) s = s.Substring(slash + 1);
            s = Library.CleanQuery(s); // "#245", "Hymn 245", "No. 245", ".pptx"
            r.Text = r.Text.Length > 200 ? r.Text.Substring(0, 200) : r.Text;
            if (s.Length == 0) { r.Problem = "no song name"; return r; }

            string num = null, title = s;
            var m = NumFirst.Match(s);
            if (m.Success) { num = m.Groups[1].Value; title = m.Groups[2].Value.Trim(); }
            else if ((m = NumLast.Match(s)).Success) { num = m.Groups[2].Value; title = m.Groups[1].Value.Trim(); }

            string problem;
            if (num != null)
            {
                var byNum = library.Where(e => NumberIs(e, num)).ToList();
                if (byNum.Count > 0)
                {
                    if (title.Length == 0) { r.Song = byNum[0]; return r; }
                    var same = byNum.FirstOrDefault(e => NameFits(e, title));
                    if (same != null) { r.Song = same; return r; }
                    // the number and the name disagree: a name that is exactly a song's name wins
                    // ("1. Amazing Grace" copied from a numbered list); otherwise the number, with a note to check
                    string pt = Plain(title);
                    var named = library.FirstOrDefault(e => PlainTitle(e) == pt);
                    if (named != null) { r.Song = named; r.Check = "song " + num + " is " + byNum[0].Title + ", so " + LineFor(named) + " was used (the name matched)"; return r; }
                    r.Song = byNum[0];
                    r.Check = "song " + byNum[0].ShownNumber + " is " + byNum[0].Title + ", the list says " + title;
                    return r;
                }
                // no song with that number: perhaps a name that starts with a number ("500 Miles"), or a wrong number
                r.Song = ByTitle(library, s, out problem);
                if (r.Song == null && title.Length > 0) r.Song = ByTitle(library, title, out problem);
                if (r.Song == null) { r.Problem = "no song " + num + (title.Length > 0 ? " or " + title : ""); return r; }
                r.Check = "there is no song " + num + ", so " + LineFor(r.Song) + " was used (the name matched)";
                return r;
            }
            r.Song = ByTitle(library, s, out problem);
            if (r.Song == null) r.Problem = problem;
            return r;
        }

        /// <summary>Every line that has something on it, matched to a song where possible. Blank lines are skipped.</summary>
        public static List<Line> Match(List<SongEntry> library, string text)
        {
            int total;
            return Match(library, text, int.MaxValue, out total);
        }

        /// <summary>The first max lines that have something on it (a long e-mail pasted by mistake is not read to the end);
        /// total counts them all.</summary>
        public static List<Line> Match(List<SongEntry> library, string text, int max, out int total)
        {
            var result = new List<Line>();
            total = 0;
            plainTitles.Clear(); // song names can change between calls (a rescan)
            var lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].Trim('\uFEFF', '\u200B', '\u00A0', ' ', '\t');
                if (t.Length == 0) continue;
                total++;
                if (result.Count < max) result.Add(MatchLine(library, lines[i], i + 1));
            }
            return result;
        }
    }

    public partial class OperatorWindow
    {
        // ============================================================ today's list
        //  The songs for this service, in order. Ctrl+Enter in the search adds one; Ctrl+Right opens the next.

        const int TodayMax = 40;
        /// <summary>Per song on the list: 0 not sung yet, 1 sung, 2 sung ahead of its turn (the leader skipped ahead to it).
        /// Only for this session: a list opened tomorrow starts fresh.</summary>
        readonly List<int> todayMark = new List<int>();
        int todayLeftFrom = -1; // the furthest place Ctrl+Left was pressed from: Ctrl+Right comes back that far, song by song
        string todayUsed = ""; // the day a song from the list was last on the screen ("2026-12-20"), "" = not used yet
        /// <summary>A line of an opened list that matched no song is kept on the list (an amber "?" button) as "?" + its text.</summary>
        const string Unmatched = "?";
        Button todayClearLink, todayMoreLink; // the "Clear list" and "..." links at the end of the Today row

        static bool IsUnmatched(string item) { return item.StartsWith(Unmatched); }

        void LoadToday()
        {
            todayBar.Background = System.Windows.Media.Brushes.Transparent; // so a right-click between the buttons finds the row
            todayBar.MouseRightButtonUp += (s, e) => { if (!e.Handled) { ShowListMenu(todayBar); e.Handled = true; } };
            todayBar.PreviewMouseMove += (s, e) => { if (todayDragging) { TodayDragMove(e.GetPosition(todayBar)); e.Handled = true; } };
            todayBar.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (todayDragging) { TodayDragEnd(e.GetPosition(todayBar)); e.Handled = true; }
                else todayDragFrom = -1; // let go without dragging: a later move over a button must not start one
            };
            todayBar.LostMouseCapture += (s, e) => { if (todayDragging) TodayDragCancel(); };

            // "2026-12-20;2026-12-20|path|path": the day the list was last changed; the day it was last used in a service
            // (empty: not used yet). An older version wrote only the first date.
            var parts = (settings.Today ?? "").Split('|');
            if (parts.Length < 2) return;
            string head = parts[0], changed = head, used = head;
            int semi = head.IndexOf(';');
            if (semi >= 0) { changed = head.Substring(0, semi); used = head.Substring(semi + 1); }
            // Last week's list is not this week's: once a list has been used, it is forgotten when it has been neither used
            // nor changed for 5 days. A list made or opened ahead of time and not used yet stays until it is cleared.
            if (used.Length > 0)
            {
                DateTime u, c;
                bool usedOk = ParseDay(used, out u) && TodayStillGood(u);
                bool changedOk = ParseDay(changed, out c) && TodayStillGood(c);
                if (!usedOk && !changedOk) { settings.Today = ""; return; }
                todayUsed = usedOk ? used : "";
            }
            foreach (var p in parts.Skip(1).Where(p => p.Length > 0).Take(TodayMax)) { today.Add(p); todayMark.Add(0); }
        }

        static bool ParseDay(string s, out DateTime day)
        {
            // the date is always written the same way (2026-12-20), whatever calendar Windows is set to;
            // a list saved by an older version in the local calendar (Thai, Arabic) is still understood
            return DateTime.TryParseExact(s, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out day)
                || DateTime.TryParseExact(s, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out day);
        }

        static bool TodayStillGood(DateTime saved) { return (DateTime.Today - saved).TotalDays <= 5 && saved <= DateTime.Today.AddDays(1); }

        static string DayText(DateTime d) { return d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture); }

        void SaveToday()
        {
            if (today.Count == 0) todayUsed = "";
            settings.Today = today.Count == 0 ? "" : DayText(DateTime.Today) + ";" + todayUsed + "|" + string.Join("|", today);
            settings.Save();
        }

        SongEntry TodayEntry(int i)
        {
            return i < 0 || i >= today.Count || IsUnmatched(today[i]) ? null : library.FirstOrDefault(l => string.Equals(l.Path, today[i], StringComparison.OrdinalIgnoreCase));
        }

        bool AddToday(SongEntry e)
        {
            if (e == null) return false;
            if (today.Count >= TodayMax) { ShowError("Today's list is full (" + TodayMax + " songs)."); return false; }
            today.Add(e.Path); todayMark.Add(0);
            lastAdd = Clock.Now;
            // adding the song that is open now: the list starts from here
            if (songEntry != null && songEntry.Path == e.Path && (TodayEntry(todayPos) == null || TodayEntry(todayPos).Path != e.Path)) todayPos = today.Count - 1;
            SaveToday();
            UpdateToday();
            ShowNextUp(); // on the last slide the Next box names the song just added
            SetStatus("Added " + e + " to Today (" + today.Count + (today.Count == 1 ? " song)." : " songs).") + " Ctrl+Right opens the next one.");
            return true;
        }

        /// <summary>The list starts over when its first song is opened again (the service begins after a run-through
        /// of the songs): nothing counts as sung any more.</summary>
        void TodayStartOver()
        {
            if (GuestLayer || (!OnAir && !Settings.Practice) || held!=null || cover!=null) return;
            for (int k = 0; k < todayMark.Count; k++) todayMark[k] = 0;
            todayLeftFrom = -1;
        }

        void OpenToday(int i)
        {
            var e = TodayEntry(i);
            if (e == null) return;
            // the same song twice in a row on the list: the second time starts from the top again
            bool again = i != todayPos && song != null && songEntry != null && songEntry.Path == e.Path;
            int before = todayPos;
            todayPos = i;
            LoadSong(e);
            bool opened = songEntry != null && songEntry.Path == e.Path;
            // It would not open. A busy file can be tried again; for a damaged file or an old .ppt the list
            // moves on, so the next Ctrl+Right reaches the song after it instead of the same error for ever.
            if (!opened && loadRetryable) todayPos = before;
            if (todayPos != before)
            {
                if (todayPos == FirstOnList()) TodayStartOver();
                todayLeftFrom = -1; // (StepToday sets it again for Ctrl+Left)
            }
            if (opened && again) { ResetVerses(); GoTo(FirstVisible()); }
            UpdateToday();
            ShowNextUp();
        }

        int FirstOnList() { for (int k = 0; k < today.Count; k++) if (TodayEntry(k) != null) return k; return -1; }

        /// <summary>A song opened by number or from the song list that is on today's list: the list follows along.</summary>
        void FollowToday(SongEntry e)
        {
            if (TodayEntry(todayPos) != null && TodayEntry(todayPos).Path == e.Path) return;
            int j = today.FindIndex(Math.Max(0, todayPos + 1), x => string.Equals(x, e.Path, StringComparison.OrdinalIgnoreCase));
            if (j < 0) j = today.FindIndex(x => string.Equals(x, e.Path, StringComparison.OrdinalIgnoreCase));
            if (j < 0) return;
            if (j == FirstOnList() && todayPos != j) TodayStartOver();
            todayPos = j;
            todayLeftFrom = -1;
        }

        /// <summary>Called for every slide shown: notes that the list is in use, and that this song has been sung
        /// (it went past its first slide while it was the current song on the list).</summary>
        void NoteTodaySlide()
        {
            if (todayPos < 0 || todayPos >= today.Count || songEntry == null || !string.Equals(songEntry.Path, today[todayPos], StringComparison.OrdinalIgnoreCase)) return;
            string day = DayText(DateTime.Today);
            if (todayUsed != day) { todayUsed = day; SaveToday(); }
            if (live == FirstVisible() || todayMark[todayPos] != 0) return;
            // sung ahead of its turn: an earlier song on the list has not been sung yet
            bool early = false;
            for (int k = 0; k < todayPos; k++) if (todayMark[k] == 0 && TodayEntry(k) != null) { early = true; break; }
            todayMark[todayPos] = early ? 2 : 1;
            if (overlayKind == "plan") RefreshPlan();
        }

        /// <summary>What to call a list entry whose file is not in the song folder any more ("245").</summary>
        static string MissingName(string path)
        {
            if (IsUnmatched(path)) { string t = path.Substring(Unmatched.Length); return t.Length > 14 ? t.Substring(0, 14) + "…" : t; }
            string name = System.IO.Path.GetFileNameWithoutExtension(path) ?? "";
            var m = Regex.Match(name, @"^\s*[0-9]+[A-Za-z]?");
            if (m.Success) return m.Value.Trim();
            return name.Length > 14 ? name.Substring(0, 14) + "…" : name;
        }

        string ChipName(int i)
        {
            var e = TodayEntry(i);
            return e == null ? MissingName(today[i]) : e.Number.Length > 0 ? e.ShownNumber : (e.Title.Length > 14 ? e.Title.Substring(0, 14) + "…" : e.Title);
        }

        /// <summary>The next (or previous) song in today's list that still exists, or -1. Going forward, a song that
        /// was already sung ahead of its turn is passed over (the leader skipped to it, then went back), except the one
        /// Ctrl+Left just came from.</summary>
        int TodayNeighbour(int dir)
        {
            for (int i = todayPos + dir; i >= 0 && i < today.Count; i += dir)
            {
                if (TodayEntry(i) == null) continue;
                if (dir > 0 && todayMark[i] == 2 && i > todayLeftFrom) continue;
                return i;
            }
            return -1;
        }

        void StepToday(int dir)
        {
            if (today.Count == 0) { SetStatus("Today's list is empty. Find a song and press Ctrl+Enter to add it."); return; }
            int i = TodayNeighbour(dir);
            // songs in between are passed over: say which, and why
            var gone = new List<string>(); var sung = new List<string>();
            bool noMatch = false;
            int stop = i >= 0 ? i : dir > 0 ? today.Count : -1;
            for (int k = todayPos + dir; k != stop && k >= 0 && k < today.Count; k += dir)
            {
                if (TodayEntry(k) == null) { gone.Add(MissingName(today[k])); noMatch |= IsUnmatched(today[k]); }
                else sung.Add(ChipName(k));
            }
            if (i < 0)
            {
                SetStatus(dir < 0 ? "That is the first song in Today's list."
                    : sung.Count > 0 ? "The rest of Today's list was sung already (" + string.Join(", ", sung) + "). Click its button to show one again."
                    : "That was the last song in Today's list.");
                return;
            }
            int left = dir < 0 ? Math.Max(todayLeftFrom, todayPos) : i >= todayLeftFrom ? -1 : todayLeftFrom;
            OpenToday(i);
            todayLeftFrom = left;
            if (i >= today.Count || songEntry == null || !string.Equals(songEntry.Path, today[i], StringComparison.OrdinalIgnoreCase)) return;
            if (gone.Count > 0)
                ShowError("Skipped " + string.Join(", ", gone) + " on Today's list: " + (noMatch ? "no song file matches it." : "the file is not in the songs folder any more."));
            else if (sung.Count > 0)
                SetStatus("Passed over " + string.Join(", ", sung) + ": sung earlier in this service. Click its button to show it again.");
        }

        void UpdateToday()
        {
            RefreshPlan();
            todayBar.Children.Clear();
            todayBar.Visibility = today.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (today.Count == 0) return;
            todayBar.Children.Add(new TextBlock { Text = "Today", Foreground = FgDim, FontSize = 12.5, Width = 42, Margin = new Thickness(0, 5, 4, 0),
                ToolTip = "The songs for this service, in order. Ctrl+Right opens the next one.\nDrag a button to change the order. Right-click for more." });
            for (int i = 0; i < today.Count; i++)
            {
                var entry = TodayEntry(i);
                int index = i;
                var b = new Button();
                b.Tag = index;
                if (entry == null)
                {
                    // File renamed, deleted or in another folder (or a line of an opened list that matched no song). Kept in case
                    // it comes back, but SHOWN, so nobody finds out in the middle of the service that Ctrl+Right quietly skipped a song.
                    StyleButton(b, MissingName(today[i]) + " ?");
                    b.Foreground = Warn;
                    b.ToolTip = IsUnmatched(today[i])
                        ? "\"" + today[i].Substring(Unmatched.Length) + "\"\nNo song in the songs folder matches this line of the list.\nFind the song and add it, then click here to take this one off."
                        : System.IO.Path.GetFileName(today[i]) + "\nThis file is not in the songs folder any more (renamed or deleted?).\nFind the song again and add it, then click here to take this one off.";
                    b.Click += (s, e) => { if (!TodayClickEaten()) RemoveToday(index); };
                    System.Windows.Automation.AutomationProperties.SetName(b, "Today: " + MissingName(today[i]) + ", not found");
                }
                else
                {
                    StyleButton(b, ChipName(i));
                    bool open = i == todayPos && songEntry != null && songEntry.Path == entry.Path;
                    bool sung = !open && todayMark[i] != 0;
                    if (open) { b.Background = Selected; var chip = b; Dispatcher.BeginInvoke(new Action(() => chip.BringIntoView()), DispatcherPriority.Loaded); } // (a very long list scrolls)
                    if (sung) b.Foreground = FgDim; // sung already: a little quieter, so "where are we" reads at a glance
                    b.ToolTip = entry + (open ? "  (open now)" : sung ? "  (sung)" : "") + "\nDrag to move it. Right-click for more.";
                    System.Windows.Automation.AutomationProperties.SetName(b, "Today: " + (entry.Number.Length > 0 ? entry.ShownNumber + " " : "") + entry.Title + (sung ? ", sung" : ""));
                    b.Click += (s, e) => { if (!TodayClickEaten() && !TooSoon(lastLoad)) OpenToday(index); };
                }
                b.Margin = new Thickness(0, 0, 6, 6); b.Padding = new Thickness(10, 4, 10, 4); b.FontSize = 14;
                b.PreviewMouseLeftButtonDown += (s, e) => TodayDragPress(index, e.GetPosition(todayBar));
                b.PreviewMouseMove += (s, e) => { if (e.LeftButton == MouseButtonState.Pressed) TodayDragMove(e.GetPosition(todayBar)); };
                b.MouseRightButtonUp += (s, e) => { ShowChipMenu(b, index); e.Handled = true; };
                todayBar.Children.Add(b);
            }
            var clear = new Button();
            StyleLink(clear, "Clear list");
            clear.Tag = "clear";
            clear.BorderThickness = new Thickness(0); // a link, not another song button
            clear.Margin = new Thickness(6, 0, 0, 6);
            clear.ToolTip = "Empty Today's list";
            bool armed = false; // there is no undo, so the first click only asks
            clear.Click += (s, e) =>
            {
                if (!armed)
                {
                    armed = true;
                    clear.Content = "Remove all " + today.Count + "? Click again";
                    clear.Foreground = Warn;
                    var back = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                    back.Tick += (s2, e2) => { back.Stop(); armed = false; clear.Content = "Clear list"; clear.Foreground = FgDim; };
                    back.Start();
                    return;
                }
                today.Clear(); todayMark.Clear(); todayPos = -1; todayLeftFrom = -1; SaveToday(); UpdateToday(); ShowNextUp(); SetStatus("Today's list is empty.");
            };
            // "More": save, open, paste, copy. A plain word in the same quiet link style as "Clear list".
            var more = new Button();
            StyleLink(more, "More");
            more.Tag = "list";
            more.BorderThickness = new Thickness(0);
            more.Margin = new Thickness(0, 0, 0, 6);
            more.ToolTip = "More: save this list, open a saved one, or copy it to send to the band";
            System.Windows.Automation.AutomationProperties.SetName(more, "More list choices");
            more.Click += (s, e) => ShowListMenu(more);
            // the two links stay together when the row wraps (a lone "..." on a line of its own looks like a mistake)
            var links = new StackPanel { Orientation = Orientation.Horizontal };
            links.Children.Add(clear); links.Children.Add(more);
            todayBar.Children.Add(links);
            todayClearLink = clear; todayMoreLink = more;
        }

        void RemoveToday(int i)
        {
            if (i < 0 || i >= today.Count) return;
            today.RemoveAt(i); todayMark.RemoveAt(i);
            if (i < todayPos) todayPos--; else if (i == todayPos) todayPos = i - 1;
            todayLeftFrom = -1;
            SaveToday();
            UpdateToday();
            ShowNextUp();
        }

        /// <summary>Moves a song to another place on the list. The current place stays with the song that is open.</summary>
        void MoveToday(int from, int to)
        {
            if (from < 0 || from >= today.Count || to < 0 || to >= today.Count || from == to) return;
            string p = today[from]; int mk = todayMark[from];
            today.RemoveAt(from); todayMark.RemoveAt(from);
            today.Insert(to, p); todayMark.Insert(to, mk);
            if (todayPos == from) todayPos = to;
            else if (from < todayPos && to >= todayPos) todayPos--;
            else if (from > todayPos && to <= todayPos) todayPos++;
            todayLeftFrom = -1;
            SaveToday();
            UpdateToday();
            ShowNextUp();
            SetStatus("Moved " + ChipName(to) + " to place " + (to + 1) + " of " + today.Count + " on Today's list.");
        }

        /// <summary>After the last slide, the Next box says which song comes next in today's list.</summary>
        void ShowNextUp()
        {
            if (song == null || live < 1 || NextVisible(live, +1) > 0) return;
            var next = TodayEntry(TodayNeighbour(+1));
            string nextName = next == null ? "" : (next.Number.Length > 0 ? next.ShownNumber + " " : "") + (next.Title.Length > 40 ? next.Title.Substring(0, 40) + "…" : next.Title);
            string text = "End of song" + (next != null ? "\nNext: " + nextName + "\nCtrl+Right opens it" : "");
            nextPreview.Child = new TextBlock { Text = text, ToolTip = text, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Hex("#D5DEE5"), FontSize = 13, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6) };
        }

        void OnResultRightClick(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(results, e.OriginalSource as DependencyObject) as ListBoxItem;
            var entry = item == null ? null : item.DataContext as SongEntry;
            if (entry == null) return;
            if (entry.Original != null) entry = entry.Original; // a row found by its words is a copy of the song
            var menu = new ContextMenu { PlacementTarget = item, FontSize = 15 };
            var add = new MenuItem { Header = "Add to Today's list" };
            add.Click += (s2, e2) => AddToday(entry);
            if (!Pref.Simple) menu.Items.Add(add);
            AddPreviewMenu(menu, entry);
            AddSongActions(menu, entry);
            menu.Items.Add(MenuSeparator());
            if (!Pref.Simple) AddListItems(menu, false);
            menu.Closed += (s2, e2) => RestoreFocus();
            menu.IsOpen = true;
            e.Handled = true;
        }

        // ------------------------------------------------------------ menus

        ContextMenu ShowChipMenu(Button chip, int i)
        {
            if (i < 0 || i >= today.Count) return null;
            var menu = new ContextMenu { PlacementTarget = chip, FontSize = 15 };
            AddPreviewMenu(menu, TodayEntry(i));
            var earlier = new MenuItem { Header = "Move earlier", IsEnabled = i > 0 };
            earlier.Click += (s, e) => MoveToday(i, i - 1);
            var later = new MenuItem { Header = "Move later", IsEnabled = i < today.Count - 1 };
            later.Click += (s, e) => MoveToday(i, i + 1);
            var rem = new MenuItem { Header = "Take " + ChipName(i) + " off Today's list" };
            rem.Click += (s, e) => RemoveToday(i);
            menu.Items.Add(earlier); menu.Items.Add(later); menu.Items.Add(rem);
            menu.Items.Add(MenuSeparator());
            AddListItems(menu, true);
            menu.Closed += (s, e) => RestoreFocus();
            menu.IsOpen = true;
            return menu;
        }

        ContextMenu ShowListMenu(UIElement at)
        {
            var menu = new ContextMenu { PlacementTarget = at, Placement = PlacementMode.Bottom, FontSize = 15 };
            AddListItems(menu, true);
            menu.Closed += (s, e) => RestoreFocus();
            menu.IsOpen = true;
            return menu;
        }

        void AddListItems(ContextMenu menu, bool all)
        {
            var plan = new MenuItem { Header = "Today's service", InputGestureText = "F2" };
            plan.Click += (s, e) => ShowPlan();
            menu.Items.Add(plan);
            if (all && today.Count > 0)
            {
                var save = new MenuItem { Header = "Save Today's list…" };
                save.Click += (s, e) => SaveTodayFile();
                var copy = new MenuItem { Header = "Copy Today's list" };
                copy.Click += (s, e) => CopyToday();
                menu.Items.Add(save); menu.Items.Add(copy);
            }
            var open = new MenuItem { Header = "Open a Today list…" };
            open.Click += (s, e) => OpenTodayFile();
            var paste = new MenuItem { Header = "Paste a Today list" };
            paste.Click += (s, e) => PasteToday();
            menu.Items.Add(open); menu.Items.Add(paste);
        }

        // ------------------------------------------------------------ save, open, paste, copy

        /// <summary>The list as plain text, one song per line, the way it is saved, copied and opened.</summary>
        string TodayText()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < today.Count; i++)
            {
                var e = TodayEntry(i);
                string line = e != null ? TodayListText.LineFor(e)
                    : IsUnmatched(today[i]) ? today[i].Substring(Unmatched.Length)
                    : System.IO.Path.GetFileNameWithoutExtension(today[i]); // gone from the folder: its file name, so it is found if it comes back
                sb.Append(line).Append("\r\n");
            }
            return sb.ToString();
        }

        static string SongCount(int n) { return n + (n == 1 ? " song" : " songs"); }

        void SaveTodayFile()
        {
            if (today.Count == 0) { SetStatus("Today's list is empty: nothing to save."); return; }
            // named after the coming Sunday, the day it is usually for
            var day = DateTime.Today;
            while (day.DayOfWeek != DayOfWeek.Sunday) day = day.AddDays(1);
            if (TestMode) { Console.WriteLine("  (would show the Save dialog)"); return; } // self-tests never show a dialog
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save Today's list", Filter = "Song list (*.txt)|*.txt", DefaultExt = ".txt", AddExtension = true, OverwritePrompt = true,
                FileName = "Songs " + DayText(day)
            };
            bool ok = false;
            try { ok = dlg.ShowDialog(this) == true; } catch (Exception ex) { Log.Write(ex); }
            if (ok) SaveTodayTo(dlg.FileName);
            RestoreFocus();
        }

        void SaveTodayTo(string path)
        {
            if (today.Count == 0) { SetStatus("Today's list is empty: nothing to save."); return; }
            try
            {
                File.WriteAllText(path, TodayText(), new UTF8Encoding(true)); // with a BOM: every Notepad reads it right
                SetStatus("Saved Today's list (" + SongCount(today.Count) + ") as " + System.IO.Path.GetFileName(path) + ".");
            }
            catch (Exception ex)
            {
                Log.Write(ex);
                ShowError("Could not save the list as " + System.IO.Path.GetFileName(path) + (ex is UnauthorizedAccessException ? ": no permission to write there. Pick another folder." : ": " + ex.Message));
            }
        }

        void CopyToday()
        {
            if (today.Count == 0) { SetStatus("Today's list is empty: nothing to copy."); return; }
            string text = TodayText();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Clipboard.SetText(text);
                    SetStatus("Copied Today's list (" + SongCount(today.Count) + "). Paste it into an e-mail or a message to the band.");
                    return;
                }
                catch (Exception ex) { if (attempt == 2) Log.Write(ex); System.Threading.Thread.Sleep(50); } // another program had the clipboard open
            }
            ShowError("Could not copy the list: another program is using the clipboard. Try again.");
        }

        void OpenTodayFile()
        {
            if (TestMode) { Console.WriteLine("  (would show the Open dialog)"); return; }
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Open a Today list", Filter = "Song list (*.txt)|*.txt|All files (*.*)|*.*", CheckFileExists = true };
            bool ok = false;
            try { ok = dlg.ShowDialog(this) == true; } catch (Exception ex) { Log.Write(ex); }
            if (ok) OpenTodayFrom(dlg.FileName);
            RestoreFocus();
        }

        void OpenTodayFrom(string path)
        {
            string name = System.IO.Path.GetFileName(path);
            byte[] bytes;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length > 1000000) { ShowError(name + " is too big to be a song list. Pick the .txt file with one song per line."); return; }
                    bytes = new byte[fs.Length];
                    int got = 0, n;
                    while (got < bytes.Length && (n = fs.Read(bytes, got, bytes.Length - got)) > 0) got += n;
                }
            }
            catch (Exception ex)
            {
                Log.Write(ex);
                ShowError("Can't open " + name + ": " + (ex is UnauthorizedAccessException ? "no permission to read it." : ex is FileNotFoundException ? "the file is gone." : "the file is busy or the drive is not reachable."));
                return;
            }
            UseTodayText(TodayListText.Decode(bytes), name);
        }

        void PasteToday()
        {
            string text = null;
            try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); }
            catch (Exception ex) { Log.Write(ex); }
            if (string.IsNullOrWhiteSpace(text)) { ShowError("Nothing to paste. Copy the list of songs first: one song number or name per line."); return; }
            UseTodayText(text, null);
        }

        /// <summary>Puts the songs from an opened or pasted list on the Today row (in place of the songs there, after asking).
        /// Lines that match no song stay on the row as amber "?" buttons and are listed at the bottom.</summary>
        bool UseTodayText(string text, string fileName)
        {
            string from = fileName ?? "the pasted list";
            int total;
            var lines = TodayListText.Match(library, text, TodayMax, out total);
            if (library.Count == 0) { ShowError("The songs folder is not ready yet, so the list can't be matched to songs. Try again in a moment."); return false; }
            if (lines.Count == 0) { ShowError((fileName ?? "The pasted text") + " has no songs in it."); return false; }
            if (lines.All(l => l.Song == null))
            {
                // a page of something else (an e-mail, a sermon): leave today's list alone
                ShowError("No song in " + from + " matches a song in the songs folder. Put one song number or name on each line.");
                return false;
            }
            int over = total - lines.Count;
            if (today.Count > 0 && !ConfirmReplace(lines.Count, from)) return false;

            today.Clear(); todayMark.Clear();
            foreach (var l in lines) { today.Add(l.Song != null ? l.Song.Path : Unmatched + l.Text.Replace('|', '/')); todayMark.Add(0); }
            todayPos = -1; todayLeftFrom = -1; todayUsed = ""; // a new plan: Ctrl+Right opens its first song
            SaveToday();
            UpdateToday();
            ShowNextUp();

            int found = lines.Count(l => l.Song != null);
            var missing = lines.Where(l => l.Song == null).ToList();
            var checks = lines.Where(l => l.Song != null && l.Check != null).ToList();
            string head = (fileName != null ? "Opened " + fileName + ": " : "Pasted: ") + (missing.Count == 0 ? SongCount(found) + " on Today's list." : found + " of " + lines.Count + " lines found.");
            if (missing.Count == 0 && checks.Count == 0 && over == 0) { SetStatus(head); return true; }
            var parts = new List<string> { head };
            if (missing.Count > 0) parts.Add("Not found (amber ? buttons): " + string.Join(", ", missing.Take(3).Select(l => "line " + l.Number + " \"" + Short(l.Text) + "\"")) + (missing.Count > 3 ? " and " + (missing.Count - 3) + " more" : "") + ".");
            if (checks.Count > 0) parts.Add("Check " + string.Join("; ", checks.Take(2).Select(l => "line " + l.Number + ": " + l.Check)) + (checks.Count > 2 ? "; and " + (checks.Count - 2) + " more" : "") + ".");
            if (over > 0) parts.Add("Only the first " + TodayMax + " lines were used.");
            ShowError(string.Join(" ", parts));
            // the whole story when the mouse rests on the bottom line
            status.ToolTip = string.Join("\n", new[] { head }.Concat(missing.Select(l => "Line " + l.Number + ", not found (" + l.Problem + "): " + l.Text))
                .Concat(checks.Select(l => "Line " + l.Number + ", check: " + l.Check)));
            return true;
        }

        static string Short(string s) { return s.Length > 30 ? s.Substring(0, 30) + "…" : s; }

        bool ConfirmReplace(int lines, string from)
        {
            string q = "Today's list has " + SongCount(today.Count) + ".\n\nReplace it with the " + lines + (lines == 1 ? " line" : " lines") + " from " + from + "?";
            if (TestMode) { Console.WriteLine("  (asks: " + q.Replace("\n\n", " ") + " -> OK)"); return true; }
            var r = MessageBox.Show(this, q, "Phos", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            return r == MessageBoxResult.OK;
        }

        // ------------------------------------------------------------ drag a Today button to a new place
        //  Only once the mouse has moved well away while held down: a click (even a slightly shaky one) still opens the song.

        int todayDragFrom = -1;
        Point todayDragStart;
        bool todayDragging, todayDragDone;
        DateTime todayDragEnded = DateTime.MinValue;
        Border todayDragMarker;
        const double TodayDragDistance = 12; // pixels; Windows' own threshold (4) is too easy to hit with a shaky hand during a service

        void TodayDragPress(int index, Point p)
        {
            todayDragFrom = index; todayDragStart = p; todayDragging = false; todayDragDone = false;
        }

        void TodayDragMove(Point p)
        {
            if (todayDragFrom < 0) return;
            if (!todayDragging)
            {
                if (Math.Abs(p.X - todayDragStart.X) < TodayDragDistance && Math.Abs(p.Y - todayDragStart.Y) < TodayDragDistance) return;
                if (today.Count < 2) { todayDragFrom = -1; return; }
                todayDragging = true;
                todayBar.CaptureMouse(); // the button lets go of the mouse, so letting go of it later is not a click
                var chip = TodayChip(todayDragFrom);
                if (chip != null) chip.Opacity = 0.5;
            }
            ShowDropMarker(TodayDropInside(p) ? TodaySlotAt(p) : -1);
        }

        /// <summary>Let go well outside the Today row (over the song list, say): nothing moves.</summary>
        bool TodayDropInside(Point p)
        {
            const double slack = 24;
            return p.X >= -slack && p.Y >= -slack && p.X <= todayBar.ActualWidth + slack && p.Y <= todayBar.ActualHeight + slack;
        }

        /// <summary>Returns true when a drag was finished (the button is not "clicked").</summary>
        bool TodayDragEnd(Point p)
        {
            if (!todayDragging) { todayDragFrom = -1; return false; }
            int from = todayDragFrom, slot = TodayDropInside(p) ? TodaySlotAt(p) : from;
            TodayDragStop();
            int to = slot > from ? slot - 1 : slot;
            if (to != from) MoveToday(from, to);
            return true;
        }

        void TodayDragCancel() { if (todayDragging) { TodayDragStop(); UpdateToday(); } }

        void TodayDragStop()
        {
            todayDragging = false; todayDragFrom = -1; todayDragDone = true; todayDragEnded = Clock.Now;
            if (todayDragMarker != null) todayBar.Children.Remove(todayDragMarker);
            foreach (var b in todayBar.Children.OfType<Button>()) b.Opacity = 1;
            if (todayBar.IsMouseCaptured) todayBar.ReleaseMouseCapture();
        }

        /// <summary>A click that ends a drag is not a click.</summary>
        bool TodayClickEaten()
        {
            bool eaten = todayDragDone && (Clock.Now - todayDragEnded).TotalMilliseconds < 500;
            todayDragDone = false;
            return eaten;
        }

        Button TodayChip(int i) { return todayBar.Children.OfType<Button>().FirstOrDefault(b => b.Tag is int && (int)b.Tag == i); }

        /// <summary>Where a button dropped at this point would go: 0 = before the first, today.Count = after the last.</summary>
        int TodaySlotAt(Point p)
        {
            for (int i = 0; i < today.Count; i++)
            {
                var chip = TodayChip(i);
                if (chip == null || chip.ActualWidth <= 0) continue;
                var tl = chip.TranslatePoint(new Point(0, 0), todayBar);
                if (p.Y < tl.Y) return i; // on an earlier row, past its last button
                if (p.Y < tl.Y + chip.ActualHeight + 6 && p.X < tl.X + chip.ActualWidth / 2) return i;
            }
            return today.Count;
        }

        void ShowDropMarker(int slot)
        {
            if (todayDragMarker == null)
                todayDragMarker = new Border { Width = 2, Background = FocusRing, IsHitTestVisible = false, Margin = new Thickness(-4, 0, 2, 6) }; // takes no room: the buttons do not move
            todayBar.Children.Remove(todayDragMarker);
            if (slot == todayDragFrom || slot == todayDragFrom + 1) return; // dropped there, nothing would change
            var at = TodayChip(Math.Min(slot, today.Count - 1));
            if (at == null) return;
            todayDragMarker.Height = at.ActualHeight > 0 ? at.ActualHeight : 28;
            int idx = todayBar.Children.IndexOf(at) + (slot >= today.Count ? 1 : 0);
            todayBar.Children.Insert(idx, todayDragMarker);
        }

        // ------------------------------------------------------------ test hooks (--shot steps)
        //  {ListOpen:name} {ListPaste:name} read <PHOS_TEST_LISTS>\name.txt; {ListSave:name} writes it; {ListCopy} prints the text;
        //  {ListMarks} prints sung marks; {Status} prints the bottom line; {TodayClick:i} {TodayEarlier:i} {TodayLater:i} {TodayRemove:i};
        //  {TodayDrag:i:j} drags button i onto button j ({TodayDragHold:i:j} does not let go); {TodayNudge:i} presses button i, moves 5 px, lets go (a click).

        bool TestTodayStep(string name)
        {
            var parts = name.Split(':');
            string dir = Environment.GetEnvironmentVariable("PHOS_TEST_LISTS") ?? ".";
            Func<int, int> arg = k => int.Parse(parts[k]);
            switch (parts[0])
            {
                case "ListOpen": OpenTodayFrom(System.IO.Path.Combine(dir, parts[1] + ".txt")); break;
                case "ListPaste": UseTodayText(TodayListText.Decode(File.ReadAllBytes(System.IO.Path.Combine(dir, parts[1] + ".txt"))), null); break;
                case "ListSave": SaveTodayTo(System.IO.Path.Combine(dir, parts[1] + ".txt")); break;
                case "ListCopy": Console.Write("  list:\n" + string.Join("", TodayText().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries).Select(l => "    " + l + "\n"))); break;
                case "ListMarks": Console.WriteLine("  marks: " + string.Join(",", todayMark) + " leftFrom=" + todayLeftFrom + " used=" + todayUsed); break;
                case "TodayClick": { lastLoad = DateTime.MinValue; var c = TodayChip(arg(1)); if (c != null) c.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); } break; // (a person pauses before the next click)
                case "Status": Console.WriteLine("  status: " + status.Text); break;
                case "MenuShot":
                {
                    UpdateLayout();
                    var m = parts[1] == "list" ? ShowListMenu(todayMoreLink) : ShowChipMenu(TodayChip(arg(1)), arg(1));
                    Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                    m.UpdateLayout();
                    int w = (int)Math.Ceiling(m.ActualWidth), h = (int)Math.Ceiling(m.ActualHeight);
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(Math.Max(1, w), Math.Max(1, h), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    rtb.Render(m);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                    using (var fs = File.Create(System.IO.Path.Combine(dir, "menu-" + parts[1] + ".png"))) enc.Save(fs);
                    m.IsOpen = false;
                }
                break;
                case "TodayEarlier": MoveToday(arg(1), arg(1) - 1); break;
                case "TodayLater": MoveToday(arg(1), arg(1) + 1); break;
                case "TodayRemove": RemoveToday(arg(1)); break;
                case "TodayDrag":
                case "TodayDragHold": // still held down: the screenshot shows where it would go
                case "TodayNudge":
                {
                    UpdateLayout();
                    var c = TodayChip(arg(1));
                    if (c == null) throw new ArgumentException("no Today button " + parts[1]);
                    var p0 = c.TranslatePoint(new Point(c.ActualWidth / 2, c.ActualHeight / 2), todayBar);
                    Point p1;
                    if (parts[0] == "TodayNudge") p1 = new Point(p0.X + 5, p0.Y + 3);
                    else if (parts[2] == "out") p1 = new Point(p0.X, todayBar.ActualHeight + 200); // let go over the song list
                    else
                    {
                        int j = int.Parse(parts[2]);
                        var t = TodayChip(j);
                        if (t == null) throw new ArgumentException("no Today button " + j);
                        // the far half of the target: the dragged button lands in its place
                        p1 = t.TranslatePoint(new Point(j > arg(1) ? t.ActualWidth * 0.75 : t.ActualWidth * 0.25, t.ActualHeight / 2), todayBar);
                    }
                    TodayDragPress(arg(1), p0);
                    TodayDragMove(new Point((p0.X + p1.X) / 2, (p0.Y + p1.Y) / 2));
                    TodayDragMove(p1);
                    if (parts[0] == "TodayDragHold") break;
                    if (!TodayDragEnd(p1)) c.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); // not far enough: it was a click
                    else c.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); // a real mouse may still deliver a click: it must be eaten
                }
                break;
                default: return false;
            }
            if (parts[0].StartsWith("List") && parts[0] != "ListCopy" && parts[0] != "ListMarks") Console.WriteLine("  status: " + status.Text);
            return true;
        }
    }
}
