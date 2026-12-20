// Two quiet tools for the person who looks after the songs (not for the Sunday operator):
//  - Song use: which songs went on the projector, for the church's CCLI report. Kept in a small
//    tab-separated text file beside the settings, written on a background thread.
//  - Check songs folder: a read-only list of files a maintainer may want to fix.
// Both open from the small arrow next to "Songs folder" (bottom right), or a right-click on it.
using System;
using System.Xml.Linq;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Phos
{
    // ================================================================ song use: the record

    public class SongUseRecord
    {
        public DateTime When;
        public string Number = "", Title = "", File = "", Ccli = "";
        public string Day { get { return When.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); } }
    }

    /// <summary>One line of the report: a song and how often it was shown.</summary>
    public class SongUseRow
    {
        public string Title = "", Number = "", Ccli = "", File = "";
        public int Times;
        public DateTime Last;
    }

    public static class SongUse
    {
        public const string FileName = "Phos.song-use.txt";
        public static string FilePath;      // null: nothing is recorded (self-tests)
        public const int KeepYears = 2;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        const string Header = "# Phos song use. One line for each song shown on the projector, once a day. Tab-separated: date, time, number, title, file, CCLI song number. Lines older than two years are removed.";

        // "CCLI Song # 12345", "CCLI Song No. 12345", "CCLI # 12345". Not "CCLI License # 1234567": that is the church's licence.
        static readonly Regex CcliSong = new Regex(@"\bCCLI\s*(?:Song\s*(?:#|No\.?|Number)?|#|No\.|Number)\s*:?\s*#?\s*([0-9]{3,9})\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

        /// <summary>The CCLI song number written in a song's notes, or "".</summary>
        public static string ParseCcli(IEnumerable<string> notes)
        {
            if (notes == null) return "";
            foreach (var n in notes)
            {
                if (string.IsNullOrEmpty(n)) continue;
                try
                {
                    foreach (Match m in CcliSong.Matches(n))
                    {
                        string d = m.Groups[1].Value;
                        if (d.Trim('0').Length > 0) return d;
                    }
                }
                catch (RegexMatchTimeoutException) { }
            }
            return "";
        }

        static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim(); }

        public static string ToLine(SongUseRecord r)
        {
            return r.Day + "\t" + r.When.ToString("HH:mm", Inv) + "\t" + Clean(r.Number) + "\t" + Clean(r.Title) + "\t" + Clean(r.File) + "\t" + Clean(r.Ccli);
        }

        public static SongUseRecord ParseLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("#")) return null;
            var p = line.Split('\t');
            if (p.Length < 5) return null;
            DateTime d;
            if (!DateTime.TryParseExact(p[0].Trim() + " " + p[1].Trim(), "yyyy-MM-dd HH:mm", Inv, DateTimeStyles.None, out d)) return null;
            return new SongUseRecord { When = d, Number = p[2].Trim(), Title = p[3].Trim(), File = p[4].Trim(), Ccli = p.Length > 5 ? p[5].Trim() : "" };
        }

        static string ReadText(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var rd = new StreamReader(fs, Encoding.UTF8, true))
                return rd.ReadToEnd();
        }

        /// <summary>Writes one record now (the background thread calls this). False when that song is already
        /// in the file for that day. Lines older than two years are dropped while the file is open anyway.</summary>
        public static bool Append(string path, SongUseRecord r, DateTime now)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string text = File.Exists(path) ? ReadText(path) : null;
            var lines = text == null ? new List<string>() : text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            string day = r.Day, file = Clean(r.File);
            DateTime cutoff = now.Date.AddYears(-KeepYears);
            bool old = false;
            foreach (var l in lines)
            {
                var x = ParseLine(l);
                if (x == null) continue;
                if (x.Day == day && string.Equals(x.File, file, StringComparison.OrdinalIgnoreCase)) return false;
                if (x.When < cutoff) old = true;
            }
            if (text == null || old)
            {
                // a new file, or one with lines to drop: written whole to a spare file and swapped in
                var keep = new List<string> { Header };
                foreach (var l in lines)
                {
                    if (l.Trim().Length == 0 || l.TrimStart().StartsWith("#")) continue;
                    var x = ParseLine(l);
                    if (x != null && x.When < cutoff) continue;
                    keep.Add(l);
                }
                keep.Add(ToLine(r));
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, string.Join("\r\n", keep) + "\r\n", new UTF8Encoding(true));
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
                return true;
            }
            File.AppendAllText(path, (text.Length > 0 && !text.EndsWith("\n") ? "\r\n" : "") + ToLine(r) + "\r\n", Utf8);
            return true;
        }

        // ---- background writing: a slide change never waits for the disk

        static readonly BlockingCollection<KeyValuePair<string, SongUseRecord>> queue = new BlockingCollection<KeyValuePair<string, SongUseRecord>>();
        static Thread worker;
        static int pending;

        public static void Enqueue(SongUseRecord r)
        {
            string path = FilePath;
            if (path == null || r == null) return;
            lock (queue)
            {
                if (worker == null)
                {
                    worker = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Phos song use" };
                    worker.Start();
                }
            }
            Interlocked.Increment(ref pending);
            queue.Add(new KeyValuePair<string, SongUseRecord>(path, r));
        }

        static void Work()
        {
            foreach (var item in queue.GetConsumingEnumerable())
            {
                try
                {
                    for (int attempt = 0; ; attempt++)
                    {
                        try { Append(item.Key, item.Value, DateTime.Now); break; }
                        catch (IOException) { if (attempt >= 3) throw; Thread.Sleep(500); } // open in Excel for a moment, a virus scanner
                    }
                }
                catch (Exception ex) { Log.Write("The song-use list could not be written (" + item.Key + "): " + ex.Message); }
                finally { Interlocked.Decrement(ref pending); }
            }
        }

        /// <summary>Waits (a short time at most) for records still being written. Used when the program closes.</summary>
        public static void Flush(int ms)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (Thread.VolatileRead(ref pending) > 0 && sw.ElapsedMilliseconds < ms) Thread.Sleep(10);
        }

        // ---- the report

        public static List<SongUseRecord> Read(string path)
        {
            var list = new List<SongUseRecord>();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return list;
            foreach (var l in ReadText(path).Split('\n'))
            {
                var r = ParseLine(l.TrimEnd('\r'));
                if (r != null) list.Add(r);
            }
            return list;
        }

        /// <summary>Songs shown from one day to another (both included), most used first.</summary>
        public static List<SongUseRow> Summarize(IEnumerable<SongUseRecord> records, DateTime from, DateTime to)
        {
            var rows = new List<SongUseRow>();
            var inRange = records.Where(r => r.When.Date >= from.Date && r.When.Date <= to.Date);
            foreach (var g in inRange.GroupBy(r => r.File.Length > 0 ? r.File.ToLowerInvariant() : (r.Number + " " + r.Title).ToLowerInvariant()))
            {
                var latest = g.OrderBy(r => r.When).Last();
                var ccli = g.OrderByDescending(r => r.When).Select(r => r.Ccli).FirstOrDefault(c => c.Length > 0) ?? "";
                rows.Add(new SongUseRow
                {
                    Title = latest.Title, Number = latest.Number, File = latest.File, Ccli = ccli,
                    Times = g.Select(r => r.Day).Distinct().Count(), Last = latest.When
                });
            }
            return rows.OrderByDescending(r => r.Times).ThenByDescending(r => r.Last).ThenBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static string ToTsv(IEnumerable<SongUseRow> rows)
        {
            var sb = new StringBuilder("Title\tNumber\tCCLI song number\tTimes used\tLast used\r\n");
            foreach (var r in rows)
                sb.Append(Clean(r.Title)).Append('\t').Append(Clean(r.Number)).Append('\t').Append(r.Ccli).Append('\t')
                  .Append(r.Times.ToString(Inv)).Append('\t').Append(r.Last.ToString("yyyy-MM-dd", Inv)).Append("\r\n");
            return sb.ToString();
        }

        static string Csv(string s)
        {
            s = s ?? "";
            // a leading = + - @ would be read as a formula by a spreadsheet
            if (s.Length > 0 && "=+-@".IndexOf(s[0]) >= 0) s = "'" + s;
            return s.IndexOfAny(new[] { ',', '"', '\r', '\n', '\'' }) >= 0 || s != s.Trim() ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        public static string ToCsv(IEnumerable<SongUseRow> rows)
        {
            var sb = new StringBuilder("Title,Number,CCLI song number,Times used,Last used\r\n");
            foreach (var r in rows)
                sb.Append(Csv(r.Title)).Append(',').Append(Csv(r.Number)).Append(',').Append(Csv(r.Ccli)).Append(',')
                  .Append(r.Times.ToString(Inv)).Append(',').Append(r.Last.ToString("yyyy-MM-dd", Inv)).Append("\r\n");
            return sb.ToString();
        }
    }

    // ================================================================ song use: when does a song count

    /// <summary>Decides when a song counts as used. Rule: once per song per day, and only when the words were
    /// really on the screen: a slide other than the song's first (title) slide went on the projector, or the song
    /// was on the projector (not blanked) for 30 seconds in all. Opening a song to look at it, or showing only its
    /// title for a moment, does not count. The clock is passed in so the tests can move time.</summary>
    public class SongUseTracker
    {
        public const double SecondsToCount = 30;
        readonly Func<DateTime> clock;
        readonly Action<SongUseRecord> record;
        readonly HashSet<string> done = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // "day|file"
        string path, number, title, file, ccli;
        int first;
        DateTime? since;      // on the projector since then (null: not showing)
        DateTime day;         // the day shownSeconds belongs to
        double shownSeconds;

        public SongUseTracker(Func<DateTime> clock, Action<SongUseRecord> record) { this.clock = clock; this.record = record; }

        /// <summary>A song was opened. The same song again carries on where it was (a reload, or back to it).</summary>
        public void Open(string path, string number, string title, string file, string ccli, int firstSlide)
        {
            Tick();
            bool same = this.path != null && string.Equals(this.path, path, StringComparison.OrdinalIgnoreCase);
            this.path = path; this.number = number ?? ""; this.title = title ?? ""; this.file = string.IsNullOrEmpty(file) ? path : file; this.ccli = ccli ?? "";
            first = firstSlide;
            if (same) return;
            since = null; shownSeconds = 0;
        }

        /// <summary>What the projector shows changed: slide n of the open song, showing = not blanked and the output is on.</summary>
        public void Show(int slide, bool showing)
        {
            if (path == null) return;
            DateTime now = clock();
            Accumulate(now);
            since = showing && slide > 0 ? (DateTime?)now : null;
            if (showing && slide > 0 && slide != first) Count(now);
            if (shownSeconds >= SecondsToCount) Count(now);
        }

        /// <summary>Called every few seconds, so a song left on its title slide still counts after 30 seconds.</summary>
        public void Tick()
        {
            if (path == null) return;
            DateTime now = clock();
            Accumulate(now);
            if (shownSeconds >= SecondsToCount) Count(now);
        }

        void Accumulate(DateTime now)
        {
            if (now.Date != day) { day = now.Date; shownSeconds = 0; } // a new day starts from nothing
            if (since == null) return;
            double s = (now - since.Value).TotalSeconds;
            if (s > 0 && s < 6 * 3600) shownSeconds += s; // (a clock change or a sleeping PC must not count hours)
            since = now;
        }

        void Count(DateTime now)
        {
            if (!done.Add(now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "|" + file)) return;
            record(new SongUseRecord { When = now, Number = number, Title = title, File = file, Ccli = ccli });
        }
    }

    // ================================================================ check songs folder: the checks

    public class CheckItem { public string Path = "", Name = "", Detail = ""; }

    public class CheckGroup
    {
        public string Key = "", Title = "", Advice = "";
        public List<CheckItem> Items = new List<CheckItem>();
    }

    public static class SongsCheck
    {
        public const int LongPath = 240; // Windows refuses many things past 260
        static readonly Regex NotPartLine = new Regex(@"^\s*(?:ccli|copyright|©|\(c\)|key|tempo|bpm|capo|author|words|music|written|arr\.?|arranged|used by permission|all rights|public domain|time signature|www\.|https?:)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex DigitRun = new Regex(@"(?<![0-9])[0-9]{1,4}(?![0-9])");

        static string Bare(string n) { var t = (n ?? "").TrimStart('0'); return t.Length == 0 && (n ?? "").Length > 0 ? "0" : t; }

        static string NameOf(string path)
        {
            int cut = path.LastIndexOfAny(new[] { '\\', '/' });
            return cut >= 0 ? path.Substring(cut + 1) : path;
        }

        static string InFolder(SongEntry e) { return e.Folder.Length == 0 ? "the songs folder" : e.Folder; }

        static bool IsOle(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var b = new byte[4];
                    return fs.Read(b, 0, 4) == 4 && b[0] == 0xD0 && b[1] == 0xCF && b[2] == 0x11 && b[3] == 0xE0;
                }
            }
            catch { return false; }
        }

        /// <summary>Looks at every song in the list (read-only). progress(done, total) is called from this thread.
        /// stop() true ends it early. Groups with nothing in them are left out.</summary>
        public static List<CheckGroup> Run(IList<SongEntry> songs, Action<int, int> progress, Func<bool> stop, XElement catalog=null)
        {
            var number = G("number", "Same song number", "Typing the number opens the first one. Rename the one that is wrong, or move a spare copy to a folder called Old.");
            var title = G("title", "Same name, different number", "Check that these are meant to be different songs.");
            var ppt = G("ppt", "Old .ppt files", "Phos can't show these. Open each in PowerPoint and choose Save As, PowerPoint Presentation (.pptx).");
            var open = G("open", "Files that will not open", "Open each in PowerPoint. If it asks for a password, remove it (File, Info, Protect Presentation). Then save it as .pptx.");
            var noNotes = G("nonotes", "No verse notes", "These songs have no verse buttons. In PowerPoint, add notes such as \"Verse 1 - 2\" and \"Chorus - 3\".");
            var badNotes = G("badnotes", "Notes Phos could not read", "There are notes, but no verse buttons came from them. Write one part per line, such as \"Verse 1 - 2\".");
            var names = G("names", "Names not read as numbered", "Phos lists these without a number, so typing the number does not find them. Name them like \"123 - Song name.pptx\".");
            var fonts=G("fonts","Check fonts","These fonts are specified on slides and may be substituted. Compare the words with PowerPoint.");
            var missing=G("missing","Missing slide data","Replace these damaged song files before using them.");
            var maps=G("maps","Check saved verse maps","The slide count or saved ranges changed. Review the verse map in Song information.");
            var gaps=G("gaps","Check numbered verses","Check for missing or repeated verse numbers before using number and Tab. Some songs intentionally skip verses.");
            var cards=(catalog ?? new XElement("Catalog")).Elements("Song").Where(x=>x.Attribute("map")!=null)
                .ToLookup(x=>(string)x.Attribute("file") ?? "",StringComparer.OrdinalIgnoreCase);
            var installed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { foreach(var f in Fonts.SystemFontFamilies) installed.Add(f.Source); } catch { }
            var longPath = G("long", "Very long paths", "Windows can refuse paths this long. Use a shorter folder or file name.");

            songs = songs ?? new List<SongEntry>();
            // --- names and numbers (no files opened)
            foreach (var g in songs.Where(e => e.Number.Length > 0).GroupBy(e => Bare(e.Number).ToLowerInvariant()).Where(g => g.Count() > 1).OrderBy(g => g.First().Number.Length).ThenBy(g => g.Key, StringComparer.Ordinal))
                foreach (var e in g)
                    number.Items.Add(new CheckItem { Path = e.Path, Name = NameOf(e.Path), Detail = e.ShownNumber + ", in " + InFolder(e) });
            var byTitle = songs.GroupBy(e => Library.Normalize(CleanTitle(e.Title)).Trim()).Where(g => g.Key.Length > 0 && g.Select(e => Bare(e.Number).ToLowerInvariant()).Distinct().Count() > 1);
            foreach (var g in byTitle.OrderBy(g => g.Key, StringComparer.Ordinal))
                foreach (var e in g)
                    title.Items.Add(new CheckItem { Path = e.Path, Name = NameOf(e.Path), Detail = (e.Number.Length > 0 ? e.ShownNumber : "no number") + ", in " + InFolder(e) });
            foreach (var e in songs)
            {
                if (e.Path.Length >= LongPath) longPath.Items.Add(new CheckItem { Path = e.Path, Name = NameOf(e.Path), Detail = e.Path.Length + " characters, in " + InFolder(e) });
                if (e.Number.Length == 0)
                {
                    string bare = NameOf(e.Path);
                    int dot = bare.LastIndexOf('.'); if (dot > 0) bare = bare.Substring(0, dot);
                    // a number somewhere in the name ("Name (245)", "H245 - Name"), but not a year ("Easter 2024")
                    if (DigitRun.Matches(bare).Cast<Match>().Any(m => !(m.Length == 4 && (m.Value.StartsWith("19") || m.Value.StartsWith("20")))))
                        names.Items.Add(new CheckItem { Path = e.Path, Name = NameOf(e.Path), Detail = "in " + InFolder(e) });
                }
            }

            // --- open each file, the way Phos does when the song is picked
            int total = songs.Count, n = 0;
            foreach (var e in songs)
            {
                if (stop != null && stop()) break;
                n++;
                if (progress != null) progress(n, total);
                string where = "in " + InFolder(e);
                if (Library.IsOldPpt(e.Path)) { ppt.Items.Add(new CheckItem { Path = e.Path, Name = NameOf(e.Path), Detail = where }); continue; }
                if (IsOle(e.Path)) { open.Items.Add(new CheckItem { Path = e.Path, Name = NameOf(e.Path), Detail = "Has a password, or is an old .ppt inside. " + Cap(where) }); continue; }
                Presentation p;
                try { p = new Presentation(e.Path); }
                catch (FileNotFoundException) { continue; }       // removed while the check ran
                catch (DirectoryNotFoundException) { continue; }
                catch (Exception ex)
                {
                    string why = ex is UnauthorizedAccessException ? "No permission to read it."
                        : ex is InvalidDataException || ex is System.Xml.XmlException ? "Damaged."
                        : ex is IOException ? "Busy or not reachable. Check again later."
                        : "Phos could not read it.";
                    open.Items.Add(new CheckItem { Path = e.Path, Name = NameOf(e.Path), Detail = why + " " + Cap(where) });
                    continue;
                }
                if (p.Slides.Count == 0) { open.Items.Add(new CheckItem { Path = e.Path, Name = NameOf(e.Path), Detail = "No slides. " + Cap(where) }); continue; }
                if(p.Slides.Any(s=>s.Part==null))
                    missing.Items.Add(new CheckItem { Path=e.Path,Name=NameOf(e.Path),Detail="Check slides "+string.Join(", ",p.Slides.Where(s=>s.Part==null).Select(s=>s.Number)) });
                if(installed.Count>0)
                {
                    var absent=p.DeclaredFonts().Where(name=>!installed.Contains(name)).ToList();
                    if(absent.Count>0) fonts.Items.Add(new CheckItem { Path=e.Path,Name=NameOf(e.Path),Detail=string.Join(", ",absent) });
                }
                var card=cards[e.Tip ?? ""].FirstOrDefault();
                if(card!=null)
                {
                    try
                    {
                        if((string)card.Attribute("count")!=p.Slides.Count.ToString()) throw new FormatException();
                        var parts=OperatorWindow.MapParts((string)card.Attribute("map"),p.Slides.Count);
                        if(parts.Count==0) throw new FormatException();
                        p.Sections=parts;
                    }
                    catch(FormatException) { maps.Items.Add(new CheckItem { Path=e.Path, Name=NameOf(e.Path), Detail=where }); }
                }
                if (p.Sections.Count > 0)
                {
                    var numbers=p.Sections.Select(OperatorWindow.VerseNumber).Where(k=>k>0).OrderBy(k=>k).ToList();
                    if(numbers.Where((v,index)=>v!=index+1).Any())
                        gaps.Items.Add(new CheckItem { Path=e.Path,Name=NameOf(e.Path),Detail="Verse markers "+string.Join(", ",numbers)+" · "+where });
                    continue;
                }
                // notes that are only the key, the CCLI or copyright lines are "no verse notes"
                string said = p.Slides.SelectMany(s => (s.Notes ?? "").Split('\n')).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !NotPartLine.IsMatch(l));
                if (said == null) noNotes.Items.Add(new CheckItem { Path = e.Path, Name = NameOf(e.Path), Detail = where });
                else badNotes.Items.Add(new CheckItem { Path = e.Path, Name = NameOf(e.Path), Detail = "Notes say \"" + (said.Length > 50 ? said.Substring(0, 50) + "…" : said) + "\", " + where });
            }
            return new[] { number, open, missing, maps, gaps, fonts, ppt, badNotes, noNotes, names, title, longPath }.Where(g => g.Items.Count > 0).ToList();
        }

        static string Cap(string s) { return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        /// <summary>The title without the " (old .ppt)" the song list adds.</summary>
        static string CleanTitle(string t) { t = t ?? ""; return t.EndsWith(" (old .ppt)") ? t.Substring(0, t.Length - 11) : t; }
        static CheckGroup G(string key, string title, string advice) { return new CheckGroup { Key = key, Title = title, Advice = advice }; }

        public static string ToText(string folder, List<CheckGroup> groups)
        {
            var sb = new StringBuilder("Songs folder check: " + folder + "\r\n");
            if (groups.Count == 0) sb.Append("No problems found.\r\n");
            foreach (var g in groups)
            {
                sb.Append("\r\n").Append(g.Title).Append(" (").Append(g.Items.Count).Append(")\r\n").Append(g.Advice).Append("\r\n");
                foreach (var i in g.Items) sb.Append("  ").Append(i.Name).Append("  -  ").Append(i.Detail).Append("\r\n");
            }
            return sb.ToString();
        }
    }

    // ================================================================ the windows

    public partial class OperatorWindow
    {
        // ---- song use: fed from the live slide

        SongUseTracker useTracker;
        DispatcherTimer useTimer;

        /// <summary>Called when a song is opened (before its first slide goes up).</summary>
        void NoteSongOpened(SongEntry e, Presentation p)
        {
            if(Settings.Practice || held!=null) return;
            try
            {
                if (useTracker == null)
                {
                    useTracker = new SongUseTracker(() => DateTime.Now, SongUse.Enqueue);
                    useTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
                    useTimer.Tick += (s, a) => { try { if (closed) useTimer.Stop(); else useTracker.Tick(); } catch (Exception ex) { Log.Write(ex); } };
                    useTimer.Start();
                }
                var firstShown = p.Slides.FirstOrDefault(x => !x.Hidden);
                useTracker.Open(e.Path, e.ShownNumber, e.Title, e.Tip, SongUse.ParseCcli(p.Slides.Select(x => x.Notes)), firstShown != null ? firstShown.Number : 1);
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        /// <summary>Called whenever the projector picture may have changed (slide, blank, output on or off).</summary>
        void NoteSongShown()
        {
            if (useTracker == null || held!=null) return;
            try { useTracker.Show(live, song != null && OnAir && !GuestLayer && cover == null); }
            catch (Exception ex) { Log.Write(ex); }
        }

        // ---- the menu next to "Songs folder"

        Button folderMenuBtn;
        SongUseWindow useWindow;
        SongsCheckWindow checkWindow;

        void AddFolderMenuButton(DockPanel bar)
        {
            folderMenuBtn = new Button();
            StyleLink(folderMenuBtn, new TextBlock { Text = GlyphDown, FontFamily = IconFont, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
            folderMenuBtn.Padding = new Thickness(7, 3, 7, 3);
            folderMenuBtn.ToolTip = "Check the songs folder, or see which songs were used";
            System.Windows.Automation.AutomationProperties.SetName(folderMenuBtn, "Songs folder tools");
            folderMenuBtn.Click += (s, e) => ShowFolderMenu();
            DockPanel.SetDock(folderMenuBtn, Dock.Right);
            bar.Children.Add(folderMenuBtn);
            folderBtn.MouseRightButtonUp += (s, e) => { ShowFolderMenu(); e.Handled = true; };
        }

        void ShowFolderMenu()
        {
            var menu = new ContextMenu { PlacementTarget = folderBtn, Placement = PlacementMode.Top, FontSize = 15 };
            var choose = new MenuItem { Header = "Choose songs folder…" };
            choose.Click += (s, e) => ChooseFolder();
            menu.Items.Add(choose);
            var check = new MenuItem { Header = "Check songs folder…", IsEnabled = library.Count > 0 };
            check.Click += (s, e) => OpenCheckWindow();
            menu.Items.Add(check);
            menu.Items.Add(MenuSeparator());
            var use = new MenuItem { Header = "Song use report (CCLI)…" };
            use.Click += (s, e) => OpenSongUseWindow();
            menu.Items.Add(use);
            menu.Closed += (s, e) => { if (useWindow == null && checkWindow == null) RestoreFocus(); };
            menu.IsOpen = true;
        }

        public void OpenSongUseWindow()
        {
            if (useWindow != null) { useWindow.Activate(); return; }
            useWindow = new SongUseWindow(this, SongUse.FilePath);
            useWindow.Closed += (s, e) => { useWindow = null; if (!closed) { Activate(); RestoreFocus(); } };
            useWindow.Show();
        }

        public void OpenCheckWindow()
        {
            if (checkWindow != null) { checkWindow.Activate(); return; }
            checkWindow = new SongsCheckWindow(this, settings.SongsFolder, library.ToList());
            checkWindow.Closed += (s, e) => { checkWindow = null; if (!closed) { Activate(); RestoreFocus(); } };
            checkWindow.Show();
        }

        static void ShowInExplorer(string path)
        {
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\""); }
            catch (Exception ex) { Log.Write(ex); }
        }

        // ---- shared look: the operator window's colours, sizes and buttons

        public class ToolWindow : Window
        {
            protected readonly Grid Root = new Grid();
            protected readonly TextBlock Note = new TextBlock();

            public ToolWindow(Window owner, string title, double w, double h)
            {
                LoadTheme();
                Title = title + " - Phos";
                Background = BgDark; Foreground = Fg; FontFamily = UiFont; FontSize = 14;
                UseLayoutRounding = true;
                ShowInTaskbar = false;
                MinWidth = 560; MinHeight = 360;
                Width = w; Height = h;
                if (owner != null && owner.IsVisible)
                {
                    Owner = owner;
                    WindowStartupLocation = WindowStartupLocation.CenterOwner;
                    // never bigger than the operator window, so it stays on that screen and off the projector
                    if (owner.ActualWidth > 0) Width = Math.Max(MinWidth, Math.Min(w, owner.ActualWidth - 40));
                    if (owner.ActualHeight > 0) Height = Math.Max(MinHeight, Math.Min(h, owner.ActualHeight - 40));
                }
                else WindowStartupLocation = WindowStartupLocation.CenterScreen;
                SourceInitialized += (s, e) => Native.TitleBar(this, darkMode);
                PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
                Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Root.RowDefinitions.Add(new RowDefinition());
                Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Content = Root;
                Note.Foreground = FgDim; Note.FontSize = 13; Note.VerticalAlignment = VerticalAlignment.Center;
                Note.TextTrimming = TextTrimming.CharacterEllipsis;
            }

            protected static Button Btn(string text, Action click)
            {
                var b = new Button();
                StyleButton(b, text);
                b.Focusable = true; b.IsTabStop = true; // here the keyboard may use them
                b.FocusVisualStyle = null;
                b.Click += (s, e) => click();
                return b;
            }

            protected static Button Link(string text, Action click)
            {
                var b = new Button();
                StyleLink(b, text);
                b.FontSize = 13;
                b.Click += (s, e) => click();
                return b;
            }

            protected UIElement Head(string heading, string line)
            {
                var p = new StackPanel { Margin = new Thickness(20, 16, 20, 10) };
                p.Children.Add(new TextBlock { Text = heading, FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Fg });
                p.Children.Add(new TextBlock { Text = line, FontSize = 13, Foreground = FgDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
                return p;
            }

            /// <summary>Bottom bar: a note on the left, buttons on the right, a divider above.</summary>
            protected void Foot(params Button[] buttons)
            {
                var dock = new DockPanel { Margin = new Thickness(20, 10, 20, 12) };
                var right = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (var b in buttons) right.Children.Add(b);
                DockPanel.SetDock(right, Dock.Right);
                dock.Children.Add(right);
                dock.Children.Add(Note);
                var bd = new Border { Child = dock, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0), Background = BgStatus };
                Grid.SetRow(bd, 2);
                Root.Children.Add(bd);
            }

            protected void SetBody(UIElement head, UIElement body)
            {
                Grid.SetRow(head, 0); Root.Children.Add(head);
                Grid.SetRow(body, 1); Root.Children.Add(body);
            }

            protected static TextBlock Cell(string text, Brush fg, int col, bool right)
            {
                var t = new TextBlock { Text = text, Foreground = fg, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) };
                if (right) t.TextAlignment = TextAlignment.Right;
                t.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
                Grid.SetColumn(t, col);
                return t;
            }

            protected static string ShortDate(DateTime d)
            {
                try { return d.ToString("d MMM yyyy", CultureInfo.CurrentCulture); } catch { return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
            }
        }

        // ---- song use report

        public class SongUseWindow : ToolWindow
        {
            readonly string path;
            readonly Button[] ranges = new Button[3];
            readonly StackPanel rowsPanel = new StackPanel();
            readonly TextBlock summary = new TextBlock();
            readonly ScrollViewer scroll = new ScrollViewer();
            List<SongUseRecord> all = new List<SongUseRecord>();
            List<SongUseRow> rows = new List<SongUseRow>();
            int range;
            bool readFailed;
            public Func<DateTime> Today = () => DateTime.Today; // (tests: a fixed day)

            static readonly double[] Cols = { -1, 72, 130, 70, 120 }; // title fills the rest

            public SongUseWindow(Window owner, string path) : base(owner, "Song use", 820, 620)
            {
                this.path = path;
                var head = new StackPanel();
                head.Children.Add(Head("Song use", "Songs shown on the projector, for your CCLI report. A song counts once a day, when its words were shown: a slide after the title slide, or 30 seconds on the screen."));
                // the date range: a small switch like 4:3 / 16:9
                var bar = new DockPanel { Margin = new Thickness(20, 0, 20, 12) };
                var sw = new StackPanel { Orientation = Orientation.Horizontal };
                string[] names = { "Last 3 months", "Last 6 months", "This year" };
                for (int i = 0; i < 3; i++)
                {
                    var b = new Button(); int k = i;
                    StyleButton(b, names[i]);
                    b.Margin = new Thickness(0); b.Height = 32; b.Padding = new Thickness(14, 5, 14, 5);
                    b.Click += (s, e) => { range = k; Fill(); };
                    ranges[i] = b; sw.Children.Add(b);
                }
                DockPanel.SetDock(sw, Dock.Left);
                bar.Children.Add(sw);
                summary.Foreground = FgDim; summary.FontSize = 13; summary.VerticalAlignment = VerticalAlignment.Center; summary.HorizontalAlignment = HorizontalAlignment.Right;
                summary.TextTrimming = TextTrimming.CharacterEllipsis; summary.Margin = new Thickness(12, 0, 0, 0);
                bar.Children.Add(summary);
                head.Children.Add(bar);

                var body = new DockPanel { Background = BgPanel };
                var hdr = RowGrid();
                hdr.Margin = new Thickness(20, 8, 20 + 11, 8); // (11: the scroll bar beside the rows)
                string[] caps = { "Song", "Number", "CCLI song number", "Times", "Last used" };
                for (int i = 0; i < caps.Length; i++) { var c = Cell(caps[i], FgDim, i, i == 3); c.FontSize = 13; c.FontWeight = FontWeights.SemiBold; hdr.Children.Add(c); }
                var hdrBorder = new Border { Child = hdr, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 1) };
                DockPanel.SetDock(hdrBorder, Dock.Top);
                body.Children.Add(hdrBorder);
                scroll.Content = rowsPanel; scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Visible; scroll.Focusable = false; // (always there, so the columns line up with the header)
                rowsPanel.Margin = new Thickness(0, 4, 0, 8);
                // the header keeps clear of the scroll bar beside the rows, whatever width Windows gives it
                scroll.ScrollChanged += (s, e) => { double sb = Math.Max(0, scroll.ActualWidth - scroll.ViewportWidth); if (Math.Abs(hdr.Margin.Right - 20 - sb) > 0.5) hdr.Margin = new Thickness(20, 8, 20 + sb, 8); };
                body.Children.Add(scroll);
                SetBody(head, body);

                Foot(Btn("Copy", Copy), Btn("Save as .csv…", SaveCsv), Btn("Close", Close));
                if (!string.IsNullOrEmpty(path))
                {
                    var show = Link("Show the list file", () => { if (File.Exists(path)) ShowInExplorer(path); else Note.Text = "There is no list file yet. It is made when the first song is shown."; });
                    show.HorizontalAlignment = HorizontalAlignment.Left;
                    show.Margin = new Thickness(-8, 0, 12, 0);
                    var foot = (DockPanel)((Border)Root.Children[Root.Children.Count - 1]).Child;
                    foot.Children.Insert(1, show); DockPanel.SetDock(show, Dock.Left);
                }
                Loaded += (s, e) => Load();
            }

            static Grid RowGrid()
            {
                var g = new Grid();
                foreach (var w in Cols) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
                return g;
            }

            void Load()
            {
                summary.Text = "Reading…";
                var p = path;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    List<SongUseRecord> list = null; bool failed = false;
                    try { list = SongUse.Read(p); } catch (Exception ex) { Log.Write(ex); failed = true; }
                    Dispatcher.BeginInvoke(new Action(() => { all = list ?? new List<SongUseRecord>(); readFailed = failed; Fill(); }));
                });
            }

            public DateTime From
            {
                get
                {
                    var t = Today();
                    return range == 0 ? t.AddMonths(-3).AddDays(1) : range == 1 ? t.AddMonths(-6).AddDays(1) : new DateTime(t.Year, 1, 1);
                }
            }

            /// <summary>Picks a date range (0 = last 3 months, 1 = last 6, 2 = this year). For the tests.</summary>
            public void SetRange(int r) { range = Math.Max(0, Math.Min(2, r)); Fill(); }

            void Fill()
            {
                for (int i = 0; i < 3; i++) ranges[i].Background = i == range ? Selected : BgItem;
                DateTime from = From, to = Today();
                rows = SongUse.Summarize(all, from, to);
                rowsPanel.Children.Clear();
                int uses = rows.Sum(r => r.Times);
                summary.Text = rows.Count == 0 ? ShortDate(from) + " to " + ShortDate(to)
                    : rows.Count + (rows.Count == 1 ? " song, " : " songs, ") + uses + (uses == 1 ? " time" : " times") + ", " + ShortDate(from) + " to " + ShortDate(to);
                if (rows.Count == 0)
                {
                    string why = readFailed ? "The list file could not be read. Details are in the log."
                        : all.Count == 0 ? "Nothing recorded yet. Phos starts this list the first time a song is shown on the projector."
                        : "No songs were shown in these dates.";
                    rowsPanel.Children.Add(new TextBlock { Text = why, Foreground = FgDim, FontSize = 14, Margin = new Thickness(20, 16, 20, 0), TextWrapping = TextWrapping.Wrap });
                    return;
                }
                foreach (var r in rows)
                {
                    var g = RowGrid();
                    g.Height = 32; g.Margin = new Thickness(20, 0, 20, 0);
                    var t = Cell(r.Title, Fg, 0, false); t.FontSize = 15; t.ToolTip = r.File;
                    g.Children.Add(t);
                    g.Children.Add(Cell(r.Number, FgDim, 1, false));
                    g.Children.Add(Cell(r.Ccli, FgDim, 2, false));
                    var n = Cell(r.Times.ToString(CultureInfo.CurrentCulture), Fg, 3, true); n.FontWeight = FontWeights.SemiBold;
                    g.Children.Add(n);
                    g.Children.Add(Cell(ShortDate(r.Last), FgDim, 4, false));
                    rowsPanel.Children.Add(g);
                }
            }

            void Copy()
            {
                if (rows.Count == 0) { Note.Text = "Nothing to copy for these dates."; return; }
                try { Clipboard.SetText(SongUse.ToTsv(rows)); Note.Text = "Copied " + rows.Count + (rows.Count == 1 ? " song" : " songs") + ". Paste into a spreadsheet."; }
                catch (Exception ex) { Log.Write(ex); Note.Text = "Could not copy. Try again."; }
            }

            void SaveCsv()
            {
                if (rows.Count == 0) { Note.Text = "Nothing to save for these dates."; return; }
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Save song use", Filter = "CSV file (*.csv)|*.csv", DefaultExt = ".csv", AddExtension = true,
                    FileName = "Song use " + From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " to " + Today().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv"
                };
                try
                {
                    if (dlg.ShowDialog(this) != true) return;
                    File.WriteAllText(dlg.FileName, SongUse.ToCsv(rows), new UTF8Encoding(true)); // (with a BOM, so Excel reads accents right)
                    Note.Text = "Saved " + System.IO.Path.GetFileName(dlg.FileName) + ".";
                }
                catch (Exception ex) { Log.Write(ex); Note.Text = "Could not save: " + ex.Message; }
            }

            /// <summary>For the tests: the rows as shown.</summary>
            public List<SongUseRow> Rows { get { return rows; } }
            public string SummaryText { get { return summary.Text; } }
        }

        // ---- check songs folder

        public class SongsCheckWindow : ToolWindow
        {
            readonly string folder;
            List<SongEntry> songs;
            bool readAgain;                 // "Check again": the folder is read again (files renamed or moved meanwhile)
            readonly StackPanel groupsPanel = new StackPanel();
            readonly TextBlock progress = new TextBlock();
            readonly Button copyBtn, againBtn;
            List<CheckGroup> groups;
            volatile bool stopping;
            int runToken;
            public event Action Finished;   // (for the tests)

            public SongsCheckWindow(Window owner, string folder, List<SongEntry> songs) : base(owner, "Check songs folder", 860, 640)
            {
                this.folder = folder ?? ""; this.songs = songs ?? new List<SongEntry>();
                var head = new StackPanel();
                head.Children.Add(Head("Check songs folder", "Files in " + ShortPath(folder) + " that you may want to fix. Nothing is changed here: fix them in File Explorer or PowerPoint, then check again."));
                progress.Foreground = Fg; progress.FontSize = 14; progress.Margin = new Thickness(20, 0, 20, 12);
                head.Children.Add(progress);
                var scroll = new ScrollViewer { Content = groupsPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Background = BgPanel };
                groupsPanel.Margin = new Thickness(0, 4, 0, 12);
                var body = new Border { Child = scroll, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0) };
                SetBody(head, body);
                copyBtn = Btn("Copy list", Copy); againBtn = Btn("Check again", Start);
                Foot(copyBtn, againBtn, Btn("Close", Close));
                Closed += (s, e) => stopping = true;
                Loaded += (s, e) => Start();
            }

            void Start()
            {
                stopping = false;
                int token = ++runToken;
                groupsPanel.Children.Clear();
                copyBtn.IsEnabled = againBtn.IsEnabled = false;
                copyBtn.Opacity = againBtn.Opacity = 0.5;
                Note.Text = "";
                progress.Text = readAgain ? "Reading the songs folder…" : "Checking " + songs.Count.ToString("N0", CultureInfo.CurrentCulture) + " songs…";
                var list = songs; bool again = readAgain; string dir = folder;
                var owner=Owner as OperatorWindow;
                var catalog=owner==null ? null : new XElement(owner.settings.Catalog);
                readAgain = true;
                var t = new Thread(() =>
                {
                    List<CheckGroup> result = null;
                    try { if (again && Directory.Exists(dir)) list = Library.Scan(dir); } catch (Exception ex) { Log.Write(ex); }
                    long lastShown = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        result = SongsCheck.Run(list, (n, total) =>
                        {
                            if (sw.ElapsedMilliseconds - lastShown < 150 && n < total) return;
                            lastShown = sw.ElapsedMilliseconds;
                            Dispatcher.BeginInvoke(new Action(() => { if (token == runToken && !stopping) progress.Text = "Checking " + n.ToString("N0", CultureInfo.CurrentCulture) + " of " + total.ToString("N0", CultureInfo.CurrentCulture) + " songs…"; }));
                        }, () => stopping || token != runToken,catalog);
                    }
                    catch (Exception ex) { Log.Write(ex); }
                    Dispatcher.BeginInvoke(new Action(() => { if (token == runToken && !stopping) { songs = list; ShowResult(result); } }));
                });
                t.IsBackground = true; t.Priority = ThreadPriority.BelowNormal; // the slides always come first
                t.Start();
            }

            void ShowResult(List<CheckGroup> result)
            {
                copyBtn.IsEnabled = againBtn.IsEnabled = true;
                copyBtn.Opacity = againBtn.Opacity = 1;
                if (result == null) { progress.Text = "The check stopped on a problem. Details are in the log."; progress.Foreground = Warn; return; }
                groups = result;
                string checkedText = songs.Count.ToString("N0", CultureInfo.CurrentCulture) + (songs.Count == 1 ? " song" : " songs") + " checked. ";
                progress.Foreground = Fg;
                progress.Text = result.Count == 0 ? checkedText + "No problems found."
                    : checkedText + result.Count + (result.Count == 1 ? " kind of problem" : " kinds of problems") + " found.";
                foreach (var g in result) groupsPanel.Children.Add(GroupView(g, g == result[0]));
                if (result.Count == 0)
                    groupsPanel.Children.Add(new TextBlock { Text = "Every song has a number of its own, opens, and has verse notes Phos can read.", Foreground = FgDim, Margin = new Thickness(20, 16, 20, 0), TextWrapping = TextWrapping.Wrap });
                var h = Finished; if (h != null) h();
            }

            UIElement GroupView(CheckGroup g, bool firstGroup)
            {
                var p = new StackPanel { Margin = new Thickness(0, firstGroup ? 8 : 4, 0, 6) };
                if (!firstGroup) p.Children.Add(new Border { Height = 1, Background = Line, Margin = new Thickness(20, 0, 20, 12) });
                var title = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Fg, Margin = new Thickness(20, 0, 20, 0) };
                title.Inlines.Add(new System.Windows.Documents.Run(g.Title));
                title.Inlines.Add(new System.Windows.Documents.Run("   " + g.Items.Count) { Foreground = FgDim, FontWeight = FontWeights.Normal });
                p.Children.Add(title);
                p.Children.Add(new TextBlock { Text = g.Advice, FontSize = 13, Foreground = FgDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20, 3, 20, 6) });
                const int Max = 200; // a folder with 900 songs without notes: the first 200, and the count
                foreach (var i in g.Items.Take(Max))
                {
                    var row = new Grid { Height = 30, Margin = new Thickness(20, 0, 12, 0) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var name = Cell(i.Name, Fg, 0, false); name.ToolTip = i.Path;
                    var det = Cell(i.Detail, FgDim, 1, false); det.FontSize = 13; det.ToolTip = i.Detail;
                    string path = i.Path;
                    var open = Link("Open folder", () => ShowInExplorer(path));
                    open.ToolTip = "Show this file in File Explorer";
                    Grid.SetColumn(open, 2);
                    row.Children.Add(name); row.Children.Add(det); row.Children.Add(open);
                    p.Children.Add(row);
                }
                if (g.Items.Count > Max)
                    p.Children.Add(new TextBlock { Text = "and " + (g.Items.Count - Max) + " more (Copy list has them all)", Foreground = FgDim, FontSize = 13, Margin = new Thickness(20, 4, 20, 0) });
                return p;
            }

            void Copy()
            {
                if (groups == null) return;
                try { Clipboard.SetText(SongsCheck.ToText(folder, groups)); Note.Text = "Copied. Paste it into an email or a document."; }
                catch (Exception ex) { Log.Write(ex); Note.Text = "Could not copy. Try again."; }
            }

            public List<CheckGroup> Groups { get { return groups; } }
            public string ProgressText { get { return progress.Text; } }
        }
    }
}
