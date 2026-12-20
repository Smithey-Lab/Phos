// Phos - the words of every song, so a song can be found by a line of it ("when peace like a river").
// Read in the background after the song list, text only (no pictures, nothing drawn), and kept in a
// small cache file so the next start is instant.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

namespace Phos
{
    public class LyricIndex
    {
        class Song
        {
            public string Stamp;     // size and last-write time: changed means read it again
            public string[] Slides;  // the words on each slide ("" for a hidden or unreadable slide), lines split by '\n'
            public string Joined;    // every slide's words normalised like the song list ("  when peace like  "), slides split by '\n'
            public int[] Starts;     // where each slide begins in Joined
        }

        readonly Dictionary<string, Song> songs = new Dictionary<string, Song>(StringComparer.OrdinalIgnoreCase);
        readonly object gate = new object(), saveGate = new object();
        int generation;
        volatile bool stopped, busy;
        bool cacheLoaded, everDone;

        /// <summary>The cache file, or null for none (the self-tests never write one).</summary>
        public string CachePath;
        /// <summary>True while songs are being read (the first time, or after files changed).</summary>
        public bool Busy { get { return busy; } }
        public int Count { get { lock (gate) return songs.Count; } }

        /// <summary>Next to the settings file; in the user's own Phos folder when it could not be saved there before.</summary>
        public static string DefaultCachePath()
        {
            string mine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Phos", "Phos.lyrics-cache.txt");
            try
            {
                string dir = Path.GetDirectoryName(Settings.Where);
                if (!string.IsNullOrEmpty(dir))
                {
                    string local = Path.Combine(dir, "Phos.lyrics-cache.txt");
                    if (File.Exists(local) || !File.Exists(mine)) return local;
                }
            }
            catch { }
            return mine;
        }

        // ------------------------------------------------------------------ reading the songs

        /// <summary>Reads the words of these songs: only new or changed files are opened. In the background unless
        /// wait is true (tests). done runs on the reading thread when a full pass has finished.</summary>
        public void Refresh(IList<string> paths, bool wait, Action done)
        {
            int gen = Interlocked.Increment(ref generation);
            var work = paths.ToList();
            stopped = false;
            if (wait) { Run(work, gen, done); return; }
            var t = new Thread(() => Run(work, gen, done)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Phos song words" };
            busy = true;
            t.Start();
        }

        /// <summary>The program is closing: stop reading (what was read so far is already saved).</summary>
        public void Stop() { stopped = true; Interlocked.Increment(ref generation); }

        void Run(List<string> paths, int gen, Action done)
        {
            try
            {
                busy = true;
                if (!cacheLoaded) { cacheLoaded = true; LoadCache(); }
                var keep = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
                int changed = 0;
                lock (gate)
                {
                    foreach (var gone in songs.Keys.Where(k => !keep.Contains(k)).ToList()) { songs.Remove(gone); changed++; }
                }
                foreach (var path in paths)
                {
                    if (stopped || gen != generation) return;
                    string stamp = Stamp(path);
                    if (stamp == null) continue; // gone since the list was read
                    Song old;
                    lock (gate) songs.TryGetValue(path, out old);
                    if (old != null && old.Stamp == stamp) continue;
                    string[] slides;
                    try { slides = Library.IsOldPpt(path) ? new string[0] : ReadSlides(path); }
                    catch (IOException) { continue; }                 // busy or not reachable: try again next time
                    catch (UnauthorizedAccessException) { continue; }
                    catch (Exception) { slides = new string[0]; }    // damaged, or a password: nothing to search
                    var s = Make(stamp, slides);
                    lock (gate) songs[path] = s;
                    if (++changed % 200 == 0) Save();
                }
                if (stopped || gen != generation) return;
                if (changed > 0) Save();
                busy = false;
                // (the list is searched again only when something new can be found: not every two minutes)
                if (done != null && (changed > 0 || !everDone)) { everDone = true; done(); }
            }
            catch (Exception ex) { Log.Write(ex); }
            finally { if (gen == generation) busy = false; }
        }

        static string Stamp(string path)
        {
            try { var fi = new FileInfo(path); return fi.Exists ? fi.Length + "/" + fi.LastWriteTimeUtc.Ticks : null; }
            catch { return null; }
        }

        static Song Make(string stamp, string[] slides)
        {
            var s = new Song { Stamp = stamp, Slides = slides, Starts = new int[slides.Length] };
            var sb = new StringBuilder();
            for (int i = 0; i < slides.Length; i++)
            {
                if (i > 0) sb.Append('\n');
                s.Starts[i] = sb.Length;
                sb.Append(Library.Normalize(slides[i]));
            }
            s.Joined = sb.ToString();
            return s;
        }

        const string A = "http://schemas.openxmlformats.org/drawingml/2006/main", AStrict = "http://purl.oclc.org/ooxml/drawingml/main";

        /// <summary>The words on each slide, in show order, without drawing anything. A hidden slide gives "".</summary>
        public static string[] ReadSlides(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                var parts = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in zip.Entries) parts[e.FullName.Replace('\\', '/').TrimStart('/')] = e;
                string pres = null;
                foreach (var r in Rels(parts, "")) if (r[1].EndsWith("/officeDocument")) { pres = r[2]; break; }
                if (pres == null || !parts.ContainsKey(pres)) pres = "ppt/presentation.xml";
                if (!parts.ContainsKey(pres)) throw new InvalidDataException("not a presentation");
                var targets = new Dictionary<string, string>();
                foreach (var r in Rels(parts, pres)) targets[r[0]] = r[2];
                var ids = new List<string>();
                using (var x = XmlReader.Create(parts[pres].Open(), XmlSettings()))
                    while (x.Read())
                        if (x.NodeType == XmlNodeType.Element && x.LocalName == "sldId")
                        {
                            string id = null;
                            for (bool ok = x.MoveToFirstAttribute(); ok; ok = x.MoveToNextAttribute())
                                if (x.LocalName == "id" && x.NamespaceURI.Length > 0) id = x.Value; // r:id, not the plain number id
                            x.MoveToElement();
                            ids.Add(id ?? "");
                        }
                var list = new List<string>();
                foreach (var id in ids)
                {
                    string part;
                    ZipArchiveEntry entry;
                    // a missing or damaged slide still takes its number, as it does when the song is opened
                    if (!targets.TryGetValue(id, out part) || part == null || !parts.TryGetValue(part, out entry)) { list.Add(""); continue; }
                    try { list.Add(SlideText(entry)); }
                    catch (XmlException) { list.Add(""); }
                }
                return list.ToArray();
            }
        }

        static XmlReaderSettings XmlSettings()
        {
            return new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, CloseInput = true };
        }

        static string SlideText(ZipArchiveEntry entry)
        {
            var sb = new StringBuilder();
            using (var x = XmlReader.Create(entry.Open(), XmlSettings()))
            {
                bool first = true;
                while (!x.EOF)
                {
                    if (x.NodeType == XmlNodeType.Element)
                    {
                        if (first)
                        {
                            first = false;
                            if (x.GetAttribute("show") == "0") return ""; // hidden: never shown, so never found
                        }
                        bool a = x.NamespaceURI == A || x.NamespaceURI == AStrict;
                        if (a && x.LocalName == "t") { sb.Append(x.ReadElementContentAsString()); continue; }
                        if (a && (x.LocalName == "br" || (x.LocalName == "p" && x.IsEmptyElement))) sb.Append('\n');
                    }
                    else if (x.NodeType == XmlNodeType.EndElement && x.LocalName == "p" && (x.NamespaceURI == A || x.NamespaceURI == AStrict)) sb.Append('\n');
                    x.Read();
                }
            }
            // one line per line of the slide, spaces tidied, no empty lines
            var lines = sb.ToString().Replace("_x000B_", "\n").Replace('\t', ' ').Replace('\r', '\n').Replace('\v', '\n').Split('\n')
                .Select(l => string.Join(" ", l.Split(new[] { ' ', '\u00A0' }, StringSplitOptions.RemoveEmptyEntries)))
                .Where(l => l.Length > 0);
            return string.Join("\n", lines);
        }

        /// <summary>Relationships of a part: [Id, Type, resolved target].</summary>
        static List<string[]> Rels(Dictionary<string, ZipArchiveEntry> parts, string part)
        {
            var list = new List<string[]>();
            int slash = part.LastIndexOf('/');
            string relPart = (slash >= 0 ? part.Substring(0, slash + 1) : "") + "_rels/" + part.Substring(slash + 1) + ".rels";
            ZipArchiveEntry e;
            if (!parts.TryGetValue(relPart, out e)) return list;
            using (var x = XmlReader.Create(e.Open(), XmlSettings()))
                while (x.Read())
                    if (x.NodeType == XmlNodeType.Element && x.LocalName == "Relationship")
                    {
                        if (x.GetAttribute("TargetMode") == "External") continue;
                        list.Add(new[] { x.GetAttribute("Id") ?? "", x.GetAttribute("Type") ?? "", Resolve(part, x.GetAttribute("Target") ?? "") });
                    }
            return list;
        }

        static string Resolve(string basePart, string target)
        {
            try { target = Uri.UnescapeDataString(target.Replace('\\', '/')); } catch { }
            if (target.StartsWith("/")) return target.Substring(1);
            var stack = new List<string>();
            int slash = basePart.LastIndexOf('/');
            if (slash > 0) stack.AddRange(basePart.Substring(0, slash).Split('/'));
            foreach (var seg in target.Split('/'))
            {
                if (seg == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); }
                else if (seg != "." && seg != "") stack.Add(seg);
            }
            return string.Join("/", stack);
        }

        // ------------------------------------------------------------------ cache file

        const string CacheHeader = "Phos song words 1";

        void LoadCache()
        {
            if (CachePath == null) return;
            try
            {
                if (!File.Exists(CachePath)) return;
                var loaded = new Dictionary<string, Song>(StringComparer.OrdinalIgnoreCase);
                using (var fs = new FileStream(CachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var rd = new StreamReader(fs, Encoding.UTF8, true))
                {
                    if (rd.ReadLine() != CacheHeader) return; // another version: start again
                    string head;
                    while ((head = rd.ReadLine()) != null)
                    {
                        var f = head.Split('\t');
                        int n;
                        if (f.Length != 3 || !int.TryParse(f[2], out n) || n < 0 || n > 100000) break; // damaged from here on
                        var slides = new string[n];
                        for (int i = 0; i < n; i++)
                        {
                            string l = rd.ReadLine();
                            if (l == null) return;
                            slides[i] = l.Replace('\t', '\n');
                        }
                        loaded[f[0]] = Make(f[1], slides);
                    }
                }
                lock (gate) foreach (var kv in loaded) if (!songs.ContainsKey(kv.Key)) songs[kv.Key] = kv.Value;
            }
            catch (Exception ex) { Log.Write("The song words cache could not be read: " + ex.Message); }
        }

        void Save()
        {
            if (CachePath == null) return;
            lock (saveGate)
            {
                var sb = new StringBuilder(CacheHeader + "\r\n");
                lock (gate)
                    foreach (var kv in songs)
                    {
                        sb.Append(kv.Key).Append('\t').Append(kv.Value.Stamp).Append('\t').Append(kv.Value.Slides.Length).Append("\r\n");
                        foreach (var s in kv.Value.Slides) sb.Append(s.Replace('\n', '\t')).Append("\r\n");
                    }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(CachePath));
                    // written to a spare file first and swapped in, so a power cut never leaves half a file
                    string tmp = CachePath + ".tmp";
                    File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                    try { if (File.Exists(CachePath)) File.Replace(tmp, CachePath, null); else File.Move(tmp, CachePath); }
                    catch { File.Copy(tmp, CachePath, true); File.Delete(tmp); }
                }
                catch (Exception ex)
                {
                    // the program's folder is read-only (Program Files): keep it with the user's own files instead
                    string mine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Phos", "Phos.lyrics-cache.txt");
                    if (!string.Equals(CachePath, mine, StringComparison.OrdinalIgnoreCase)) { CachePath = mine; Save(); }
                    else Log.Write("The song words cache could not be saved: " + ex.Message);
                }
            }
        }

        // ------------------------------------------------------------------ finding

        /// <summary>Only searches that look like a line of a song: two words or more, or one long word.
        /// (One short word would match half the library.) A number is always a song number.</summary>
        public static bool Worth(string query)
        {
            query = Library.CleanQuery(query);
            if (System.Text.RegularExpressions.Regex.IsMatch(query, @"^[0-9]+[A-Za-z]?$")) return false;
            string nq = Library.Normalize(query).Trim();
            if (nq.Length == 0) return false;
            return nq.IndexOf(' ') > 0 || nq.Length >= 6;
        }

        /// <summary>What the song list shows for a search: matches by number or name first, exactly as Library.Find gives
        /// them, then the songs that have the typed words in them (byWords of them, marked IsLyric). When nothing matches
        /// by name and Library.Find offers near misses (approx), the songs with the words come first and the near misses
        /// after; a near miss that has the words in it counts as found by its words.</summary>
        public List<SongEntry> Search(List<SongEntry> library, string q, out bool approx, out int byWords)
        {
            var found = Library.Find(library, q, out approx);
            byWords = 0;
            if (!Worth(q)) return found;
            var words = Find(library, q, approx ? null : new HashSet<string>(found.Select(f => f.Path), StringComparer.OrdinalIgnoreCase));
            if (words.Count == 0) return found;
            byWords = words.Count;
            if (!approx) return found.Concat(words).ToList();
            // Nothing by name, only near misses ("the day is" gives every title with two of those words): the songs
            // that really have the words come first, the near misses after them.
            var have = new HashSet<string>(words.Select(w => w.Path), StringComparer.OrdinalIgnoreCase);
            var rest = found.Where(f => !have.Contains(f.Path)).ToList();
            approx = rest.Count > 0; // "silent night holy night": the one near miss has the words, so it is a real match
            return words.Concat(rest).ToList();
        }

        /// <summary>Songs (other than those in skip) with the typed words, in that order, on one slide. The last word
        /// may be only partly typed. Returned in song-list order, as copies that know the slide and the words around.</summary>
        public List<SongEntry> Find(List<SongEntry> library, string query, HashSet<string> skip)
        {
            var hits = new List<SongEntry>();
            if (!Worth(query)) return hits;
            string needle = " " + Library.Normalize(Library.CleanQuery(query)).Trim();
            lock (gate)
            {
                if (songs.Count == 0) return hits;
                foreach (var e in library)
                {
                    Song s;
                    if (!songs.TryGetValue(e.Path, out s) || (skip != null && skip.Contains(e.Path))) continue;
                    int at = s.Joined.IndexOf(needle, StringComparison.Ordinal);
                    if (at < 0) continue;
                    int slide = Array.BinarySearch(s.Starts, at);
                    if (slide < 0) slide = ~slide - 1;
                    var hit = e.Copy();
                    hit.Original = e;
                    hit.LyricSlide = slide + 1;
                    string text = s.Slides[slide];
                    // the second line of the row: "Slide 4: Great is Your faithfulness / Always…" (the title keeps the width)
                    int n = slide + 1;
                    hit.MakeWords = () => "Slide " + n + ": " + Around(text, needle);
                    hits.Add(hit);
                }
            }
            return hits;
        }

        /// <summary>The found words and what follows them, as they are written on the slide:
        /// "When peace like a river / Attendeth my way…". Lines of the slide are joined with " / ".</summary>
        public static string Around(string raw, string needle)
        {
            int[] map;
            string n = NormalizeMapped(raw, out map);
            int at = n.IndexOf(needle, StringComparison.Ordinal);
            if (at < 0) return Clip(raw.Replace("\n", " / "), 0, Math.Min(raw.Length, 60), raw.Length);
            int end = at + needle.Length - 1;
            while (end + 1 < n.Length && n[end + 1] != ' ') end++; // the rest of a word that was only partly typed
            int rs = map[at + 1], re = map[end];
            // from the start of the found words (the list is narrow: they must be what shows), on to about 64 letters
            int from = rs;
            while (from > 0 && !char.IsWhiteSpace(raw[from - 1])) from--; // a word that starts with a quote mark or bracket
            int to = re + 1;
            while (to < raw.Length && to - from < 64)
            {
                int p = to;
                while (p < raw.Length && char.IsWhiteSpace(raw[p])) p++;
                while (p < raw.Length && !char.IsWhiteSpace(raw[p])) p++;
                if (p - from > 64 && to > re + 1) break;
                to = p;
            }
            return Clip(raw, from, to, raw.Length);
        }

        static string Clip(string raw, int from, int to, int len)
        {
            string s = raw.Substring(from, to - from).Replace("\n", " / ").Trim().TrimEnd(',', ';', ':', '/').Trim();
            return s + (to < len ? "…" : ""); // (it starts with the found words: no "…" in front)
        }

        /// <summary>Library.Normalize, but also says where each letter of the result came from in the original.</summary>
        public static string NormalizeMapped(string s, out int[] map)
        {
            var sb = new StringBuilder(" ");
            var m = new List<int> { 0 };
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                string d;
                if (char.IsSurrogate(c)) d = " ";
                else
                {
                    try { d = c.ToString().ToLowerInvariant().Normalize(NormalizationForm.FormD); }
                    catch (ArgumentException) { d = " "; }
                }
                foreach (char ch in d)
                {
                    if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
                    if (ch == '\'' || ch == '’') continue;
                    if ((ch == ',' || ch == '.') && i > 0 && i + 1 < s.Length && char.IsDigit(s[i - 1]) && char.IsDigit(s[i + 1])) continue;
                    char o = char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ';
                    if (char.IsWhiteSpace(o) || o == ' ') { if (sb[sb.Length - 1] == ' ') continue; o = ' '; }
                    sb.Append(o); m.Add(i);
                }
            }
            if (sb[sb.Length - 1] != ' ') { sb.Append(' '); m.Add(s.Length > 0 ? s.Length - 1 : 0); }
            map = m.ToArray();
            return sb.ToString();
        }
    }
}
