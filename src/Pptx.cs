// Reads a .pptx file and draws its slides with WPF, without PowerPoint.
// Supports what song slides use: backgrounds (color, gradient, picture), text boxes and
// placeholders (with master/layout inheritance), pictures, simple shapes, groups, and notes.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Xml.Linq;

namespace Phos
{
    static class Ns
    {
        public static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
        public static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
        public static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        public static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    }

    public class Section
    {
        public string Name;
        public List<int> Slides = new List<int>(); // 1-based slide numbers
    }

    public class SlideRef
    {
        public int Number;       // 1-based
        public string Part;      // e.g. ppt/slides/slide1.xml
        public string Notes = "";
        public string Label = "";
        public bool Hidden;
        /// <summary>The slide has "appear on click" / "disappear" animations. They are not played here:
        /// everything on the slide shows at once, so parts meant to take turns may sit on top of each other.</summary>
        public bool Animated;
    }

    /// <summary>The zip package, held in memory so the file is not kept open or locked.</summary>
    class Package
    {
        readonly Dictionary<string, byte[]> files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, XDocument> xml = new Dictionary<string, XDocument>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, List<string[]>> rels = new Dictionary<string, List<string[]>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, BitmapSource> images = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        // Only what can be drawn is unzipped; embedded video, audio, fonts and objects are left alone.
        static readonly HashSet<string> KeepExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".xml", ".rels", ".png", ".jpg", ".jpeg", ".jpe", ".gif", ".bmp", ".tif", ".tiff", ".emf", ".wmf", ".ico", ".jfif" };

        public Package(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                try { ReadZip(fs); }
                catch (InvalidDataException) { throw; }
                catch (OutOfMemoryException) { throw; }
                catch (IOException ex)
                {
                    // A damaged zip can also fail with an IOException (a bad offset). If the file itself still
                    // reads, the drive is fine and the file is damaged; otherwise it really is busy or gone.
                    bool readable;
                    try { fs.Seek(0, SeekOrigin.Begin); readable = fs.ReadByte() >= 0; } catch { readable = false; }
                    if (!readable) throw;
                    throw new InvalidDataException("The file looks damaged.", ex);
                }
                catch (Exception ex) { throw new InvalidDataException("The file looks damaged.", ex); }
            }
        }

        void ReadZip(FileStream fs)
        {
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read, true))
            {
                foreach (var e in zip.Entries)
                {
                    if (e.FullName.EndsWith("/")) continue;
                    // Embedded video/audio/fonts are never drawn: don't spend time unzipping them.
                    if (!KeepExt.Contains(System.IO.Path.GetExtension(e.FullName))) continue;
                    if (e.Length > 200L * 1024 * 1024) continue; // nothing on a song slide is this big
                    using (var s = e.Open())
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        string key = e.FullName.Replace('\\', '/').TrimStart('/');
                        byte[] data = ms.ToArray();
                        files[key] = data;
                        // some programs store "my%20photo.png" under that very name; relationships are unescaped when read
                        if (key.IndexOf('%') >= 0)
                        {
                            try { string plain = Uri.UnescapeDataString(key); if (plain != key && !files.ContainsKey(plain)) files[plain] = data; }
                            catch { }
                        }
                    }
                }
            }
        }

        public bool Has(string part) { return part != null && files.ContainsKey(part); }

        public XDocument Xml(string part)
        {
            if (part == null) return null;
            XDocument d;
            if (xml.TryGetValue(part, out d)) return d;
            byte[] b;
            if (!files.TryGetValue(part, out b)) return null;
            // PreserveWhitespace: a run that is just a space ("Holy" + " " + "Lord") must keep its space
            try
            {
                using (var ms = new MemoryStream(b)) d = XDocument.Load(ms, LoadOptions.PreserveWhitespace);
                if (d.Root != null && d.Root.Name.NamespaceName.StartsWith(StrictPrefix)) FromStrict(d.Root);
            }
            catch { d = null; }
            xml[part] = d;
            return d;
        }

        // Files saved as "Strict Open XML Presentation" use other namespace names for the same things
        // (and write percentages as "50%", see Presentation.L). Renaming them lets the rest read both kinds.
        const string StrictPrefix = "http://purl.oclc.org/ooxml/";
        static XNamespace FromStrictNs(XNamespace ns)
        {
            switch (ns.NamespaceName)
            {
                case StrictPrefix + "presentationml/main": return Ns.P;
                case StrictPrefix + "drawingml/main": return Ns.A;
                case StrictPrefix + "officeDocument/relationships": return Ns.R;
            }
            return ns;
        }
        static void FromStrict(XElement root)
        {
            foreach (var el in root.DescendantsAndSelf().ToList())
            {
                var ns = FromStrictNs(el.Name.Namespace);
                if (ns != el.Name.Namespace) el.Name = ns + el.Name.LocalName;
                if (el.Attributes().Any(a => !a.IsNamespaceDeclaration && a.Name.NamespaceName.StartsWith(StrictPrefix)))
                    el.ReplaceAttributes(el.Attributes().Select(a => a.IsNamespaceDeclaration ? a : new XAttribute(FromStrictNs(a.Name.Namespace) + a.Name.LocalName, a.Value)).ToList());
            }
        }

        /// <summary>Relationships of a part: [Id, Type, resolved target].</summary>
        public List<string[]> Rels(string part)
        {
            List<string[]> list;
            if (rels.TryGetValue(part, out list)) return list;
            list = new List<string[]>();
            int slash = part.LastIndexOf('/');
            string relPart = (slash >= 0 ? part.Substring(0, slash + 1) : "") + "_rels/" + part.Substring(slash + 1) + ".rels";
            var doc = Xml(relPart);
            if (doc != null)
            {
                foreach (var r in doc.Root.Elements(Ns.Rel + "Relationship"))
                {
                    string mode = (string)r.Attribute("TargetMode");
                    string target = (string)r.Attribute("Target") ?? "";
                    list.Add(new[] { (string)r.Attribute("Id"), (string)r.Attribute("Type") ?? "",
                        mode == "External" ? null : Resolve(part, target) });
                }
            }
            rels[part] = list;
            return list;
        }

        public string RelTarget(string part, string id)
        {
            if (id == null || part == null) return null;
            foreach (var r in Rels(part)) if (r[0] == id) return r[2];
            return null;
        }

        public string RelByType(string part, string typeSuffix)
        {
            if (part == null) return null;
            foreach (var r in Rels(part)) if (r[1].EndsWith("/" + typeSuffix)) return r[2];
            return null;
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

        public const int FullPx = 2560, ThumbPx = 640;
        // Full-size pictures are kept only up to this many bytes of pixels (the least recently used go first;
        // a slide that is on screen keeps its own). A song with a different big photo on every slide would
        // otherwise hold every one of them at full size: 60 photos = 1.2 GB.
        const long FullBudget = 320L * 1024 * 1024;
        readonly List<string> fullOrder = new List<string>(); // least recently used first
        long fullBytes;

        static long PixelBytes(BitmapSource s) { return s == null ? 0 : (long)s.PixelWidth * s.PixelHeight * 4; }

        public BitmapSource Image(string part) { return Image(part, FullPx); }

        /// <summary>The picture, decoded no larger than maxPx on its longer side (FullPx for the projector, ThumbPx for the small slide list).</summary>
        public BitmapSource Image(string part, int maxPx)
        {
            if (part == null) return null;
            bool thumb = maxPx < FullPx;
            if (thumb && (part.EndsWith(".emf", StringComparison.OrdinalIgnoreCase) || part.EndsWith(".wmf", StringComparison.OrdinalIgnoreCase))) return Image(part, FullPx);
            string key = thumb ? part + "|" + maxPx : part;
            BitmapSource img;
            if (images.TryGetValue(key, out img))
            {
                if (!thumb && img != null && fullOrder.Remove(key)) fullOrder.Add(key);
                return img;
            }
            // a full-size copy that is already decoded and small enough is used as it is
            if (thumb && images.TryGetValue(part, out img) && img != null && Math.Max(img.PixelWidth, img.PixelHeight) <= maxPx) return img;
            // A huge photo (a 12-megapixel phone picture) already decoded for the projector: the small copy is made from that
            // one instead of reading the whole photo a second time (that was a third of the time to open such a song).
            if (thumb && img != null && Math.Max(img.PixelWidth, img.PixelHeight) >= FullPx)
            {
                try
                {
                    double k = (double)maxPx / Math.Max(img.PixelWidth, img.PixelHeight);
                    var small = new CachedBitmap(new TransformedBitmap(img, new ScaleTransform(k, k)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    small.Freeze();
                    images[key] = small;
                    return small;
                }
                catch { }
            }
            img = null;
            byte[] b;
            if (files.TryGetValue(part, out b))
            {
                try
                {
                    string ext = System.IO.Path.GetExtension(part).ToLowerInvariant();
                    if (ext == ".emf" || ext == ".wmf") img = FromMetafile(b);
                    else
                    {
                        int pxW = 0, pxH = 0, orient = 1;
                        try
                        {
                            using (var probe = new MemoryStream(b))
                            {
                                var fr = BitmapDecoder.Create(probe, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                                pxW = fr.PixelWidth; pxH = fr.PixelHeight;
                                // a phone photo stored sideways says so in its EXIF data; PowerPoint turns it upright
                                try
                                {
                                    var md = fr.Metadata as BitmapMetadata;
                                    object o = md != null && md.ContainsQuery("/app1/ifd/{ushort=274}") ? md.GetQuery("/app1/ifd/{ushort=274}") : null;
                                    if (o != null) orient = Convert.ToInt32(o);
                                }
                                catch { }
                            }
                        }
                        catch { }
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                        // huge photos: 2560 on the longer side is plenty for a 4K projector, and much faster
                        if (pxH > pxW && pxH > maxPx) bi.DecodePixelHeight = maxPx;
                        else if (pxW > maxPx) bi.DecodePixelWidth = maxPx;
                        else if (thumb) key = part; // no smaller than the full-size one: share it
                        bi.StreamSource = new MemoryStream(b);
                        bi.EndInit();
                        bi.Freeze();
                        img = bi;
                        int turn = orient == 6 ? 90 : orient == 3 ? 180 : orient == 8 ? 270 : 0;
                        if (turn != 0)
                        {
                            var tbm = new TransformedBitmap(bi, new RotateTransform(turn));
                            tbm.Freeze();
                            img = tbm;
                        }
                    }
                }
                catch { img = null; }
            }
            images[key] = img;
            if (key == part && img != null)
            {
                fullOrder.Remove(key); fullOrder.Add(key);
                fullBytes += PixelBytes(img);
                while (fullBytes > FullBudget && fullOrder.Count > 1)
                {
                    string old = fullOrder[0];
                    fullOrder.RemoveAt(0);
                    BitmapSource gone;
                    if (images.TryGetValue(old, out gone)) { fullBytes -= PixelBytes(gone); images.Remove(old); }
                }
            }
            return img;
        }

        static BitmapSource FromMetafile(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var mf = new System.Drawing.Imaging.Metafile(ms))
            {
                int w = Math.Max(1, Math.Min(2400, mf.Width)), h = Math.Max(1, Math.Min(2400, mf.Height));
                using (var bmp = new System.Drawing.Bitmap(w, h))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp)) g.DrawImage(mf, 0, 0, w, h);
                    using (var outMs = new MemoryStream())
                    {
                        bmp.Save(outMs, System.Drawing.Imaging.ImageFormat.Png);
                        outMs.Position = 0;
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.StreamSource = outMs;
                        bi.EndInit();
                        bi.Freeze();
                        return bi;
                    }
                }
            }
        }
    }

    /// <summary>A loaded song: its slides, notes and sections, and the ability to draw any slide.</summary>
    public class Presentation
    {
        const double Emu = 12700.0; // EMU per point; we draw in points

        readonly Package pkg;
        readonly string presPart;
        public double Width = 960, Height = 540;
        public List<SlideRef> Slides = new List<SlideRef>();
        public List<Section> Sections = new List<Section>();
        XElement defaultTextStyle;

        public Presentation(string path)
        {
            pkg = new Package(path);
            presPart = pkg.RelByType("", "officeDocument");
            if (presPart == null || !pkg.Has(presPart)) presPart = "ppt/presentation.xml";
            var pres = pkg.Xml(presPart);
            if (pres == null) throw new InvalidDataException("This is not a PowerPoint .pptx file, or it is damaged.");
            var root = pres.Root;
            var sz = root.Element(Ns.P + "sldSz");
            if (sz != null)
            {
                Width = Math.Max(1, L(sz, "cx", 9144000) / Emu);
                Height = Math.Max(1, L(sz, "cy", 6858000) / Emu);
            }
            // a damaged slide size would hide everything: fall back to a normal one of about the same shape
            bool okW = Width >= 100 && Width <= 20000, okH = Height >= 100 && Height <= 20000;
            if (okW && !okH) Height = Width > 800 ? Width * 9 / 16 : Width * 3 / 4;      // one side damaged: guess from the other
            else if (okH && !okW) Width = Height * 4 / 3;
            if (!(okW || okH) || Width / Height > 4 || Width / Height < 0.25) { Width = 720; Height = 540; }
            defaultTextStyle = root.Element(Ns.P + "defaultTextStyle");
            var lst = root.Element(Ns.P + "sldIdLst");
            int num = 0;
            if (lst != null)
            {
                foreach (var id in lst.Elements(Ns.P + "sldId"))
                {
                    string part = pkg.RelTarget(presPart, (string)id.Attribute(Ns.R + "id"));
                    var sx = pkg.Xml(part);
                    // A damaged slide still takes its number (drawn black), so later slides keep
                    // the same numbers PowerPoint shows and the verse list still points right.
                    num++;
                    var s = new SlideRef { Number = num, Part = sx != null ? part : null };
                    s.Hidden = sx != null && (string)sx.Root.Attribute("show") == "0";
                    s.Animated = sx != null && HasClickAnimation(sx.Root);
                    s.Notes = sx != null ? ReadNotes(part) : "";
                    Slides.Add(s);
                }
            }
            BuildSections();
        }

        /// <summary>True when something on the slide is set to appear on a click, or to disappear.
        /// (Emphasis effects, and sound or video set to play, change nothing about what is on the slide.)</summary>
        static bool HasClickAnimation(XElement slide)
        {
            try
            {
                var timing = slide.Element(Ns.P + "timing");
                if (timing == null) return false;
                foreach (var ctn in timing.Descendants(Ns.P + "cTn"))
                {
                    string cls = (string)ctn.Attribute("presetClass");
                    if (cls == "exit") return true;
                    if (cls == "entr" && (string)ctn.Attribute("nodeType") == "clickEffect") return true;
                }
            }
            catch { }
            return false;
        }

        // ------------------------------------------------------------------ notes / sections

        public IEnumerable<string> DeclaredFonts()
        {
            return Slides.Where(s=>s.Part!=null).SelectMany(s=>pkg.Xml(s.Part).Descendants(Ns.A+"latin"))
                .Select(x=>(string)x.Attribute("typeface")).Where(x=>!string.IsNullOrWhiteSpace(x) && !x.StartsWith("+"))
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        public string FirstLine(int n)
        {
            try
            {
                var doc=pkg.Xml(Slides[n-1].Part);
                foreach(var paragraph in doc.Descendants(Ns.A+"p"))
                {
                    string text=string.Concat(paragraph.Descendants(Ns.A+"t").Select(t=>t.Value)).Trim();
                    if(text.Length>0) return text.Split('\n')[0];
                }
            }
            catch { }
            return "";
        }

        string ReadNotes(string slidePart)
        {
            string notesPart = pkg.RelByType(slidePart, "notesSlide");
            var doc = pkg.Xml(notesPart);
            if (doc == null) return "";
            var lines = new List<string>();
            foreach (var sp in doc.Descendants(Ns.P + "sp"))
            {
                var ph = sp.Descendants(Ns.P + "ph").FirstOrDefault();
                if (ph == null || ((string)ph.Attribute("type") ?? "body") != "body") continue;
                var body = sp.Element(Ns.P + "txBody");
                if (body == null) continue;
                foreach (var p in body.Elements(Ns.A + "p"))
                {
                    var sb = new System.Text.StringBuilder();
                    foreach (var el in p.Elements())
                    {
                        if (el.Name == Ns.A + "r" || el.Name == Ns.A + "fld") sb.Append(((string)el.Element(Ns.A + "t") ?? "").Replace("_x000B_", "\n"));
                        else if (el.Name == Ns.A + "br") { lines.Add(sb.ToString()); sb.Clear(); }
                    }
                    lines.Add(sb.ToString());
                }
            }
            return string.Join("\n", lines).Trim();
        }

        // ---- verse list from the notes ------------------------------------------------
        // Understands lines like:  "Verse 1 - 2"  "Chorus: 3, 6"  "V2 = 4"  "Bridge slide 5"
        // "Tag - 7-8"  "2 - Verse 1"  "Chorus 3"  "V1: 2 | C: 3"  or a slide's own notes saying "Chorus".
        // Declared first (static fields initialize in order). A strange note can never hang the app.
        static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(250);
        const string NumList =@"[0-9]+(?:\s*(?:,|&|/|\+|and|to|thru|through|-|–|—)\s*[0-9]+)*";
        // words that start a song part ("Verse", "Chorus", "Bridge"…), used to tell a section from other notes
        const string PartCore = @"(?:[bcetiorv]|verses?|vs?\.?\s*[0-9]|v|chorus|ch\.?|c|c[0-9]|bridge|br|b[0-9]|pre[\s-]?(?:chorus|c|ch)|pc|post[\s-]?(?:chorus|c|ch)|tag|intro|outro|ending|end|refrain|ref\.?|instrumental|instr?\.?|interlude|vamp|coda|turnaround|hook|reprise|stanza|descant|amen|chor?\.?|chrs?\.?|estrofa|verso|coro|puente|estribillo|pre[\s-]?coro|refr[aã]o|ponte|strophe|couplet|pont)";
        const string PartWord = @"(?:" + PartCore + @"|(?:last|final|first|second|third|fourth|fifth|sixth|[0-9](?:st|nd|rd|th))\s+" + PartCore + @")(?![\p{L}'’])";
        static readonly Regex StartsWithPart = new Regex(@"^\s*" + PartWord, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RxTimeout);
        static readonly Regex NameThenNum = new Regex(
            @"^\s*(?<name>(?:[0-9]+(?:st|nd|rd|th)\s+)?[^0-9\s].*?)(?:\s*[:=]\s*|\s+[-–—>→⇒]+\s*|[-–—>→⇒]+\s+|-(?=\s*[0-9])|\s*\.{2,}\s*|\s+(?=(?:slides?|sl|pg|page|#)))(?:(?:slides?|sl\.?|pg\.?|page)\s*#?|#)?\s*(?<nums>" + NumList + @")\s*\.?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RxTimeout);
        // "2 - Verse 1": the name must look like a song part, so "7 - Amazing Grace" (a title) is ignored.
        static readonly Regex NumThenName = new Regex(
            @"^\s*(?:slides?\s*|#)?(?<num>[0-9]+(?:\s*(?:,|&|and|-|–|—)\s*[0-9]+)*)\s*[:=\-–—.)]\s*(?<name>(?:verse|v[0-9]|chorus|ch\b|c\b|c[0-9]|bridge|br\b|b\b|b[0-9]|pre|pc\b|post|tag|intro|outro|ending|end\b|refrain|instrumental|interlude|vamp|coda|turnaround|hook|stanza).*?)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RxTimeout);
        static readonly Regex NameNumOnly = new Regex(
            @"^\s*(?<name>(?:verse|v|chorus|ch|c|bridge|br|b|pre-?chorus|pc|tag|intro|outro|ending|end|refrain|r)\s*[0-9]?)\s+(?<nums>" + NumList + @")\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RxTimeout);
        // "Chorus - 3 (x2)", "Chorus: 4 repeat"
        static readonly Regex RepeatTail = new Regex(@"[\s\-–—,]*(?:\(\s*(?:x\s*[0-9]+|[0-9]+\s*x|repeat\w*|again|twice)\s*\)|\bx\s*[0-9]+|\b[0-9]+\s*x|\brepeat\w*|\bagain|\btwice)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RxTimeout);
        // other things people write in the notes, which are not song parts
        static readonly Regex NotAPart = new Regex(@"^(key|tempo|bpm|ccli|capo|time|copyright|author|words|music|song|page|slide|duration|length|public|pastor|prayer|pray|offering|sermon|reading|scripture|communion|announce\w*|hold|wait|play|ps|psalms?|isaiah|john|luke|mark|matthew|romans)s?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RxTimeout);
        static readonly Regex NotASection = new Regex(@"^(key|tempo|bpm|ccli|capo|time|copyright|author|words|music|song|page|slide)s?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RxTimeout);
        // A one-letter or clipped part name ("C", "V2", "Ch", "Ref") only counts when it stands alone:
        // "I will sing", "O come", "E minor", "T. Smith", "Ref. Psalm 23" are words, not parts.
        static readonly Regex ShortPart = new Regex(@"^\s*(?:[bcetiorv]|vs|ch|chor?|chrs?|br|pc|ref|instr?)(?![\p{L}'’0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RxTimeout);
        static readonly Regex ShortBare = new Regex(@"^\s*(?:[bcetiorv]|vs|ch|chor?|chrs?|br|pc|ref|instr?)\.?\s*(?:[0-9]{1,2}[ab]?)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RxTimeout);
        // "Bridge is optional", "End of service", "Refrain from clapping", "Chorus only": a remark about the song, not a part
        static readonly Regex RemarkAfterPart = new Regex(@"^\s*" + PartWord + @"(?:\s*[0-9]{1,2}[ab]?)?\s+(?:is|are|was|of|from|by|the|an|or|on|at|it|if|when|only|not|no|over|into|here|will|should|goes|has)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RxTimeout);
        // a line of chords ("C  G  Am  F", "| G | C | D |"): case matters here, so it has its own pattern
        static readonly Regex ChordTok = new Regex(@"^[A-G][#b♯♭]?(?:maj|min|m|sus|dim|aug|add|M)?[0-9]{0,2}$", RegexOptions.None, RxTimeout);
        static bool IsChordLine(string line)
        {
            int n = 0;
            foreach (var tok in line.Split(new[] { ' ', '\t', '|', ',', '-', '–', '—', '/', '(', ')', '[', ']', ':', '.' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!ChordTok.IsMatch(tok)) return false;
                n++;
            }
            return n >= 2;
        }

        // Every pattern here has a time limit, so a strange note can never freeze the program.
        // Each pattern is built once and kept (.NET's own cache holds only 15, fewer than used here).
        static readonly Dictionary<string, Regex> rxCache = new Dictionary<string, Regex>();
        static Regex Rx(string pat)
        {
            lock (rxCache)
            {
                Regex r;
                if (!rxCache.TryGetValue(pat, out r)) { r = new Regex(pat, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RxTimeout); rxCache[pat] = r; }
                return r;
            }
        }
        static string RxReplace(string s, string pat, string repl) { return Rx(pat).Replace(s, repl); }
        static bool RxIsMatch(string s, string pat) { return Rx(pat).IsMatch(s); }
        static string[] RxSplit(string s, string pat) { return Rx(pat).Split(s); }
        static MatchCollection RxMatches(string s, string pat) { return Rx(pat).Matches(s); }

        /// <summary>A run of spaces becomes two (still "a wide gap"), a run with a tab in it one tab, and
        /// invisible marks go, so no pattern has to walk a long run.</summary>
        static string CollapseSpaces(string s)
        {
            var sb = new System.Text.StringBuilder(s.Length);
            int spaces = 0; bool tab = false;
            foreach (char ch in s)
            {
                // zero-width spaces and joiners, direction marks, byte-order mark, soft hyphen
                if ((ch >= '​' && ch <= '‏') || (ch >= '‪' && ch <= '‮') || (ch >= '⁠' && ch <= '⁤') || ch == '﻿' || ch == '­') continue;
                if (ch == '\t') { tab = true; continue; }
                if (ch == ' ' || ch == ' ') { spaces++; continue; }
                if (tab) sb.Append('\t'); else if (spaces > 0) sb.Append(' ', Math.Min(2, spaces));
                spaces = 0; tab = false;
                sb.Append(ch);
            }
            if (tab) sb.Append('\t'); else if (spaces > 0) sb.Append(' ', Math.Min(2, spaces));
            return sb.ToString();
        }

        public static List<Section> ParseSections(IList<string> notesPerSlide)
        {
            int count = notesPerSlide.Count;
            var sections = new List<Section>();
            var byName = new Dictionary<string, Section>(StringComparer.OrdinalIgnoreCase);
            Func<string, int, bool> addSec = (name, n) =>
            {
                name = RxReplace(name, @"\s*\([^()]*\)", " ");                       // "Chorus (Key change)"
                name = name.Replace("\"", "").Replace("“", "").Replace("”", "");
                name = RxReplace(name.Trim().TrimEnd('-', ':', '=', '.', '–', '—').Trim(), @"\s+", " ");
                if (RxIsMatch(name, @"[-–—:=>]\s*[0-9]|[0-9]\s+[-–—:=]")) return false;   // "Verse 1 - 2 Chorus": two entries glued
                if (!RxIsMatch(name, @"\p{L}")) return false;                         // "🙏 - 3"
                // "Chorus x2", "Chorus 2x", "Verse 1 (cont.)", "Verse 1b", "Verse 1 1/2" are the same button as the part itself
                // ("Verse 2x" keeps its number: without it, it would merge with the other verses)
                string noRepeat = RxReplace(name, @"\s*\b(?:x\s*[0-9]+|[0-9]+\s*x)\b", "");
                if (!RxIsMatch(noRepeat, @"^\s*(?:verse|v|vs\.?|verso|estrofa)\s*$")) name = noRepeat;
                if (name.IndexOf(' ') > 0) name = RxReplace(name, @"\s+(?:is(?:\s+on)?|on|at|starts?(?:\s+(?:on|at))?|begins?(?:\s+(?:on|at))?)$", ""); // "Verse 1 is slide 2", "Chorus starts on slide 3"
                name = RxReplace(name, @"\s*(?:\bcont\b\.?|\bcont['’]d|\bcontinued\b|\b[0-9]/[0-9]\b|\bpt\.?\s*[0-9]|\bpart\s*[0-9])\s*$", "");
                name = RxReplace(name, @"^((?:verse|v)\s*[0-9]+)[ab]$", "$1").Trim();
                if (name.Length == 0 || name.Length > 30 || n < 1 || n > count || NotASection.IsMatch(name) || NotAPart.IsMatch(name)) return false;
                if (ShortPart.IsMatch(name) && !ShortBare.IsMatch(name)) return false;   // "I once was lost - 2", "E - Em"
                if (RemarkAfterPart.IsMatch(name)) return false;                           // "End of service - 9"
                if (RxIsMatch(name, @"[:=]|^verses(?:\s*[0-9]+)?$")) return false;                // "Intro: G C D", "Verses 1-3" (which verses to sing)
                // every name must say which part it is ("Offering after song - 3", "Blank - 9" are not parts)
                if (!StartsWithPart.IsMatch(name)) return false;
                Section sec;
                if (!byName.TryGetValue(name, out sec))
                {
                    sec = new Section { Name = name };
                    byName[name] = sec;
                    sections.Add(sec);
                }
                if (!sec.Slides.Contains(n)) sec.Slides.Add(n);
                return true;
            };

            int lineBudget = 400;
            for (int i = 0; i < count; i++)
            try // one strange note loses only its own slide's entries, never the whole list
            {
                string notes = notesPerSlide[i] ?? "";
                if (notes.Length > 20000) notes = notes.Substring(0, 20000); // verse lists are short; a pasted book is not
                var pieces = new List<string>();
                foreach (var raw0 in notes.Split('\n', '\r', '\v', '\f', '\u2028', '\u2029', '\u0085').Take(200)) // a verse list is a few lines, not a pasted book
                {
                    if (--lineBudget < 0) break; // and a whole song's notes get at most 400 lines read
                    IEnumerable<string> entries;
                    try { if (raw0.Length <= 200 && IsChordLine(raw0)) continue; } catch (RegexMatchTimeoutException) { continue; }
                    try { entries = SplitEntries(raw0.Length > 2000 ? "" : CollapseSpaces(raw0).Normalize(System.Text.NormalizationForm.FormKC)).ToList(); }
                    catch (RegexMatchTimeoutException) { continue; }
                    foreach (var piece in entries)
                    {
                        if (piece.Length > 120) continue; // a paragraph of text, not a verse entry
                        string p;
                        try
                        {
                            p = RxReplace(piece, @"^(?:[\s•·▪●◦*\-–—>\p{So}\p{Sk}️‍]|\p{Cs}|[0-9]️?⃣)+", "");  // bullets, emoji
                            p = RxReplace(p, @"^(?:(?:[0-9]{1,2}|#[0-9]{1,2})\s*[.):\-–—]?|[a-z][.)])\s+(?=\p{L}.*?(?:[-–—:=]|slides?)\s*#?[0-9]+\s*$)", ""); // "1. Verse 1 - 2"
                            p = p.Trim('"', '“', '”', ' ');
                            p = RxReplace(p, @"\s*\([^0-9()]*\)", "");                       // "(slow)", "(Key change)"
                            if (p.IndexOf('(') > 0) p = RxReplace(p, @"\s*\(\s*(?:x\s*[0-9]+|[0-9]+\s*x)\s*\)", "");   // "Chorus: 3 (2x), 6"
                            // a remark after the entry: "Verse 1 - 2 (title on 1)", "(skip v2)", "(2 slides)"; "(2)" and "(slide 2)" are slides and stay
                            if (p.IndexOf('(') > 0) p = RxReplace(p, @"(?<=\S)\s*\((?!\s*(?:and\s+|[&+,]\s*)?(?:(?:slides?|sl\.?|pg\.?|page)\s*#?|#)?\s*" + NumList + @"\s*\))[^()]*\)", "");
                            p = RxReplace(p, @"[\s\-–—:(]*\b(?:this|current)\s+slide\)?\s*$", "");
                            if (p.Length > 0 && !char.IsLetterOrDigit(p[p.Length - 1]) && p[p.Length - 1] != ')') p = RxReplace(p, @"(?:[\s!*\p{So}\p{Sk}️‍]|\p{Cs})+$", "");           // "Verse 1 - 2 ✔", "Chorus - 3 🙌", "Verse 1 - 2 *"
                            p = RepeatTail.Replace(p, "").TrimEnd(',', ';', ' ');
                            p = p.Replace('(', ' ').Replace(')', ' ').Replace('[', ' ').Replace(']', ' ').Trim();
                        }
                        catch (RegexMatchTimeoutException) { continue; }
                        if (p.Length > 0) pieces.Add(p);
                    }
                }

                int found = 0;
                foreach (var piece in pieces)
                try
                {
                    // "Isaiah 40:3", "Length 4:12": a Bible verse or a time, not a slide (unless it names a part: "Verse 1:2")
                    if (RxIsMatch(piece, "[0-9]:[0-9]") && !StartsWithPart.IsMatch(piece)) continue;
                    // "Bridge 2:10", "Chorus 0:45": a time in the recording, never a slide
                    if (RxIsMatch(piece, @"(?<![0-9])[0-9]{1,2}:[0-5][0-9](?![0-9])")) continue;
                    var m = NameThenNum.Match(piece);
                    if (m.Success)
                    {
                        foreach (int n in Numbers(m.Groups["nums"].Value)) if (addSec(m.Groups["name"].Value, n)) found++;
                        continue;
                    }
                    m = NameNumOnly.Match(piece);
                    // "Chorus 3" in a list of several entries = chorus is slide 3. On its own it is ambiguous
                    // ("Chorus 2" could be this slide's label), and a bare "Verse 1" is always a label.
                    if (m.Success && pieces.Count > 1 && !RxIsMatch(m.Groups["name"].Value, @"^\s*v(erse)?\s*$"))
                    {
                        foreach (int n in Numbers(m.Groups["nums"].Value)) if (addSec(m.Groups["name"].Value, n)) found++;
                        continue;
                    }
                    m = NumThenName.Match(piece);
                    if (m.Success)
                    {
                        foreach (int n in Numbers(m.Groups["num"].Value)) if (addSec(m.Groups["name"].Value, n)) found++; // "Slides 2-3: Verse 1"
                    }
                }
                catch (RegexMatchTimeoutException) { }

                // A slide whose own notes are just a short label: "Chorus", "Verse 2".
                // ("Key of G" on the next line doesn't count; "Pastor prays" or "Public Domain" are not parts.)
                // A label is a part name with at most one number ("Verse 2", "Chorus"), not "V1 2 C 3".
                // ("Verse 1:" and "Chorus -" are labels too; "Intro: G C D" is not.)
                var labels = pieces.Select(x => x.TrimEnd('.', ':', ';', ',', '!', '-', '–', '—', ' ')).Where(x => x.Length > 0 && StartsWithPart.IsMatch(x) && !NotASection.IsMatch(x) && !NotAPart.IsMatch(x)
                    && !RxIsMatch(x, "[:=]")
                    && RxIsMatch(RxReplace(x, @"\s+[0-9]/[0-9]\s*$", ""), @"^[^0-9]*[0-9]*[ab]?[^0-9]*$")
                    // a number in a label must belong to the part ("Verse 2", "V2a"), not be a slide ("Chorus on 3", "Chorus - 3 🙏")
                    && (!RxIsMatch(x, "[0-9]") || RxIsMatch(RxReplace(x, @"\s+[0-9]/[0-9]\s*$", ""), @"^\s*" + PartWord + @"(?:\s*[0-9]{1,2}[ab]?)?(?:\s*(?:pt\.?|part)\s*[0-9]|\s+cont(?:inued)?)?\.?\s*$"))).ToList();
                if (found == 0 && labels.Count == 1 && pieces.Count(x => StartsWithPart.IsMatch(x) && !ShortPart.IsMatch(x) && !RemarkAfterPart.IsMatch(x)) <= 1)
                {
                    string t = labels[0];
                    if (t.Length <= 24 && char.IsLetterOrDigit(t[0]) && t.Split(' ').Length <= 4) addSec(t, i + 1); // "1st Verse" starts with a digit
                }
            }
            catch (RegexMatchTimeoutException) { }

            foreach (var sec in sections) sec.Slides.Sort();
            // Buttons in song order, so they line up with the slide numbers.
            return sections.OrderBy(s => s.Slides[0]).ToList();
        }

        static IEnumerable<int> Numbers(string nums)
        {
            var result = new List<int>();
            foreach (Match m in RxMatches(nums, @"([0-9]+)(?:\s*(?:-|–|—|to|thru|through)\s*([0-9]+))?"))
            {
                int a = SafeInt(m.Groups[1].Value);
                if (a <= 0) continue; // phone numbers, CCLI numbers etc.
                int b = m.Groups[2].Success ? SafeInt(m.Groups[2].Value) : a;
                if (b < a || b - a > 50) b = a;
                for (int n = a; n <= b; n++) result.Add(n);
            }
            return result;
        }

        static int SafeInt(string s)
        {
            int v;
            return (s.Length <= 6 && int.TryParse(s, out v)) ? v : -1;
        }

        public void RestoreNotes() { BuildSections(); }
        void BuildSections()
        {
            // A strange note must never stop a song from opening.
            try { Sections = ParseSections(Slides.Select(s => s.Notes).ToList()); }
            catch { Sections = new List<Section>(); }
            foreach (var s in Slides)
                s.Label = string.Join(" / ", Sections.Where(x => x.Slides.Contains(s.Number)).Select(x => x.Name));
        }

        static IEnumerable<string> SplitEntries(string line)
        {
            // Several entries on one line: "V1 - 2, C - 3" or "V1: 2 | C: 3"
            // also " / " or "//" or a wide gap before the next name, and a tab before a name;
            // a tab before a number is just the gap between a name and its slide ("Verse 1<tab>2")
            line = RxReplace(line, @"\t+(?=\s*[0-9])", " - ");
            // and entries run together with one space, a slash, a full stop, "then" or "and", when both sides are
            // plainly "part - slide": "V1-2 C-3 V2-4", "Verse 1 - 2. Chorus - 3", "V1:2/C:3", "V1 (2) C (3)"
            if (line.Length <= 160) line = RxReplace(line, @"(?<=(?:[-–—:=]\s*|\(\s*)#?[0-9]{1,3}(?:\s*[-–—,&]\s*[0-9]{1,3}){0,8}\)?)(?:\s*(?:/+|\.+|…)\s*|\s+(?:then|and)\s+|\s+)(?=" + PartWord + @"(?:\s*[0-9]{1,2}[ab]?)?\s*(?:[-–—:=(]|slides?\b)\s*#?[0-9])", " | ");
            var parts = RxSplit(line, @"\s*(?:\||;|\t|,(?=\s*[A-Za-z])|\s/{1,2}\s+(?=[A-Za-z])|(?<=[0-9])\s{2,}(?=[A-Za-z]))\s*");
            return parts.Where(p => p.Trim().Length > 0);
        }

        // ------------------------------------------------------------------ drawing

        class Ctx
        {
            public string SlidePart, LayoutPart, MasterPart, ThemePart;
            public XElement Slide, Layout, Master, Theme;
            public Dictionary<string, string> ClrMap = new Dictionary<string, string>();
            public Dictionary<string, Color> Scheme = new Dictionary<string, Color>();
            public string MajorFont = "Calibri Light", MinorFont = "Calibri";
            public int Number; // the slide being drawn (for slide-number fields)
        }

        static XElement XRoot(XDocument d) { return d == null ? null : d.Root; }

        Ctx MakeCtx(SlideRef s)
        {
            var c = new Ctx();
            c.SlidePart = s.Part;
            c.Number = s.Number;
            c.Slide = XRoot(pkg.Xml(s.Part));
            c.LayoutPart = pkg.RelByType(s.Part, "slideLayout");
            c.Layout = c.LayoutPart != null && pkg.Has(c.LayoutPart) ? XRoot(pkg.Xml(c.LayoutPart)) : null;
            c.MasterPart = c.LayoutPart != null ? pkg.RelByType(c.LayoutPart, "slideMaster") : null;
            c.Master = c.MasterPart != null && pkg.Has(c.MasterPart) ? XRoot(pkg.Xml(c.MasterPart)) : null;
            c.ThemePart = c.MasterPart != null ? pkg.RelByType(c.MasterPart, "theme") : null;
            c.Theme = c.ThemePart != null && pkg.Has(c.ThemePart) ? XRoot(pkg.Xml(c.ThemePart)) : null;

            if (c.Theme != null)
            {
                var cs = c.Theme.Descendants(Ns.A + "clrScheme").FirstOrDefault();
                if (cs != null)
                    foreach (var e in cs.Elements())
                    {
                        var v = e.Elements().FirstOrDefault();
                        if (v == null) continue;
                        string hex = v.Name.LocalName == "sysClr" ? (string)v.Attribute("lastClr") : (string)v.Attribute("val");
                        Color col;
                        if (TryHex(hex, out col)) c.Scheme[e.Name.LocalName] = col;
                    }
                var fs = c.Theme.Descendants(Ns.A + "fontScheme").FirstOrDefault();
                if (fs != null)
                {
                    var mj = fs.Element(Ns.A + "majorFont");
                    var mn = fs.Element(Ns.A + "minorFont");
                    string mjf = mj != null && mj.Element(Ns.A + "latin") != null ? (string)mj.Element(Ns.A + "latin").Attribute("typeface") : null;
                    string mnf = mn != null && mn.Element(Ns.A + "latin") != null ? (string)mn.Element(Ns.A + "latin").Attribute("typeface") : null;
                    if (!string.IsNullOrWhiteSpace(mjf)) c.MajorFont = mjf;
                    if (!string.IsNullOrWhiteSpace(mnf)) c.MinorFont = mnf;
                }
            }
            // color map: master, overridden by layout/slide clrMapOvr
            XElement map = c.Master != null ? c.Master.Element(Ns.P + "clrMap") : null;
            foreach (var holder in new[] { c.Layout, c.Slide })
            {
                if (holder == null) continue;
                var ovr = holder.Element(Ns.P + "clrMapOvr");
                if (ovr != null && ovr.Element(Ns.A + "overrideClrMapping") != null) map = ovr.Element(Ns.A + "overrideClrMapping");
            }
            if (map != null) foreach (var at in map.Attributes()) c.ClrMap[at.Name.LocalName] = at.Value;
            return c;
        }

        // ---- screen shape (4:3 or 16:9) -------------------------------------------------
        // Slides can be shown in a shape other than the one they were made in. The background
        // is enlarged to fill the new shape (cropping evenly from the middle, never stretching)
        // and the words and pictures are scaled to fit inside it, so nothing is cut off or squashed.

        /// <summary>Width / height to show slides at, or 0 to keep each file's own shape.</summary>
        public double TargetAspect;

        public bool Reshaped { get { return TargetAspect > 0 && Math.Abs(TargetAspect - Width / Height) > 0.01; } }

        /// <summary>Size (points) of the slides as shown: the file's own size, or reshaped to TargetAspect.</summary>
        public double FrameWidth { get { return Reshaped ? Height * TargetAspect : Width; } }
        public double FrameHeight { get { return Height; } }

        /// <summary>Draws slide n (1-based) as a fixed-size element; wrap it in a Viewbox to scale.</summary>
        public FrameworkElement BuildSlide(int n) { return BuildSlide(n, false); }

        int imagePx = Package.FullPx; // how large pictures are decoded for the slide being drawn

        /// <summary>thumbnail = for the small slide list: pictures are decoded small (fast, little memory).</summary>
        public FrameworkElement BuildSlide(int n, bool thumbnail)
        {
            imagePx = thumbnail ? Package.ThumbPx : Package.FullPx;
            try { return BuildFrame(n); }
            finally { imagePx = Package.FullPx; }
        }

        FrameworkElement BuildFrame(int n)
        {
            var native = BuildNative(n);
            if (!Reshaped) return native;
            double fw = FrameWidth, fh = FrameHeight;
            var frame = new Grid { Width = fw, Height = fh, ClipToBounds = true, Background = native.Background };

            // Background layers: the slide background, the last full-slide picture or shape under the
            // words, and everything drawn before it (it covers those anyway, e.g. a logo from the master).
            int last = -1;
            for (int i = 0; i < native.Children.Count; i++)
            {
                if (HasText(native.Children[i])) break; // words are never moved into the (enlarged, cropped) background
                if (IsFullBleed(native.Children[i])) last = i;
            }
            var bg = new Canvas { Width = Width, Height = Height, Background = native.Background };
            for (int i = 0; i <= last; i++)
            {
                var el = native.Children[0];
                native.Children.RemoveAt(0);
                bg.Children.Add(el);
            }
            native.Background = Brushes.Transparent;
            native.ClipToBounds = true; // things parked off the slide stay hidden, as in PowerPoint

            // cover: scale up to fill, cut evenly from both sides
            double s = Math.Max(fw / Width, fh / Height);
            bg.RenderTransform = new ScaleTransform(s, s);
            var bgHost = new Canvas { Width = fw, Height = fh, ClipToBounds = true };
            Canvas.SetLeft(bg, (fw - Width * s) / 2);
            Canvas.SetTop(bg, (fh - Height * s) / 2);
            bgHost.Children.Add(bg);
            frame.Children.Add(bgHost);

            // fit: the words keep their place on the screen. Lyrics at the bottom (a lower third)
            // stay at the bottom instead of drifting up over the picture.
            double k = Math.Min(fw / Width, fh / Height);
            var fit = new Viewbox { Child = native, Stretch = Stretch.Fill, Width = Width * k, Height = Height * k };
            double pos = TextCentre(native, fw / Width < fh / Height);
            if (fw / Width < fh / Height) fit.VerticalAlignment = pos > 0.62 ? VerticalAlignment.Bottom : pos < 0.38 ? VerticalAlignment.Top : VerticalAlignment.Center;
            else fit.HorizontalAlignment = pos > 0.62 ? HorizontalAlignment.Right : pos < 0.38 ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            frame.Children.Add(fit);
            return frame;
        }

        /// <summary>Where the text sits, 0..1 down (or across) the slide; 0.5 when there is none.
        /// Bigger text counts more, so the lyrics decide, not a small church name in a corner;
        /// text parked off the slide doesn't count.</summary>
        double TextCentre(Canvas c, bool vertical)
        {
            double sum = 0, weight = 0, size = vertical ? Height : Width;
            foreach (UIElement e in c.Children)
            {
                var fe = e as FrameworkElement;
                if (fe == null || !HasText(e)) continue;
                double p = vertical ? Canvas.GetTop(fe) : Canvas.GetLeft(fe);
                double len = vertical ? fe.Height : fe.Width;
                double other = vertical ? fe.Width : fe.Height;
                if (double.IsNaN(p) || double.IsNaN(len) || len <= 0) continue;
                double lo = Math.Max(0, p), hi = Math.Min(size, p + len);
                if (hi <= lo) continue; // entirely off the slide
                double w = (hi - lo) * (double.IsNaN(other) ? 1 : Math.Max(1, other));
                sum += (lo + hi) / 2 * w; weight += w;
            }
            if (weight <= 0) return 0.5;
            return sum / weight / size;
        }
        bool IsFullBleed(UIElement e)
        {
            var fe = e as FrameworkElement;
            if (fe == null || HasText(e) || !FlipOnly(fe.RenderTransform)) return false;
            double x = Canvas.GetLeft(fe), y = Canvas.GetTop(fe);
            if (double.IsNaN(x)) x = 0;
            if (double.IsNaN(y)) y = 0;
            double w = fe.Width, h = fe.Height;
            if (double.IsNaN(w) || double.IsNaN(h)) return false;
            return x <= Width * 0.03 && y <= Height * 0.03 && x + w >= Width * 0.97 && y + h >= Height * 0.97;
        }

        /// <summary>True when a transform leaves the box where it is (none, a mirror, or a half turn).</summary>
        static bool FlipOnly(Transform t)
        {
            if (t == null || t.Value.IsIdentity) return true;
            var g = t as TransformGroup;
            if (g != null) { foreach (var ch in g.Children) if (!FlipOnly(ch)) return false; return true; }
            var sc = t as ScaleTransform;
            if (sc != null) return Math.Abs(Math.Abs(sc.ScaleX) - 1) < 0.001 && Math.Abs(Math.Abs(sc.ScaleY) - 1) < 0.001;
            var r = t as RotateTransform;
            if (r != null) { double a = ((r.Angle % 180) + 180) % 180; return a < 0.01 || a > 179.99; }
            return false;
        }
        static bool HasText(UIElement e)
        {
            if (e is TextBlock) return true;
            var p = e as Panel;
            if (p != null) { foreach (UIElement ch in p.Children) if (HasText(ch)) return true; return false; }
            var d = e as Decorator;
            if (d != null) return d.Child != null && HasText(d.Child);
            return false;
        }

        Canvas BuildNative(int n)
        {
            // PowerPoint's base is white (a slide with no background, or a see-through picture, sits on white).
            var canvas = new Canvas { Width = Width, Height = Height, ClipToBounds = true, Background = Brushes.White };
            if (n < 1 || n > Slides.Count) { canvas.Background = Brushes.Black; return canvas; }
            var s = Slides[n - 1];
            Ctx c;
            try { c = MakeCtx(s); }
            catch { canvas.Background = Brushes.Black; return canvas; }
            if (c.Slide == null) { canvas.Background = Brushes.Black; return canvas; }

            // background: slide, then layout, then master
            foreach (var pair in new[] { Tuple.Create(c.Slide, c.SlidePart), Tuple.Create(c.Layout, c.LayoutPart), Tuple.Create(c.Master, c.MasterPart) })
            {
                if (pair.Item1 == null) continue;
                var bg = pair.Item1.Element(Ns.P + "cSld") == null ? null : pair.Item1.Element(Ns.P + "cSld").Element(Ns.P + "bg");
                if (bg == null) continue;
                Brush b = BackgroundBrush(bg, c, pair.Item2);
                if (b != null)
                {
                    var r = new Rectangle { Width = Width, Height = Height, Fill = b };
                    canvas.Children.Add(r);
                    var shade = LumOverlay(bg.Descendants(Ns.A + "blip").FirstOrDefault(), new Rect(0, 0, Width, Height));
                    if (shade != null) canvas.Children.Add(shade);
                }
                break;
            }

            // shapes from master and layout (non-placeholders), then the slide's own
            bool showMaster = (string)c.Slide.Attribute("showMasterSp") != "0";
            bool layoutShowMaster = c.Layout == null || (string)c.Layout.Attribute("showMasterSp") != "0";
            if (showMaster && layoutShowMaster && c.Master != null) DrawTree(canvas, c.Master, c.MasterPart, c, true, Xf.Identity);
            if (showMaster && c.Layout != null) DrawTree(canvas, c.Layout, c.LayoutPart, c, true, Xf.Identity);
            DrawTree(canvas, c.Slide, c.SlidePart, c, false, Xf.Identity);
            return canvas;
        }

        struct Xf
        {
            public double Sx, Sy, Dx, Dy; // point = (x*Sx + Dx, y*Sy + Dy), x/y in EMU
            // inside turned or flipped groups: where a shape's centre ends up (M), and how the shape is
            // turned and mirrored as a whole (turned Rot degrees after mirroring FH / FV)
            public bool HasM;
            public Matrix M;
            public double Rot;
            public bool FH, FV;
            public XElement GrpFill; public string GrpPart; // the group's own fill, for children set to "group fill"
            public static Xf Identity { get { return new Xf { Sx = 1 / Emu, Sy = 1 / Emu, Dx = 0, Dy = 0 }; } }
        }

        void DrawTree(Canvas canvas, XElement root, string part, Ctx c, bool skipPlaceholders, Xf xf)
        {
            var cSld = root.Element(Ns.P + "cSld");
            var tree = cSld != null ? cSld.Element(Ns.P + "spTree") : root;
            if (tree == null) return;
            DrawChildren(canvas, tree, part, c, skipPlaceholders, xf, 0);
        }

        void DrawChildren(Canvas canvas, XElement tree, string part, Ctx c, bool skipPlaceholders, Xf xf, int depth)
        {
            if (depth > 32) return; // groups inside groups 32 deep: a damaged or hostile file, not a song
            foreach (var el in tree.Elements())
            {
                try
                {
                    string name = el.Name.LocalName;
                    if (IsHidden(el)) continue; // hidden in PowerPoint's Selection Pane
                    if (name == "sp") DrawShape(canvas, el, part, c, skipPlaceholders, xf);
                    else if (name == "pic") DrawPicture(canvas, el, part, c, skipPlaceholders, xf);
                    else if (name == "grpSp") DrawGroup(canvas, el, part, c, skipPlaceholders, xf, depth + 1);
                    else if (name == "cxnSp") DrawShape(canvas, el, part, c, true, xf);
                    else if (name == "graphicFrame")
                    {
                        if (el.Descendants(Ns.A + "tbl").Any()) DrawTable(canvas, el, part, c, xf);
                        else DrawObjectPicture(canvas, el, part, c, xf);
                    }
                    else if (name == "AlternateContent")
                    {
                        var choice = el.Elements().FirstOrDefault(e => e.Name.LocalName == "Fallback") ?? el.Elements().FirstOrDefault();
                        if (choice != null) DrawChildren(canvas, choice, part, c, skipPlaceholders, xf, depth + 1);
                    }
                }
                catch { /* one bad shape must not stop the slide */ }
            }
        }

        static bool IsHidden(XElement shape)
        {
            var nv = shape.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("nv"));
            var cNvPr = nv == null ? null : nv.Element(Ns.P + "cNvPr");
            if (cNvPr == null) return false;
            var h = (string)cNvPr.Attribute("hidden");
            return h == "1" || h == "true";
        }

        /// <summary>Picture "brightness" set in PowerPoint (a:lum bright): a see-through black or white layer on top.</summary>
        static Rectangle LumOverlay(XElement blip, Rect r)
        {
            if (blip == null) return null;
            var lum = blip.Element(Ns.A + "lum");
            if (lum == null) return null;
            double bright = L(lum, "bright", 0) / 100000.0;
            if (Math.Abs(bright) < 0.01) return null;
            var rect = new Rectangle
            {
                Width = r.Width, Height = r.Height, IsHitTestVisible = false,
                Fill = bright < 0 ? Brushes.Black : Brushes.White,
                Opacity = Math.Min(1, Math.Abs(bright))
            };
            Canvas.SetLeft(rect, r.X); Canvas.SetTop(rect, r.Y);
            return rect;
        }

        /// <summary>Tables (a responsive reading, a liturgy): the words in their cells with plain cell colours.
        /// Table styles are not read: a styled table gets PowerPoint's usual look (dark header, light bands, dark words),
        /// so the words can always be read. Charts and SmartArt are not drawn.</summary>
        void DrawTable(Canvas canvas, XElement gf, string part, Ctx c, Xf xf)
        {
            var tbl = gf.Descendants(Ns.A + "tbl").FirstOrDefault();
            var xfrm = gf.Element(Ns.P + "xfrm");
            var grid = tbl == null ? null : tbl.Element(Ns.A + "tblGrid");
            if (xfrm == null || grid == null) return;
            var r = Place(xfrm, xf);
            var colW = grid.Elements(Ns.A + "gridCol").Select(g => Math.Max(0, L(g, "w", 0) * xf.Sx)).ToList();
            var rows = tbl.Elements(Ns.A + "tr").ToList();
            if (colW.Count == 0 || rows.Count == 0 || colW.Count > 60 || rows.Count > 200) return;
            var rowH = rows.Select(t => Math.Max(0, L(t, "h", 0) * xf.Sy)).ToList();
            var tblPr = tbl.Element(Ns.A + "tblPr");
            string styleId = tblPr == null ? null : (string)tblPr.Element(Ns.A + "tableStyleId");
            bool gridOnly = styleId == "{5940675A-B579-460E-94D1-54222C63F5DA}";                       // "No Style, Table Grid"
            bool styled = styleId != null && !gridOnly && styleId != "{2D5ABB26-0587-4C30-8999-92F81FD0307C}"; // not "No Style, No Grid"
            bool firstRow = tblPr != null && Bool(tblPr, "firstRow"), band = tblPr != null && Bool(tblPr, "bandRow");
            Color accent = Resolve("accent1", c);
            Func<double, Brush> tint = k => Frozen(new SolidColorBrush(Color.FromRgb((byte)(accent.R * k + 255 * (1 - k)), (byte)(accent.G * k + 255 * (1 - k)), (byte)(accent.B * k + 255 * (1 - k)))));
            double y = r.Y;
            for (int ri = 0; ri < rows.Count; ri++)
            {
                double x = r.X;
                int ci = 0;
                foreach (var tc in rows[ri].Elements(Ns.A + "tc"))
                {
                    if (ci >= colW.Count) break;
                    int span = (int)Math.Max(1, Math.Min(colW.Count - ci, L(tc, "gridSpan", 1)));
                    int rspan = (int)Math.Max(1, Math.Min(rows.Count - ri, L(tc, "rowSpan", 1)));
                    double w = 0, h = 0;
                    for (int k = 0; k < span; k++) w += colW[ci + k];
                    for (int k = 0; k < rspan; k++) h += rowH[ri + k];
                    if (!Bool(tc, "hMerge") && !Bool(tc, "vMerge") && w > 0 && h > 0)
                    {
                        var cell = new Rect(x, y, w, h);
                        var tcPr = tc.Element(Ns.A + "tcPr");
                        bool own = tcPr != null && HasFillSpec(tcPr);
                        bool header = styled && firstRow && ri == 0;
                        Brush fill = own ? FillBrush(tcPr, c, part, null)
                            : !styled ? null
                            : header ? Frozen(new SolidColorBrush(accent))
                            : tint(band && (ri - (firstRow ? 1 : 0)) % 2 == 0 ? 0.4 : 0.2);
                        if (fill != null || styled || gridOnly)
                        {
                            var rect = new Rectangle { Width = w, Height = h, Fill = fill, StrokeThickness = 1,
                                Stroke = styled ? Brushes.White : gridOnly ? Frozen(new SolidColorBrush(Resolve("tx1", c))) : null };
                            Canvas.SetLeft(rect, x); Canvas.SetTop(rect, y);
                            canvas.Children.Add(rect);
                        }
                        var tx = tc.Element(Ns.A + "txBody");
                        if (tx != null && tx.Elements(Ns.A + "p").Any(p => p.Elements().Any(e => e.Name == Ns.A + "r" || e.Name == Ns.A + "fld")))
                        {
                            // the cell as a little text box: its margins and anchor, and the style's text colour
                            var bodyPr = new XElement(Ns.A + "bodyPr",
                                new XAttribute("lIns", L(tcPr, "marL", 91440)), new XAttribute("rIns", L(tcPr, "marR", 91440)),
                                new XAttribute("tIns", L(tcPr, "marT", 45720)), new XAttribute("bIns", L(tcPr, "marB", 45720)),
                                new XAttribute("anchor", (tcPr == null ? null : (string)tcPr.Attribute("anchor")) ?? "t"));
                            var lst = new XElement(Ns.A + "lstStyle");
                            if (styled && !own)
                                lst.Add(new XElement(Ns.A + "defPPr", new XElement(Ns.A + "defRPr", new XAttribute("b", header ? "1" : "0"),
                                    new XElement(Ns.A + "solidFill", new XElement(Ns.A + "schemeClr", new XAttribute("val", header ? "lt1" : "dk1"))))));
                            var sp = new XElement(Ns.P + "sp", new XElement(Ns.P + "txBody", bodyPr, lst, tx.Elements(Ns.A + "p")));
                            var text = BuildText(sp, new List<XElement> { sp }, c, cell, part);
                            if (text != null) { Canvas.SetLeft(text, x); Canvas.SetTop(text, y); canvas.Children.Add(text); }
                        }
                    }
                    x += colW[ci]; ci++;
                }
                y += rowH[ri];
            }
        }

        /// <summary>An embedded object (a Word document, an equation, old WordArt): PowerPoint shows its stored preview picture.</summary>
        void DrawObjectPicture(Canvas canvas, XElement gf, string part, Ctx c, Xf xf)
        {
            var frame = gf.Element(Ns.P + "xfrm");
            var src = gf.Descendants(Ns.P + "pic").FirstOrDefault(p => p.Element(Ns.P + "blipFill") != null);
            if (frame == null || src == null) return;
            var pic = new XElement(src);
            var spPr = pic.Element(Ns.P + "spPr");
            if (spPr == null) { spPr = new XElement(Ns.P + "spPr"); pic.Add(spPr); }
            spPr.Elements(Ns.A + "xfrm").Remove();
            spPr.AddFirst(new XElement(Ns.A + "xfrm", frame.Attributes(), frame.Elements())); // the frame says where it sits
            pic.Elements(Ns.P + "nvPicPr").Remove(); // never a placeholder
            DrawPicture(canvas, pic, part, c, false, xf);
        }

        void DrawGroup(Canvas canvas, XElement g, string part, Ctx c, bool skipPh, Xf xf, int depth)
        {
            var gx = g.Element(Ns.P + "grpSpPr") == null ? null : g.Element(Ns.P + "grpSpPr").Element(Ns.A + "xfrm");
            var child = xf;
            if (gx != null)
            {
                double ox = L(gx.Element(Ns.A + "off"), "x", 0), oy = L(gx.Element(Ns.A + "off"), "y", 0);
                double ex = L(gx.Element(Ns.A + "ext"), "cx", 0), ey = L(gx.Element(Ns.A + "ext"), "cy", 0);
                double cx = L(gx.Element(Ns.A + "chOff"), "x", 0), cy = L(gx.Element(Ns.A + "chOff"), "y", 0);
                double cex = L(gx.Element(Ns.A + "chExt"), "cx", 0), cey = L(gx.Element(Ns.A + "chExt"), "cy", 0);
                double kx = cex > 0 ? ex / cex : 1, ky = cey > 0 ? ey / cey : 1;
                // child x -> group space: ox + (x - cx)*kx, then parent transform
                child.Sx = xf.Sx * kx; child.Sy = xf.Sy * ky;
                child.Dx = xf.Dx + xf.Sx * (ox - cx * kx);
                child.Dy = xf.Dy + xf.Sy * (oy - cy * ky);
                double rot = L(gx, "rot", 0) / 60000.0;
                bool fh = IsOn(gx, "flipH"), fv = IsOn(gx, "flipV");
                if (rot % 360 != 0 || fh || fv)
                {
                    // the group turned or mirrored about its own centre (in the parent's space)
                    double gcx = xf.Sx * ox + xf.Dx + xf.Sx * ex / 2, gcy = xf.Sy * oy + xf.Dy + xf.Sy * ey / 2;
                    var m = Matrix.Identity;
                    m.Translate(-gcx, -gcy);
                    m.Scale(fh ? -1 : 1, fv ? -1 : 1);
                    m.Rotate(rot);
                    m.Translate(gcx, gcy);
                    child.M = xf.HasM ? Matrix.Multiply(m, xf.M) : m;
                    child.HasM = true;
                    child.Rot = xf.Rot + (xf.FH ^ xf.FV ? -rot : rot);
                    child.FH = xf.FH ^ fh; child.FV = xf.FV ^ fv;
                }
            }
            // a group's own fill is used by the shapes inside it that are set to "group fill"
            var gsp = g.Element(Ns.P + "grpSpPr");
            if (gsp != null && HasFillSpec(gsp) && gsp.Element(Ns.A + "grpFill") == null) { child.GrpFill = gsp; child.GrpPart = part; }
            DrawChildren(canvas, g, part, c, skipPh, child, depth);
        }

        // ---- placeholders

        static XElement PhOf(XElement shape)
        {
            var nv = shape.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("nv"));
            if (nv == null) return null;
            var nvPr = nv.Element(Ns.P + "nvPr");
            return nvPr == null ? null : nvPr.Element(Ns.P + "ph");
        }

        static string PhType(XElement ph) { return ph == null ? null : ((string)ph.Attribute("type") ?? "body"); }

        static XElement FindPh(XElement root, XElement ph, bool byTypeOnly)
        {
            if (root == null || ph == null) return null;
            var cSld = root.Element(Ns.P + "cSld");
            if (cSld == null) return null;
            var all = cSld.Descendants().Where(e => e.Name == Ns.P + "sp" || e.Name == Ns.P + "pic")
                .Select(e => new { Shape = e, Ph = PhOf(e) }).Where(x => x.Ph != null).ToList();
            string idx = (string)ph.Attribute("idx");
            string type = PhType(ph);
            if (!byTypeOnly && idx != null)
            {
                var hit = all.FirstOrDefault(x => (string)x.Ph.Attribute("idx") == idx);
                if (hit != null) return hit.Shape;
            }
            var t = all.FirstOrDefault(x => PhType(x.Ph) == type);
            if (t != null) return t.Shape;
            string norm = NormType(type);
            t = all.FirstOrDefault(x => NormType(PhType(x.Ph)) == norm);
            return t == null ? null : t.Shape;
        }

        static string NormType(string t)
        {
            if (t == "ctrTitle" || t == "title") return "title";
            if (t == "body" || t == "subTitle" || t == "obj" || t == "tbl" || t == "chart" || t == "clipArt" || t == "dgm" || t == "media" || t == "pic") return "body";
            return t;
        }

        /// <summary>For a slide shape: [master ph, layout ph, shape] (inheritance chain, low to high).</summary>
        List<XElement> Chain(XElement shape, Ctx c, bool onSlide)
        {
            var list = new List<XElement>();
            var ph = PhOf(shape);
            if (ph != null && onSlide)
            {
                var lay = FindPh(c.Layout, ph, false);
                var mas = FindPh(c.Master, lay != null ? PhOf(lay) : ph, true);
                if (mas != null) list.Add(mas);
                if (lay != null) list.Add(lay);
            }
            else if (ph != null && c.Layout != null && shape.Document == c.Layout.Document)
            {
                var mas = FindPh(c.Master, ph, true);
                if (mas != null) list.Add(mas);
            }
            list.Add(shape);
            return list;
        }

        static XElement SpPr(XElement shape) { return shape.Element(Ns.P + "spPr"); }

        static XElement XfrmOf(List<XElement> chain)
        {
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                var sp = SpPr(chain[i]);
                if (sp != null && sp.Element(Ns.A + "xfrm") != null) return sp.Element(Ns.A + "xfrm");
            }
            return null;
        }

        static Rect Place(XElement xfrm, Xf xf)
        {
            double x = L(xfrm.Element(Ns.A + "off"), "x", 0), y = L(xfrm.Element(Ns.A + "off"), "y", 0);
            double w = L(xfrm.Element(Ns.A + "ext"), "cx", 0), h = L(xfrm.Element(Ns.A + "ext"), "cy", 0);
            var r = new Rect(x * xf.Sx + xf.Dx, y * xf.Sy + xf.Dy, Math.Max(0, w * xf.Sx), Math.Max(0, h * xf.Sy));
            if (xf.HasM)
            {
                // in a turned or flipped group the shape keeps its size; its centre moves with the group
                var mid = xf.M.Transform(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
                r = new Rect(mid.X - r.Width / 2, mid.Y - r.Height / 2, r.Width, r.Height);
            }
            return r;
        }

        static bool IsOn(XElement e, string attr) { var v = (string)e.Attribute(attr); return v == "1" || v == "true"; }

        static void Position(UIElement e, Rect r, XElement xfrm, bool isText, Xf xf)
        {
            Canvas.SetLeft(e, r.X);
            Canvas.SetTop(e, r.Y);
            double rot = L(xfrm, "rot", 0) / 60000.0;
            bool fh = (string)xfrm.Attribute("flipH") == "1", fv = (string)xfrm.Attribute("flipV") == "1";
            if (xf.HasM)
            {
                // group turn and mirror, then the shape's own: a mirrored group turns its shapes the other way
                rot = xf.Rot + (xf.FH ^ xf.FV ? -rot : rot);
                fh ^= xf.FH; fv ^= xf.FV;
            }
            if (isText)
            {
                // PowerPoint never mirrors text: flipH is ignored, flipV turns it upside down.
                if (fv) rot += 180;
                fh = fv = false;
            }
            if (rot % 360 != 0 || fh || fv)
            {
                var tg = new TransformGroup();
                if (fh || fv) tg.Children.Add(new ScaleTransform(fh ? -1 : 1, fv ? -1 : 1, r.Width / 2, r.Height / 2));
                if (rot % 360 != 0) tg.Children.Add(new RotateTransform(rot, r.Width / 2, r.Height / 2));
                e.RenderTransform = tg;
            }
        }

        // ---- shapes

        void DrawShape(Canvas canvas, XElement sp, string part, Ctx c, bool skipPh, Xf xf)
        {
            var ph = PhOf(sp);
            if (ph != null && skipPh) return;
            bool onSlide = part == c.SlidePart;
            var chain = Chain(sp, c, onSlide);
            var xfrm = XfrmOf(chain);
            if (xfrm == null) return;
            var r = Place(xfrm, xf);

            // Fill, outline and shape come from the slide shape, or else from the layout/master
            // placeholder it inherits from (e.g. a see-through dark band behind every lyric).
            Brush fill = null; Brush stroke = null; double strokeW = 0;
            XElement geomEl = null, lineEl = null;
            bool fillDone = false, lineDone = false;
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                var spPr = SpPr(chain[i]);
                if (spPr == null) continue;
                string ownPart = PartOf(chain[i], c, part);
                if (!fillDone && HasFillSpec(spPr))
                {
                    fill = spPr.Element(Ns.A + "grpFill") != null ? (xf.GrpFill != null ? FillBrush(xf.GrpFill, c, xf.GrpPart, null) : null) : FillBrush(spPr, c, ownPart, null);
                    fillDone = true;
                }
                var ln = spPr.Element(Ns.A + "ln");
                if (!lineDone && ln != null && HasFillSpec(ln))
                {
                    if (ln.Element(Ns.A + "noFill") == null) stroke = FillBrush(ln, c, ownPart, null);
                    strokeW = L(ln, "w", 9525) / Emu;
                    lineDone = true;
                    lineEl = ln;
                }
                else if (lineEl == null && ln != null && (ln.Element(Ns.A + "headEnd") != null || ln.Element(Ns.A + "tailEnd") != null)) lineEl = ln;
                if (geomEl == null) geomEl = spPr.Element(Ns.A + "prstGeom") ?? spPr.Element(Ns.A + "custGeom");
            }
            var style = sp.Element(Ns.P + "style");
            if (style != null)
            {
                if (!fillDone)
                {
                    var fr = style.Element(Ns.A + "fillRef");
                    if (fr != null) fill = ThemeStyleFill(fr, c, "fillStyleLst", part);
                }
                if (!lineDone)
                {
                    var lr = style.Element(Ns.A + "lnRef");
                    if (lr != null && L(lr, "idx", 0) > 0)
                    {
                        var col = ColorOf(lr, c, null);
                        if (col.HasValue) { stroke = new SolidColorBrush(col.Value); if (strokeW == 0) strokeW = 1; }
                    }
                }
            }
            // a straight line is often exactly level or upright: a box with no height (or width) still draws
            string gName = geomEl == null ? "" : ((string)geomEl.Attribute("prst") ?? "");
            bool isLine = sp.Name.LocalName == "cxnSp" || gName == "line" || gName.StartsWith("straightConnector");
            if ((fill != null || stroke != null) && (isLine ? stroke != null && r.Width + r.Height > 0 : r.Width > 0 && r.Height > 0))
            {
                var tbd = sp.Element(Ns.P + "txBody");
                bool holdsText = tbd != null && tbd.Descendants(Ns.A + "t").Any(t => ((string)t ?? "").Trim().Length > 0);
                var shp = MakeGeometry(geomEl, r, sp.Name.LocalName == "cxnSp", holdsText && fill != null);
                if (shp is Line && stroke != null && lineEl != null) shp = ArrowLine(r, lineEl, Math.Max(strokeW, 0.5)) ?? shp;
                if (shp != null)
                {
                    shp.Fill = shp is Line ? null : shp.Tag as string == "arrow-line" ? stroke : fill;
                    shp.Stroke = stroke; shp.StrokeThickness = stroke != null ? Math.Max(strokeW, 0.5) : 0;
                    Position(shp, r, xfrm, false, xf);
                    canvas.Children.Add(shp);
                }
            }

            var txBody = sp.Element(Ns.P + "txBody");
            if (txBody != null && txBody.Elements(Ns.A + "p").Any(p => p.Elements().Any(e => e.Name == Ns.A + "r" || e.Name == Ns.A + "fld")))
            {
                var text = BuildText(sp, chain, c, r, part);
                if (text != null)
                {
                    // A shape with no fill/outline lends its own shadow to the text (common on lyric boxes).
                    if (fill == null && stroke == null && text.Tag == null)
                    {
                        var spPr = SpPr(sp);
                        var eff = spPr == null ? null : spPr.Element(Ns.A + "effectLst");
                        if (eff != null) text.Effect = EffectFrom(eff, c);
                    }
                    Position(text, r, xfrm, true, xf);
                    canvas.Children.Add(text);
                }
            }
        }

        static string PartOf(XElement shape, Ctx c, string fallback)
        {
            if (c.Layout != null && shape.Document == c.Layout.Document) return c.LayoutPart;
            if (c.Master != null && shape.Document == c.Master.Document) return c.MasterPart;
            return fallback;
        }

        /// <summary>The outline of a shape. Unknown preset shapes return null (better nothing than a wrong solid block).</summary>
        static readonly HashSet<string> RectLike = new HashSet<string> { "snip1Rect", "snip2SameRect", "snip2DiagRect", "bevel", "plaque", "foldedCorner",
            "flowChartDocument", "flowChartPredefinedProcess", "flowChartInternalStorage", "wedgeRectCallout", "homePlate", "pentagon", "cube", "actionButtonBlank" };
        static readonly HashSet<string> RoundLike = new HashSet<string> { "round1Rect", "round2SameRect", "round2DiagRect", "snipRoundRect", "wedgeRoundRectCallout", "flowChartTerminator" };

        static Shape MakeGeometry(XElement geomEl, Rect r, bool connector, bool backsText)
        {
            double w = Math.Max(r.Width, 0.1), h = Math.Max(r.Height, 0.1);
            string prst = geomEl == null ? "rect" : geomEl.Name.LocalName == "custGeom" ? "cust" : ((string)geomEl.Attribute("prst") ?? "rect");
            Shape shp = null;
            if (connector || prst == "line" || prst.StartsWith("straightConnector"))
                shp = new Line { X1 = 0, Y1 = 0, X2 = r.Width, Y2 = r.Height };
            else if (prst == "rect" || prst == "flowChartProcess" || prst == "frame") shp = new Rectangle();
            else if (prst == "roundRect" || prst == "flowChartAlternateProcess")
            {
                var rr = new Rectangle();
                rr.RadiusX = rr.RadiusY = Math.Min(w, h) * 0.1667;
                shp = rr;
            }
            else if (prst == "ellipse" || prst == "flowChartConnector") shp = new Ellipse();
            else if (prst == "triangle") shp = Poly(w, h, 0.5, 0, 1, 1, 0, 1);
            else if (prst == "rtTriangle") shp = Poly(w, h, 0, 0, 1, 1, 0, 1);
            else if (prst == "diamond") shp = Poly(w, h, 0.5, 0, 1, 0.5, 0.5, 1, 0, 0.5);
            else if (prst == "parallelogram") shp = Poly(w, h, 0.25, 0, 1, 0, 0.75, 1, 0, 1);
            else if (prst == "trapezoid") shp = Poly(w, h, 0.25, 0, 0.75, 0, 1, 1, 0, 1);
            else if (prst == "cust") shp = CustomPath(geomEl, w, h);
            else if ((shp = PresetShape(prst, geomEl, w, h)) != null) { }
            // near-rectangles (cut or rounded corners) are drawn as rectangles; so is any other shape with words
            // on its colour, because light words with their dark backing missing cannot be read
            else if (RoundLike.Contains(prst)) { var rr = new Rectangle(); rr.RadiusX = rr.RadiusY = Math.Min(w, h) * (prst == "flowChartTerminator" ? 0.5 : 0.1667); shp = rr; }
            else if (RectLike.Contains(prst) || backsText) shp = new Rectangle();
            if (shp == null) return null;
            // a line's box may have no height or width: sized to its box it would be cut down to a hairline
            if (shp is Line && (r.Width < 1 || r.Height < 1)) return shp;
            shp.Width = w; shp.Height = h;
            return shp;
        }

        /// <summary>A preset shape's adjust value (a:avLst/a:gd name="adj" fmla="val 50000"), or the default.</summary>
        static double Adj(XElement geomEl, string name, double def)
        {
            var av = geomEl == null ? null : geomEl.Element(Ns.A + "avLst");
            if (av == null) return def;
            foreach (var gd in av.Elements(Ns.A + "gd"))
            {
                if ((string)gd.Attribute("name") != name) continue;
                var f = ((string)gd.Attribute("fmla") ?? "").Trim();
                double v;
                if (f.StartsWith("val ") && double.TryParse(f.Substring(4), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
            }
            return def;
        }

        /// <summary>Decorative preset shapes (arrows, stars, heart, cross, polygons...), after the shape definitions
        /// in the Office Open XML standard. Returns null for shapes not drawn here.</summary>
        static Shape PresetShape(string prst, XElement g, double w, double h)
        {
            double ss = Math.Min(w, h), hc = w / 2, vc = h / 2;
            Func<double, double, double, double> clamp = (v, lo, hi) => Math.Max(lo, Math.Min(hi, v));
            switch (prst)
            {
                case "rightArrow":
                case "leftArrow":
                {
                    double a1 = clamp(Adj(g, "adj1", 50000), 0, 100000), a2 = clamp(Adj(g, "adj2", 50000), 0, 100000 * w / ss);
                    double dx = ss * a2 / 100000, dy = h * a1 / 200000, x1 = w - dx;
                    var pts = new[] { 0, vc - dy, x1, vc - dy, x1, 0, w, vc, x1, h, x1, vc + dy, 0, vc + dy };
                    return Pts(prst == "leftArrow" ? MirrorX(pts, w) : pts);
                }
                case "upArrow":
                case "downArrow":
                {
                    double a1 = clamp(Adj(g, "adj1", 50000), 0, 100000), a2 = clamp(Adj(g, "adj2", 50000), 0, 100000 * h / ss);
                    double dy = ss * a2 / 100000, dx = w * a1 / 200000, y1 = h - dy;
                    var pts = new[] { hc - dx, 0, hc + dx, 0, hc + dx, y1, w, y1, hc, h, 0, y1, hc - dx, y1 };
                    return Pts(prst == "upArrow" ? MirrorY(pts, h) : pts);
                }
                case "leftRightArrow":
                {
                    double a1 = clamp(Adj(g, "adj1", 50000), 0, 100000), a2 = clamp(Adj(g, "adj2", 50000), 0, 50000 * w / ss);
                    double dx = ss * a2 / 100000, dy = h * a1 / 200000;
                    return Pts(new[] { 0, vc, dx, 0, dx, vc - dy, w - dx, vc - dy, w - dx, 0, w, vc, w - dx, h, w - dx, vc + dy, dx, vc + dy, dx, h });
                }
                case "upDownArrow":
                {
                    double a1 = clamp(Adj(g, "adj1", 50000), 0, 100000), a2 = clamp(Adj(g, "adj2", 50000), 0, 50000 * h / ss);
                    double dy = ss * a2 / 100000, dx = w * a1 / 200000;
                    return Pts(new[] { hc, 0, w, dy, hc + dx, dy, hc + dx, h - dy, w, h - dy, hc, h, 0, h - dy, hc - dx, h - dy, hc - dx, dy, 0, dy });
                }
                case "notchedRightArrow":
                {
                    double a1 = clamp(Adj(g, "adj1", 50000), 0, 100000), a2 = clamp(Adj(g, "adj2", 50000), 0, 100000 * w / ss);
                    double dx = ss * a2 / 100000, dy = h * a1 / 200000, x1 = w - dx, xn = dx * dy / Math.Max(0.01, vc);
                    return Pts(new[] { 0, vc - dy, x1, vc - dy, x1, 0, w, vc, x1, h, x1, vc + dy, 0, vc + dy, xn, vc });
                }
                case "chevron":
                case "homePlate":
                {
                    double a = clamp(Adj(g, "adj", 50000), 0, 100000 * w / ss), x1 = ss * a / 100000;
                    return prst == "chevron" ? Pts(new[] { 0, 0, w - x1, 0, w, vc, w - x1, h, 0, h, x1, vc })
                                             : Pts(new[] { 0, 0, w - x1, 0, w, vc, w - x1, h, 0, h });
                }
                case "pentagon": return Pts(new[] { hc, 0, w, h * 0.3633, w * 0.8090, h, w * 0.1910, h, 0, h * 0.3633 });
                case "hexagon":
                {
                    double x1 = ss * clamp(Adj(g, "adj", 25000), 0, 50000 * w / ss) / 100000;
                    return Pts(new[] { 0, vc, x1, 0, w - x1, 0, w, vc, w - x1, h, x1, h });
                }
                case "octagon":
                {
                    double x1 = ss * clamp(Adj(g, "adj", 29289), 0, 50000) / 100000;
                    return Pts(new[] { 0, x1, x1, 0, w - x1, 0, w, x1, w, h - x1, w - x1, h, x1, h, 0, h - x1 });
                }
                case "plus":
                {
                    double x1 = ss * clamp(Adj(g, "adj", 25000), 0, 50000) / 100000;
                    return Pts(new[] { 0, x1, x1, x1, x1, 0, w - x1, 0, w - x1, x1, w, x1, w, h - x1, w - x1, h - x1, w - x1, h, x1, h, x1, h - x1, 0, h - x1 });
                }
                case "star4": return Star(4, Adj(g, "adj", 12500), w, h);
                case "star5": return Star(5, Adj(g, "adj", 19098), w, h);
                case "star6": return Star(6, Adj(g, "adj", 28868), w, h);
                case "star7": return Star(7, Adj(g, "adj", 34601), w, h);
                case "star8": return Star(8, Adj(g, "adj", 38250), w, h);
                case "star10": return Star(10, Adj(g, "adj", 42533), w, h);
                case "star12": return Star(12, Adj(g, "adj", 37500), w, h);
                case "star16": return Star(16, Adj(g, "adj", 37500), w, h);
                case "star24": return Star(24, Adj(g, "adj", 37500), w, h);
                case "star32": return Star(32, Adj(g, "adj", 37500), w, h);
                case "lightningBolt":
                {
                    double[] p = { 8472, 0, 12860, 6080, 11050, 6797, 16577, 12007, 14767, 12877, 21600, 21600, 10012, 14915, 12222, 13987, 5022, 9705, 7602, 8382, 0, 3890 };
                    for (int i = 0; i < p.Length; i += 2) { p[i] = p[i] / 21600 * w; p[i + 1] = p[i + 1] / 21600 * h; }
                    return Pts(p);
                }
                case "heart":
                {
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open())
                    {
                        double dx1 = w * 49 / 48, dx2 = w * 10 / 48, y1 = -h / 3;
                        ctx.BeginFigure(new Point(hc, h / 4), true, true);
                        ctx.BezierTo(new Point(hc + dx2, y1), new Point(hc + dx1, h / 4), new Point(hc, h), true, true);
                        ctx.BezierTo(new Point(hc - dx1, h / 4), new Point(hc - dx2, y1), new Point(hc, h / 4), true, true);
                    }
                    return PathOf(geo);
                }
                case "donut":
                {
                    double dr = ss * clamp(Adj(g, "adj", 25000), 0, 50000) / 100000;
                    var gg = new GeometryGroup { FillRule = FillRule.EvenOdd };
                    gg.Children.Add(new EllipseGeometry(new Point(hc, vc), hc, vc));
                    if (hc - dr > 0 && vc - dr > 0) gg.Children.Add(new EllipseGeometry(new Point(hc, vc), hc - dr, vc - dr));
                    return PathOf(gg);
                }
                case "can":
                {
                    double y1 = ss * clamp(Adj(g, "adj", 25000), 0, 50000 * h / ss) / 200000;
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open())
                    {
                        var rad = new Size(hc, Math.Max(0.01, y1));
                        ctx.BeginFigure(new Point(0, y1), true, true);
                        ctx.LineTo(new Point(0, h - y1), true, true);
                        ctx.ArcTo(new Point(w, h - y1), rad, 0, false, SweepDirection.Counterclockwise, true, true);
                        ctx.LineTo(new Point(w, y1), true, true);
                        ctx.ArcTo(new Point(0, y1), rad, 0, false, SweepDirection.Counterclockwise, true, true);
                        // the lid's front edge
                        ctx.BeginFigure(new Point(0, y1), false, false);
                        ctx.ArcTo(new Point(w, y1), rad, 0, false, SweepDirection.Counterclockwise, true, true);
                    }
                    return PathOf(geo);
                }
                case "flowChartDecision": return Pts(new[] { hc, 0, w, vc, hc, h, 0, vc });
                case "flowChartData": return Pts(new[] { w * 0.2, 0, w, 0, w * 0.8, h, 0, h });
                case "wedgeEllipseCallout":
                case "wedgeRectCallout":
                case "wedgeRoundRectCallout":
                {
                    // the bubble and its pointer (adj1/adj2 = where the tip is, from the centre)
                    double tx = hc + w * Adj(g, "adj1", -20833) / 100000, ty = vc + h * Adj(g, "adj2", 62500) / 100000;
                    var gg = new GeometryGroup { FillRule = FillRule.Nonzero };
                    if (prst == "wedgeEllipseCallout") gg.Children.Add(new EllipseGeometry(new Point(hc, vc), hc, vc));
                    else gg.Children.Add(new RectangleGeometry(new Rect(0, 0, w, h), prst == "wedgeRectCallout" ? 0 : ss * 0.1667, prst == "wedgeRectCallout" ? 0 : ss * 0.1667));
                    double ang = Math.Atan2(ty - vc, tx - hc), spread = 0.18;
                    var tail = new StreamGeometry();
                    using (var ctx = tail.Open())
                    {
                        ctx.BeginFigure(new Point(hc + Math.Cos(ang - spread) * hc * 0.7, vc + Math.Sin(ang - spread) * vc * 0.7), true, true);
                        ctx.LineTo(new Point(tx, ty), true, true);
                        ctx.LineTo(new Point(hc + Math.Cos(ang + spread) * hc * 0.7, vc + Math.Sin(ang + spread) * vc * 0.7), true, true);
                    }
                    gg.Children.Add(tail);
                    return PathOf(new CombinedGeometry(GeometryCombineMode.Union, gg.Children[0], tail));
                }
            }
            return null;
        }

        static double[] MirrorX(double[] p, double w) { var q = (double[])p.Clone(); for (int i = 0; i < q.Length; i += 2) q[i] = w - q[i]; return q; }
        static double[] MirrorY(double[] p, double h) { var q = (double[])p.Clone(); for (int i = 1; i < q.Length; i += 2) q[i] = h - q[i]; return q; }
        static Shape Pts(double[] p)
        {
            var poly = new Polygon { Stretch = Stretch.None };
            for (int i = 0; i + 1 < p.Length; i += 2) poly.Points.Add(new Point(p[i], p[i + 1]));
            return poly;
        }
        static Shape PathOf(Geometry geo) { if (geo.CanFreeze) geo.Freeze(); return new System.Windows.Shapes.Path { Data = geo, Stretch = Stretch.None }; }

        /// <summary>An n-pointed star filling the box; adj = inner radius as a share of the outer (50000 = half).</summary>
        static Shape Star(int n, double adj, double w, double h)
        {
            double inner = Math.Max(0.01, Math.Min(1, adj / 50000));
            var raw = new List<Point>();
            for (int i = 0; i < n * 2; i++)
            {
                double ang = -Math.PI / 2 + i * Math.PI / n, rr = i % 2 == 0 ? 1 : inner;
                raw.Add(new Point(Math.Cos(ang) * rr, Math.Sin(ang) * rr));
            }
            // stretched so the points touch the edges of the box, as PowerPoint draws it
            double x0 = raw.Min(p => p.X), x1 = raw.Max(p => p.X), y0 = raw.Min(p => p.Y), y1 = raw.Max(p => p.Y);
            var poly = new Polygon { Stretch = Stretch.None };
            foreach (var p in raw) poly.Points.Add(new Point((p.X - x0) / (x1 - x0) * w, (p.Y - y0) / (y1 - y0) * h));
            return poly;
        }

        /// <summary>A line or connector with arrowheads (a:headEnd at the start, a:tailEnd at the end).</summary>
        static Shape ArrowLine(Rect r, XElement ln, double lw)
        {
            var head = ln.Element(Ns.A + "headEnd"); var tail = ln.Element(Ns.A + "tailEnd");
            string ht = head == null ? "none" : (string)head.Attribute("type") ?? "none", tt = tail == null ? "none" : (string)tail.Attribute("type") ?? "none";
            if (ht == "none" && tt == "none") return null;
            var a = new Point(0, 0); var b = new Point(r.Width, r.Height);
            double len = Math.Sqrt(r.Width * r.Width + r.Height * r.Height);
            if (len < 0.5) return null;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                Point s = a, e = b;
                if (ht != "none") s = End(ctx, b, a, head, ht, lw, len);
                if (tt != "none") e = End(ctx, a, b, tail, tt, lw, len);
                ctx.BeginFigure(s, false, false);
                ctx.LineTo(e, true, false);
            }
            geo.Freeze();
            // not sized to its box: arrowheads reach past a level or upright line's (empty) box
            return new System.Windows.Shapes.Path { Data = geo, Stretch = Stretch.None, Tag = "arrow-line", StrokeLineJoin = PenLineJoin.Miter };
        }

        /// <summary>Draws one arrowhead with its tip at "tip", pointing away from "from"; returns where the line should stop.</summary>
        static Point End(StreamGeometryContext ctx, Point from, Point tip, XElement spec, string type, double lw, double len)
        {
            Func<string, double> size = v => v == "sm" ? 2 : v == "lg" ? 5 : 3;
            double hw = size((string)spec.Attribute("w")) * Math.Max(lw, 1.5) / 2, hl = size((string)spec.Attribute("len")) * Math.Max(lw, 1.5);
            hl = Math.Min(hl, len * 0.45);
            double ux = (tip.X - from.X) / len, uy = (tip.Y - from.Y) / len, px = -uy, py = ux;
            Func<double, double, Point> at = (back, side) => new Point(tip.X - ux * back + px * side, tip.Y - uy * back + py * side);
            switch (type)
            {
                case "arrow":
                    ctx.BeginFigure(at(hl, hw), false, false);
                    ctx.LineTo(tip, true, true);
                    ctx.LineTo(at(hl, -hw), true, true);
                    return tip;
                case "oval":
                    ctx.BeginFigure(at(0, hw), true, true);
                    ctx.ArcTo(at(0, -hw), new Size(hw, hw), 0, false, SweepDirection.Clockwise, true, true);
                    ctx.ArcTo(at(0, hw), new Size(hw, hw), 0, false, SweepDirection.Clockwise, true, true);
                    return tip;
                case "diamond":
                    ctx.BeginFigure(at(-hl / 2, 0), true, true);
                    ctx.LineTo(at(0, hw), true, true);
                    ctx.LineTo(at(hl / 2, 0), true, true);
                    ctx.LineTo(at(0, -hw), true, true);
                    return tip;
                case "stealth":
                    ctx.BeginFigure(tip, true, true);
                    ctx.LineTo(at(hl, hw), true, true);
                    ctx.LineTo(at(hl * 0.6, 0), true, true);
                    ctx.LineTo(at(hl, -hw), true, true);
                    return at(hl * 0.6, 0);
                default: // triangle
                    ctx.BeginFigure(tip, true, true);
                    ctx.LineTo(at(hl, hw), true, true);
                    ctx.LineTo(at(hl, -hw), true, true);
                    return at(hl * 0.5, 0);
            }
        }

        static Shape Poly(double w, double h, params double[] pts)
        {
            var poly = new Polygon { Stretch = Stretch.None };
            for (int i = 0; i + 1 < pts.Length; i += 2) poly.Points.Add(new Point(pts[i] * w, pts[i + 1] * h));
            return poly;
        }

        /// <summary>Freeform shapes (custGeom): moveTo / lnTo / curves / close. Arcs are drawn as straight lines.</summary>
        static Shape CustomPath(XElement custGeom, double w, double h)
        {
            var pathLst = custGeom.Element(Ns.A + "pathLst");
            if (pathLst == null) return null;
            var geo = new StreamGeometry { FillRule = FillRule.EvenOdd };
            bool any = false;
            using (var ctx = geo.Open())
            {
                foreach (var path in pathLst.Elements(Ns.A + "path"))
                {
                    double pw = L(path, "w", 0), ph = L(path, "h", 0);
                    double kx = pw > 0 ? w / pw : 1.0 / Emu, ky = ph > 0 ? h / ph : 1.0 / Emu;
                    bool open = false;
                    Point last = new Point(0, 0);
                    Func<XElement, Point> pt = e => new Point(L(e, "x", 0) * kx, L(e, "y", 0) * ky);
                    foreach (var cmd in path.Elements())
                    {
                        var pts = cmd.Elements(Ns.A + "pt").Select(pt).ToList();
                        switch (cmd.Name.LocalName)
                        {
                            case "moveTo":
                                if (pts.Count > 0) { ctx.BeginFigure(pts[0], true, false); open = true; last = pts[0]; any = true; }
                                break;
                            case "lnTo":
                                if (open && pts.Count > 0) { ctx.LineTo(pts[0], true, false); last = pts[0]; }
                                break;
                            case "cubicBezTo":
                                if (open && pts.Count >= 3) { ctx.BezierTo(pts[0], pts[1], pts[2], true, false); last = pts[2]; }
                                break;
                            case "quadBezTo":
                                if (open && pts.Count >= 2) { ctx.QuadraticBezierTo(pts[0], pts[1], true, false); last = pts[1]; }
                                break;
                            case "close":
                                open = false;
                                break;
                        }
                    }
                }
            }
            if (!any) return null;
            geo.Freeze();
            return new System.Windows.Shapes.Path { Data = geo, Stretch = Stretch.None };
        }

        DropShadowEffect EffectFrom(XElement effectLst, Ctx c)
        {
            var sh = effectLst.Element(Ns.A + "outerShdw");
            if (sh != null)
            {
                var col = ColorOf(sh, c, null) ?? Color.FromArgb(160, 0, 0, 0);
                var fx = new DropShadowEffect
                {
                    Color = Color.FromRgb(col.R, col.G, col.B), Opacity = col.A / 255.0,
                    // capped: a huge blur takes seconds to draw on simple graphics drivers
                    BlurRadius = Math.Min(40, L(sh, "blurRad", 38100) / Emu * 1.5),
                    ShadowDepth = Math.Min(40, L(sh, "dist", 38100) / Emu),
                    Direction = 360 - L(sh, "dir", 2700000) / 60000.0,
                };
                fx.Freeze();
                return fx;
            }
            var glow = effectLst.Element(Ns.A + "glow");
            if (glow != null)
            {
                var col = ColorOf(glow, c, null) ?? Colors.Black;
                var fx = new DropShadowEffect { Color = Color.FromRgb(col.R, col.G, col.B), Opacity = Math.Min(1, col.A / 255.0 + 0.2), ShadowDepth = 0, BlurRadius = Math.Min(40, L(glow, "rad", 63500) / Emu * 2) };
                fx.Freeze();
                return fx;
            }
            return null;
        }

        static bool HasFillSpec(XElement e)
        {
            return e.Element(Ns.A + "solidFill") != null || e.Element(Ns.A + "gradFill") != null || e.Element(Ns.A + "blipFill") != null
                || e.Element(Ns.A + "noFill") != null || e.Element(Ns.A + "pattFill") != null || e.Element(Ns.A + "grpFill") != null;
        }

        void DrawPicture(Canvas canvas, XElement pic, string part, Ctx c, bool skipPh, Xf xf)
        {
            var ph = PhOf(pic);
            if (ph != null && skipPh) return;
            var chain = Chain(pic, c, part == c.SlidePart);
            var xfrm = XfrmOf(chain);
            if (xfrm == null) return;
            var r = Place(xfrm, xf);
            var blipFill = pic.Element(Ns.P + "blipFill");
            if (blipFill == null) return;
            var blip = blipFill.Element(Ns.A + "blip");
            if (blip == null) return;
            var src = pkg.Image(pkg.RelTarget(part, (string)blip.Attribute(Ns.R + "embed")), imagePx);
            if (src == null) return;
            var srcRect = blipFill.Element(Ns.A + "srcRect");
            src = Crop(Recolor(src, blip, c), srcRect);
            double alpha = AlphaOf(blip);

            // Where the picture sits inside its frame: a negative crop (picture made smaller inside its frame)
            // or a "stretch" inset leaves empty space around it. 0..1 of the frame.
            var inner = new Rect(0, 0, 1, 1);
            if (srcRect != null)
            {
                double l = L(srcRect, "l", 0) / 100000.0, t = L(srcRect, "t", 0) / 100000.0, rr = L(srcRect, "r", 0) / 100000.0, b = L(srcRect, "b", 0) / 100000.0;
                if ((l < 0 || t < 0 || rr < 0 || b < 0) && 1 - l - rr > 0.001 && 1 - t - b > 0.001)
                    inner = new Rect(Math.Max(0, -l) / (1 - l - rr), Math.Max(0, -t) / (1 - t - b),
                        (1 - Math.Max(0, l) - Math.Max(0, rr)) / (1 - l - rr), (1 - Math.Max(0, t) - Math.Max(0, b)) / (1 - t - b));
            }
            var stretchEl = blipFill.Element(Ns.A + "stretch");
            var fillRect = stretchEl == null ? null : stretchEl.Element(Ns.A + "fillRect");
            if (fillRect != null)
            {
                double l = L(fillRect, "l", 0) / 100000.0, t = L(fillRect, "t", 0) / 100000.0, rr = L(fillRect, "r", 0) / 100000.0, b = L(fillRect, "b", 0) / 100000.0;
                if ((l != 0 || t != 0 || rr != 0 || b != 0) && 1 - l - rr > 0.001 && 1 - t - b > 0.001)
                    inner = new Rect(l + inner.X * (1 - l - rr), t + inner.Y * (1 - t - b), inner.Width * (1 - l - rr), inner.Height * (1 - t - b));
            }

            // the picture's shape (oval, rounded, ...) and its border
            XElement geom = null, ln = null;
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                var spPr = SpPr(chain[i]);
                if (spPr == null) continue;
                if (geom == null) geom = spPr.Element(Ns.A + "prstGeom") ?? spPr.Element(Ns.A + "custGeom");
                if (ln == null && spPr.Element(Ns.A + "ln") != null && HasFillSpec(spPr.Element(Ns.A + "ln"))) ln = spPr.Element(Ns.A + "ln");
            }
            string prst = geom == null ? "rect" : geom.Name.LocalName == "custGeom" ? "cust" : ((string)geom.Attribute("prst") ?? "rect");
            Brush border = ln != null && ln.Element(Ns.A + "noFill") == null ? FillBrush(ln, c, part, null) : null;
            double borderW = ln == null ? 0 : Math.Max(0.5, L(ln, "w", 9525) / Emu);

            FrameworkElement img;
            Shape clip = prst == "rect" ? null : MakeGeometry(geom, r, false, false);
            if (clip != null && !(clip is Rectangle && ((Rectangle)clip).RadiusX == 0))
            {
                // the picture fills the shape (cut to an oval, a rounded box, a star...)
                var ib = new ImageBrush(src) { Stretch = Stretch.Fill, Viewport = inner, ViewportUnits = BrushMappingMode.RelativeToBoundingBox, Opacity = alpha };
                RenderOptions.SetBitmapScalingMode(ib, BitmapScalingMode.HighQuality);
                clip.Fill = Frozen(ib);
                img = clip;
                alpha = 1;
            }
            else if (inner != new Rect(0, 0, 1, 1))
            {
                var holder = new Canvas { Width = r.Width, Height = r.Height };
                var inPic = new Image { Source = src, Stretch = Stretch.Fill, Width = r.Width * inner.Width, Height = r.Height * inner.Height };
                RenderOptions.SetBitmapScalingMode(inPic, BitmapScalingMode.HighQuality);
                Canvas.SetLeft(inPic, r.Width * inner.X); Canvas.SetTop(inPic, r.Height * inner.Y);
                holder.Children.Add(inPic);
                img = holder;
                // a picture's own fill shows in the empty space (e.g. black bars around a letterboxed photo)
                var own = SpPr(chain[chain.Count - 1]);
                var bgFill = own != null && HasFillSpec(own) ? FillBrush(own, c, part, null) : null;
                if (bgFill != null) holder.Background = bgFill;
            }
            else
            {
                var plain = new Image { Source = src, Stretch = Stretch.Fill, Width = r.Width, Height = r.Height };
                RenderOptions.SetBitmapScalingMode(plain, BitmapScalingMode.HighQuality);
                img = plain;
            }
            if (alpha < 1) img.Opacity = alpha;
            Position(img, r, xfrm, false, xf);
            canvas.Children.Add(img);
            var shade = LumOverlay(blip, r); // picture darkened/brightened in PowerPoint
            if (shade != null)
            {
                if (clip != null && img == clip) { var m = MakeGeometry(geom, r, false, false); m.Fill = shade.Fill; m.Opacity = shade.Opacity; Canvas.SetLeft(m, r.X); Canvas.SetTop(m, r.Y); shade = null; m.RenderTransform = img.RenderTransform; canvas.Children.Add(m); }
                else { if (img.RenderTransform != null) shade.RenderTransform = img.RenderTransform; canvas.Children.Add(shade); }
            }
            if (border != null)
            {
                // PowerPoint centres a picture border on the edge of the picture
                bool inset = clip == null || clip is Rectangle || clip is Ellipse;
                var br = inset ? new Rect(r.X - borderW / 2, r.Y - borderW / 2, r.Width + borderW, r.Height + borderW) : r;
                var edge = clip == null ? new Rectangle { Width = br.Width, Height = br.Height } : MakeGeometry(geom, br, false, false);
                if (edge != null)
                {
                    edge.Fill = null; edge.Stroke = border; edge.StrokeThickness = borderW;
                    Position(edge, br, xfrm, false, xf);
                    canvas.Children.Add(edge);
                }
            }
        }


        // Recoloured pictures are kept per decoded picture (and go when it does).
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, Dictionary<string, BitmapSource>> recolored =
            new System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, Dictionary<string, BitmapSource>>();

        /// <summary>Picture > Color in PowerPoint: grayscale, black and white, duotone ("washout" tints),
        /// "set transparent colour", and contrast. Brightness is drawn as a layer on top (LumOverlay).</summary>
        BitmapSource Recolor(BitmapSource src, XElement blip, Ctx c)
        {
            bool gray = blip.Element(Ns.A + "grayscl") != null;
            var bi = blip.Element(Ns.A + "biLevel");
            var duo = blip.Element(Ns.A + "duotone");
            var chg = blip.Element(Ns.A + "clrChange");
            var lum = blip.Element(Ns.A + "lum");
            double contrast = lum == null ? 0 : Math.Max(-1, Math.Min(0.99, L(lum, "contrast", 0) / 100000.0));
            Color? d1 = null, d2 = null, from = null, to = null;
            if (duo != null)
            {
                var cols = duo.Elements().Select(e => ColorOf(new XElement("x", e), c, null)).Where(x => x.HasValue).ToList();
                if (cols.Count >= 2) { d1 = cols[0]; d2 = cols[1]; }
            }
            if (chg != null) { from = ColorOf(chg.Element(Ns.A + "clrFrom"), c, null); to = ColorOf(chg.Element(Ns.A + "clrTo"), c, null); }
            if (!gray && bi == null && !d1.HasValue && !from.HasValue && Math.Abs(contrast) < 0.005) return src;
            string key = (gray ? "g" : "") + (bi != null ? "b" + L(bi, "thresh", 50000) : "") + (d1.HasValue ? "d" + d1 + d2 : "") + (from.HasValue ? "c" + from + (to ?? Colors.Transparent) : "") + "k" + contrast.ToString("F3", CultureInfo.InvariantCulture);
            Dictionary<string, BitmapSource> done;
            lock (recolored)
            {
                done = recolored.GetOrCreateValue(src);
                BitmapSource hit;
                if (done.TryGetValue(key, out hit)) return hit;
            }
            try
            {
                var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight, stride = w * 4;
                if ((long)w * h > 40000000) return src;
                var px = new byte[stride * h];
                conv.CopyPixels(px, stride, 0);
                double thresh = bi == null ? 0 : L(bi, "thresh", 50000) / 100000.0;
                double k = contrast >= 0 ? 1 / (1 - contrast) : 1 + contrast;
                for (int i = 0; i < px.Length; i += 4)
                {
                    double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0;
                    if (from.HasValue && Math.Abs(px[i + 2] - from.Value.R) <= 2 && Math.Abs(px[i + 1] - from.Value.G) <= 2 && Math.Abs(px[i] - from.Value.B) <= 2)
                    {
                        var t2 = to ?? Color.FromArgb(0, from.Value.R, from.Value.G, from.Value.B);
                        px[i + 3] = (byte)(px[i + 3] * t2.A / 255);
                        r = t2.R / 255.0; g = t2.G / 255.0; b = t2.B / 255.0;
                    }
                    if (Math.Abs(contrast) >= 0.005) { r = Clamp((r - 0.5) * k + 0.5); g = Clamp((g - 0.5) * k + 0.5); b = Clamp((b - 0.5) * k + 0.5); }
                    double y = 0.299 * r + 0.587 * g + 0.114 * b;
                    if (gray) r = g = b = y;
                    if (bi != null) r = g = b = y >= thresh ? 1 : 0;
                    if (d1.HasValue)
                    {
                        r = (d1.Value.R + (d2.Value.R - d1.Value.R) * y) / 255.0;
                        g = (d1.Value.G + (d2.Value.G - d1.Value.G) * y) / 255.0;
                        b = (d1.Value.B + (d2.Value.B - d1.Value.B) * y) / 255.0;
                    }
                    px[i] = B(b); px[i + 1] = B(g); px[i + 2] = B(r);
                }
                var outBmp = BitmapSource.Create(w, h, src.DpiX, src.DpiY, PixelFormats.Bgra32, null, px, stride);
                outBmp.Freeze();
                lock (recolored) done[key] = outBmp;
                return outBmp;
            }
            catch { return src; }
        }

        static double AlphaOf(XElement blip)
        {
            var am = blip.Element(Ns.A + "alphaModFix");
            return am != null ? L(am, "amt", 100000) / 100000.0 : 1;
        }

        static BitmapSource Crop(BitmapSource src, XElement srcRect)
        {
            if (srcRect == null) return src;
            double l = L(srcRect, "l", 0) / 100000.0, t = L(srcRect, "t", 0) / 100000.0;
            double rr = L(srcRect, "r", 0) / 100000.0, b = L(srcRect, "b", 0) / 100000.0;
            if (l == 0 && t == 0 && rr == 0 && b == 0) return src;
            int w = src.PixelWidth, h = src.PixelHeight;
            int x = (int)Math.Round(Math.Max(0, l) * w), y = (int)Math.Round(Math.Max(0, t) * h);
            int cw = (int)Math.Round(w * (1 - Math.Max(0, l) - Math.Max(0, rr))), ch = (int)Math.Round(h * (1 - Math.Max(0, t) - Math.Max(0, b)));
            cw = Math.Min(cw, w - x); ch = Math.Min(ch, h - y); // rounding must not undo the crop
            if (cw <= 0 || ch <= 0) return src;
            try { var cb = new CroppedBitmap(src, new Int32Rect(x, y, cw, ch)); cb.Freeze(); return cb; }
            catch { return src; }
        }

        // ---- text

        class PProps
        {
            public string Algn = "l";
            public double MarL, Indent;
            public double? LnPct, LnPts, BefPct, BefPts, AftPct, AftPts;
            public string Bullet; // null = none, "#" = automatic numbering (AutoNum says which kind)
            public XElement AutoNum;
            public XElement BuColor;
            public double BuSzPct = 1.0;
            public string BuFont;
            public RProps Def = new RProps();
        }

        class RProps
        {
            public double Size = 18;
            public bool Bold, Italic, Underline, Strike, Caps, SmallCaps;
            public Brush Fill;
            public string Font;
            public string Sym; // a:sym typeface, used for symbol-font characters
            public DropShadowEffect Shadow;
            public bool NoFill;
            public int Baseline;   // superscript (>0) / subscript (<0), in 1000ths of a percent
            public Color? Highlight;
            public Color? Outline; // text outline (a:ln on the run), drawn as a tight halo
            public double OutlineW;
        }

        void ApplyLevel(PProps pp, XElement lvl, Ctx c, string part)
        {
            if (lvl == null) return;
            string a = (string)lvl.Attribute("algn"); if (a != null) pp.Algn = a;
            if (lvl.Attribute("marL") != null) pp.MarL = L(lvl, "marL", 0) / Emu;
            if (lvl.Attribute("indent") != null) pp.Indent = L(lvl, "indent", 0) / Emu;
            ReadSpacing(lvl.Element(Ns.A + "lnSpc"), ref pp.LnPct, ref pp.LnPts);
            ReadSpacing(lvl.Element(Ns.A + "spcBef"), ref pp.BefPct, ref pp.BefPts);
            ReadSpacing(lvl.Element(Ns.A + "spcAft"), ref pp.AftPct, ref pp.AftPts);
            if (lvl.Element(Ns.A + "buNone") != null) pp.Bullet = null;
            var bc = lvl.Element(Ns.A + "buChar");
            if (bc != null) pp.Bullet = (string)bc.Attribute("char") ?? "•";
            if (lvl.Element(Ns.A + "buAutoNum") != null) { pp.Bullet = "#"; pp.AutoNum = lvl.Element(Ns.A + "buAutoNum"); }
            if (lvl.Element(Ns.A + "buClr") != null) pp.BuColor = lvl.Element(Ns.A + "buClr");
            if (lvl.Element(Ns.A + "buSzPct") != null) pp.BuSzPct = L(lvl.Element(Ns.A + "buSzPct"), "val", 100000) / 100000.0;
            var bf = lvl.Element(Ns.A + "buFont");
            if (bf != null && !string.IsNullOrEmpty((string)bf.Attribute("typeface"))) pp.BuFont = (string)bf.Attribute("typeface");
            if (lvl.Element(Ns.A + "buFontTx") != null) pp.BuFont = null;
            ApplyRun(pp.Def, lvl.Element(Ns.A + "defRPr"), c, part);
        }

        static void ReadSpacing(XElement e, ref double? pct, ref double? pts)
        {
            if (e == null) return;
            var p = e.Element(Ns.A + "spcPct"); var s = e.Element(Ns.A + "spcPts");
            if (p != null) { pct = L(p, "val", 100000) / 100000.0; pts = null; }
            else if (s != null) { pts = L(s, "val", 0) / 100.0; pct = null; }
        }

        void ApplyRun(RProps rp, XElement r, Ctx c, string part)
        {
            if (r == null) return;
            if (r.Attribute("sz") != null) rp.Size = L(r, "sz", 1800) / 100.0;
            if (r.Attribute("b") != null) rp.Bold = Bool(r, "b");
            if (r.Attribute("i") != null) rp.Italic = Bool(r, "i");
            if (r.Attribute("u") != null) rp.Underline = (string)r.Attribute("u") != "none";
            if (r.Attribute("strike") != null) rp.Strike = (string)r.Attribute("strike") != "noStrike";
            if (r.Attribute("cap") != null) { string cap = (string)r.Attribute("cap"); rp.Caps = cap == "all"; rp.SmallCaps = cap == "small"; }
            if (r.Attribute("baseline") != null) rp.Baseline = (int)Math.Max(-100000, Math.Min(100000, L(r, "baseline", 0)));
            var hl = ColorOf(r.Element(Ns.A + "highlight"), c, null);
            if (hl.HasValue) rp.Highlight = hl;
            if (r.Element(Ns.A + "noFill") != null) { rp.NoFill = true; rp.Fill = null; }
            var f = FillBrush(r, c, part, null);
            if (f != null) { rp.Fill = f; rp.NoFill = false; }
            var latin = r.Element(Ns.A + "latin");
            if (latin != null && !string.IsNullOrEmpty((string)latin.Attribute("typeface"))) rp.Font = (string)latin.Attribute("typeface");
            var symEl = r.Element(Ns.A + "sym");
            if (symEl != null && !string.IsNullOrEmpty((string)symEl.Attribute("typeface"))) rp.Sym = (string)symEl.Attribute("typeface");
            var eff = r.Element(Ns.A + "effectLst");
            if (eff != null) rp.Shadow = EffectFrom(eff, c); // an empty effect list switches shadows off
            var ln = r.Element(Ns.A + "ln");
            if (ln != null)
            {
                if (ln.Element(Ns.A + "noFill") != null) rp.Outline = null;
                else
                {
                    var oc = ColorOf(ln.Element(Ns.A + "solidFill"), c, null);
                    if (oc.HasValue) { rp.Outline = oc; rp.OutlineW = L(ln, "w", 12700) / Emu; }
                }
            }
        }

        RProps CloneR(RProps a)
        {
            return new RProps { Size = a.Size, Bold = a.Bold, Italic = a.Italic, Underline = a.Underline, Strike = a.Strike, Caps = a.Caps, SmallCaps = a.SmallCaps, Fill = a.Fill, Font = a.Font, Sym = a.Sym, Shadow = a.Shadow, NoFill = a.NoFill, Outline = a.Outline, OutlineW = a.OutlineW, Baseline = a.Baseline, Highlight = a.Highlight };
        }

        /// <summary>The list of level-style containers to apply, low to high priority.</summary>
        List<XElement> StyleSources(XElement sp, List<XElement> chain, Ctx c)
        {
            var src = new List<XElement>();
            // placeholder type: the first one that states it (a slide's <p:ph idx="1"/> often doesn't)
            string t = null;
            bool isPh = false;
            foreach (var s in chain)
            {
                var ph = PhOf(s);
                if (ph == null) continue;
                isPh = true;
                if (t == null && ph.Attribute("type") != null) t = (string)ph.Attribute("type");
            }
            if (isPh && c.Master != null)
            {
                var tx = c.Master.Element(Ns.P + "txStyles");
                string nt = NormType(t ?? "body");
                if (tx != null)
                {
                    if (nt == "title") src.Add(tx.Element(Ns.P + "titleStyle"));
                    else if (nt == "body") src.Add(tx.Element(Ns.P + "bodyStyle"));
                    else src.Add(tx.Element(Ns.P + "otherStyle"));
                }
                else src.Add(null);
            }
            else
            {
                src.Add(defaultTextStyle);
            }
            foreach (var s in chain)
            {
                var tb = s.Element(Ns.P + "txBody");
                if (tb != null) src.Add(tb.Element(Ns.A + "lstStyle"));
            }
            return src;
        }

        static XElement Level(XElement container, int lvl)
        {
            if (container == null) return null;
            return container.Element(Ns.A + ("lvl" + (lvl + 1) + "pPr"));
        }

        XElement MergedBodyPr(List<XElement> chain)
        {
            var merged = new XElement(Ns.A + "bodyPr");
            foreach (var s in chain)
            {
                var tb = s.Element(Ns.P + "txBody");
                var bp = tb == null ? null : tb.Element(Ns.A + "bodyPr");
                if (bp == null) continue;
                foreach (var at in bp.Attributes()) merged.SetAttributeValue(at.Name, at.Value);
                var fit = bp.Elements().FirstOrDefault(e => e.Name == Ns.A + "normAutofit" || e.Name == Ns.A + "noAutofit" || e.Name == Ns.A + "spAutoFit");
                if (fit != null)
                {
                    merged.Elements().Where(e => e.Name == Ns.A + "normAutofit" || e.Name == Ns.A + "noAutofit" || e.Name == Ns.A + "spAutoFit").Remove();
                    merged.Add(new XElement(fit));
                }
            }
            return merged;
        }

        FrameworkElement BuildText(XElement sp, List<XElement> chain, Ctx c, Rect box, string part)
        {
            var body = sp.Element(Ns.P + "txBody");
            var bodyPr = MergedBodyPr(chain);
            // Vertical text: laid out in a box turned a quarter turn, then turned back onto the slide.
            string vert = (string)bodyPr.Attribute("vert") ?? "horz";
            double turn = vert == "vert" || vert == "eaVert" ? 90 : vert == "vert270" || vert == "mongolianVert" ? 270 : 0;
            bool stacked = vert == "wordArtVert" || vert == "wordArtVertRtl";
            Rect outer = box;
            if (turn != 0) box = new Rect(0, 0, box.Height, box.Width);
            double lIns = L(bodyPr, "lIns", 91440) / Emu, rIns = L(bodyPr, "rIns", 91440) / Emu;
            double tIns = L(bodyPr, "tIns", 45720) / Emu, bIns = L(bodyPr, "bIns", 45720) / Emu;
            string anchor = (string)bodyPr.Attribute("anchor") ?? "t";
            bool wrap = (string)bodyPr.Attribute("wrap") != "none" && !stacked;
            double fontScale = 1, lnReduce = 0;
            var norm = bodyPr.Element(Ns.A + "normAutofit");
            if (norm != null)
            {
                fontScale = L(norm, "fontScale", 100000) / 100000.0;
                lnReduce = L(norm, "lnSpcReduction", 0) / 100000.0;
            }
            double innerW = Math.Max(1, box.Width - lIns - rIns);
            double innerH = Math.Max(1, box.Height - tIns - bIns);

            var sources = StyleSources(sp, chain, c);

            // default text color from the shape's style (fontRef)
            Brush styleColor = null;
            string styleFont = null;
            var style = sp.Element(Ns.P + "style");
            if (style != null && style.Element(Ns.A + "fontRef") != null)
            {
                var fr = style.Element(Ns.A + "fontRef");
                var col = ColorOf(fr, c, null);
                if (col.HasValue) styleColor = Frozen(new SolidColorBrush(col.Value));
                string idx = (string)fr.Attribute("idx");
                if (idx == "major") styleFont = "+mj-lt"; else if (idx == "minor") styleFont = "+mn-lt";
            }

            bool anyEffect = false;
            string blockAlgn = null; // how the first paragraph is aligned (decides which way unwrapped text may overhang)
            Func<double, StackPanel> build = scale =>
            {
                var stack = new StackPanel();
                if (stacked) stack.Orientation = Orientation.Horizontal; // vertical WordArt: one column per paragraph
                if (stacked && vert == "wordArtVertRtl") stack.FlowDirection = FlowDirection.RightToLeft;
                if (wrap) stack.Width = innerW;
                var numbering = new AutoNumbers();
                bool first = true;
                foreach (var p in body.Elements(Ns.A + "p"))
                {
                    var pPr = p.Element(Ns.A + "pPr");
                    int lvl = pPr != null ? (int)Math.Max(0, Math.Min(8, L(pPr, "lvl", 0))) : 0;
                    var pp = new PProps();
                    for (int si = 0; si < sources.Count; si++)
                    {
                        var srcEl = sources[si];
                        if (srcEl != null)
                        {
                            ApplyLevel(pp, srcEl.Element(Ns.A + "defPPr"), c, part);
                            ApplyLevel(pp, Level(srcEl, lvl), c, part);
                        }
                        // the shape style's text color/font sits above the master styles, below the shape's own
                        if (si == 0)
                        {
                            if (styleColor != null) pp.Def.Fill = styleColor;
                            if (styleFont != null) pp.Def.Font = styleFont;
                        }
                    }
                    ApplyLevel(pp, pPr, c, part);
                    if (blockAlgn == null) blockAlgn = pp.Algn;
                    string autoText = numbering.Next(lvl, pp.Bullet == "#" ? pp.AutoNum : null, ParaHasText(p));
                    // A bullet hangs to the left of its text, so wrapped lines line up under the words, not the bullet.
                    bool hang = wrap;
                    TextBlock bullet, unused;
                    var tb = Paragraph(p, pp, c, part, scale, lnReduce, autoText, first, hang, stacked, out bullet);
                    if (bullet != null)
                    {
                        bullet.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        if (bullet.DesiredSize.Width - bullet.Margin.Left > -pp.Indent)
                        {
                            // the bullet ("10.") is wider than its space: keep it in the line, as before
                            hang = false;
                            tb = Paragraph(p, pp, c, part, scale, lnReduce, autoText, first, false, stacked, out bullet);
                        }
                    }
                    tb.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
                    if (tb.Effect != null) anyEffect = true;
                    var ol = tb.Tag as OutlineInfo;
                    FrameworkElement para = tb;
                    if (ol != null)
                    {
                        // Outlined text (common on photo backgrounds): the same paragraph in the outline color,
                        // drawn 8 times around the text, gives a crisp solid edge like PowerPoint's.
                        var g = new Grid();
                        var brush = Frozen(new SolidColorBrush(ol.Color));
                        double d = ol.Width / 2 + 0.25;
                        for (int k = 0; k < 8; k++)
                        {
                            var copy = Paragraph(p, pp, c, part, scale, lnReduce, autoText, first, hang, stacked, out unused);
                            copy.TextWrapping = tb.TextWrapping;
                            copy.Tag = null; copy.Effect = k == 0 ? tb.Effect : null; // the shadow goes under the outline
                            foreach (var inl in copy.Inlines)
                            {
                                // only the runs that have an outline get one, each in its own colour
                                var oi = inl.Tag as OutlineInfo;
                                inl.Foreground = oi == null ? Brushes.Transparent : oi.Color == ol.Color ? brush : Frozen(new SolidColorBrush(oi.Color));
                            }
                            double ang = k * Math.PI / 4;
                            copy.RenderTransform = new TranslateTransform(Math.Round(Math.Cos(ang) * d, 2), Math.Round(Math.Sin(ang) * d, 2));
                            g.Children.Add(copy);
                        }
                        tb.Effect = null;
                        tb.Tag = null;
                        g.Children.Add(tb);
                        para = g;
                    }
                    if (bullet != null)
                    {
                        var row = new Grid();
                        row.Children.Add(bullet);
                        row.Children.Add(para);
                        para = row;
                    }
                    stack.Children.Add(para);
                    first = false;
                }
                if (!wrap)
                {
                    // Text set not to wrap is never cut off at the edge of its box: it overhangs, as in PowerPoint
                    // (a box drawn to fit one font is a little too narrow for another).
                    stack.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    stack.Width = Math.Max(innerW, Math.Ceiling(stack.DesiredSize.Width));
                }
                stack.Measure(new Size(stack.Width, double.PositiveInfinity));
                return stack;
            };

            var panel = build(fontScale);
            if (norm != null && panel.DesiredSize.Height > innerH * 1.02)
            {
                // Text no longer fits (fonts differ from the PC that saved it): shrink like PowerPoint would.
                double s = fontScale;
                for (int i = 0; i < 12 && panel.DesiredSize.Height > innerH * 1.02; i++)
                {
                    s *= 0.92;
                    panel = build(s);
                }
            }
            double h = panel.DesiredSize.Height;
            double top;
            if (anchor == "ctr") top = tIns + (innerH - h) / 2;
            else if (anchor == "b") top = tIns + innerH - h;
            else top = tIns;

            var holder = new Canvas { Width = box.Width, Height = box.Height };
            double over = panel.Width - innerW; // only unwrapped text can be wider than its box
            Canvas.SetLeft(panel, lIns - (over <= 0 ? 0 : blockAlgn == "ctr" ? over / 2 : blockAlgn == "r" ? over : 0));
            Canvas.SetTop(panel, top);
            holder.Children.Add(panel);
            if (anyEffect) holder.Tag = "has-effect";
            if (turn == 0) return holder;
            var turned = new Canvas { Width = outer.Width, Height = outer.Height };
            Canvas.SetLeft(holder, (outer.Width - box.Width) / 2);
            Canvas.SetTop(holder, (outer.Height - box.Height) / 2);
            holder.RenderTransform = new RotateTransform(turn, box.Width / 2, box.Height / 2);
            turned.Children.Add(holder);
            turned.Tag = holder.Tag;
            return turned;
        }

        static bool ParaHasText(XElement p)
        {
            return p.Elements().Any(e => (e.Name == Ns.A + "r" || e.Name == Ns.A + "fld") && ((string)e.Element(Ns.A + "t") ?? "").Length > 0);
        }

        /// <summary>Automatic numbering (1. 2. 3. / a) b) / I. II.) as PowerPoint counts it: per level, from startAt;
        /// a different style, or a paragraph at the same level without numbering, starts again; empty lines don't count.</summary>
        class AutoNumbers
        {
            readonly int[] count = new int[9];
            readonly string[] scheme = new string[9];

            public string Next(int lvl, XElement autoNum, bool hasText)
            {
                if (!hasText) return null;
                for (int k = lvl + 1; k < 9; k++) scheme[k] = null; // a deeper list after this one starts again
                if (autoNum == null) { scheme[lvl] = null; return null; }
                string type = (string)autoNum.Attribute("type") ?? "arabicPeriod";
                int start = (int)Math.Max(1, Math.Min(32767, L(autoNum, "startAt", 1)));
                string key = type + "|" + start;
                if (scheme[lvl] == key) count[lvl]++;
                else { scheme[lvl] = key; count[lvl] = start; }
                return Format(type, count[lvl]);
            }

            public static string Format(string type, int n)
            {
                string num;
                if (type.StartsWith("roman")) num = Roman(n);
                else if (type.StartsWith("alpha")) num = Alpha(n);
                else num = n.ToString(CultureInfo.InvariantCulture);
                if (type.StartsWith("romanLc") || type.StartsWith("alphaLc")) num = num.ToLowerInvariant();
                if (type.EndsWith("ParenBoth")) return "(" + num + ")";
                if (type.EndsWith("ParenR")) return num + ")";
                if (type.EndsWith("Plain")) return num;
                if (type.EndsWith("Minus")) return "- " + num + " -";
                return num + ".";
            }

            static string Roman(int n)
            {
                if (n <= 0 || n >= 4000) return n.ToString(CultureInfo.InvariantCulture);
                int[] v = { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 };
                string[] s = { "M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I" };
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < v.Length; i++) while (n >= v[i]) { sb.Append(s[i]); n -= v[i]; }
                return sb.ToString();
            }

            // A..Z, then AA..ZZ, AAA.. (as PowerPoint and Word continue)
            static string Alpha(int n)
            {
                if (n <= 0) return n.ToString(CultureInfo.InvariantCulture);
                char ch = (char)('A' + (n - 1) % 26);
                return new string(ch, Math.Min(50, (n - 1) / 26 + 1));
            }
        }

        class OutlineInfo { public Color Color; public double Width; }

        TextBlock Paragraph(XElement p, PProps pp, Ctx c, string part, double scale, double lnReduce, string autoText, bool first, bool hang, bool stacked, out TextBlock bullet)
        {
            bullet = null;
            FontFamily bigFont = null;
            var tb = new TextBlock();
            Typography.SetStandardLigatures(tb, false); // PowerPoint doesn't join "fi"/"ti" by default
            double maxSize = 0;
            DropShadowEffect shadow = null;
            var endRp = CloneR(pp.Def);
            ApplyRun(endRp, p.Element(Ns.A + "endParaRPr"), c, part);

            bool hasText = false;
            foreach (var el in p.Elements())
            {
                string n = el.Name.LocalName;
                if (n == "r" || n == "fld")
                {
                    var rp = CloneR(pp.Def);
                    ApplyRun(rp, el.Element(Ns.A + "rPr"), c, part);
                    string t = (string)el.Element(Ns.A + "t") ?? "";
                    // a slide-number field holds whatever number it had when the file was saved: show the real one
                    if (n == "fld" && (string)el.Attribute("type") == "slidenum" && c.Number > 0) t = c.Number.ToString(CultureInfo.InvariantCulture);
                    if (rp.Caps) t = t.ToUpperInvariant();
                    // Insert > Symbol stores Wingdings/Symbol characters as U+F020..U+F0FF with the font in a:sym
                    if (t.Length > 0 && t.Length <= 64 && IsSymbolRun(t)) { t = FromSymbol(t); if (rp.Sym != null) rp.Font = rp.Sym; }
                    // "_x000B_" is how a line break typed with Shift+Enter is stored by some programs
                    int vt;
                    while ((vt = t.IndexOf("_x000B_", StringComparison.Ordinal)) >= 0)
                    {
                        foreach (var head in AddRuns(tb, t.Substring(0, vt), rp, c, scale, stacked))
                            if (rp.Outline.HasValue) head.Tag = new OutlineInfo { Color = rp.Outline.Value, Width = Math.Max(0.75, rp.OutlineW * scale) };
                        tb.Inlines.Add(new LineBreak());
                        t = t.Substring(vt + 7);
                    }
                    var runs = AddRuns(tb, t, rp, c, scale, stacked);
                    var run = runs[0];
                    if (rp.Size * scale > maxSize) bigFont = run.FontFamily;
                    maxSize = Math.Max(maxSize, rp.Size * scale);
                    if (t.Trim().Length > 0)
                    {
                        if (rp.Shadow != null) shadow = rp.Shadow;
                        // text outline: drawn by the caller as copies of the text around it (see Outlined)
                        if (rp.Outline.HasValue)
                        {
                            run.Tag = new OutlineInfo { Color = rp.Outline.Value, Width = Math.Max(0.75, rp.OutlineW * scale) };
                            foreach (var more in runs) more.Tag = run.Tag;
                            if (tb.Tag == null) tb.Tag = run.Tag;
                        }
                    }
                    if (t.Length > 0) hasText = true;
                }
                else if (n == "br")
                {
                    var rp = CloneR(pp.Def);
                    ApplyRun(rp, el.Element(Ns.A + "rPr"), c, part);
                    maxSize = Math.Max(maxSize, rp.Size * scale);
                    tb.Inlines.Add(new LineBreak());
                }
            }
            if (maxSize == 0) maxSize = endRp.Size * scale;
            tb.FontSize = Math.Max(1, maxSize);
            tb.FontFamily = Family(FontName(endRp.Font, c));

            if (hasText && pp.Bullet != null)
            {
                string bu = pp.Bullet == "#" ? (autoText ?? "1.") : pp.Bullet;
                if (pp.BuFont != null && pp.Bullet != "#" && bu.Length <= 4 && IsSymbolRun(bu)) bu = FromSymbol(bu); // bullet stored as U+F0B7 with a symbol font
                var br = new Run(bu + "  ");
                StyleRun(br, pp.Def, c, scale);
                br.FontSize = Math.Max(1, maxSize * pp.BuSzPct);
                if (pp.BuFont != null && pp.Bullet != "#") br.FontFamily = Family(FontName(pp.BuFont, c));
                if (pp.BuColor != null)
                {
                    var bc = ColorOf(pp.BuColor, c, null);
                    if (bc.HasValue) br.Foreground = new SolidColorBrush(bc.Value);
                }
                // room for a hanging bullet: left-aligned text with a hanging indent (marL 27pt, indent -27pt)
                if (hang && pp.Indent < -1 && pp.MarL + pp.Indent >= -0.5 && (pp.Algn == "l" || pp.Algn == "just" || pp.Algn == "dist"))
                {
                    br.Text = bu;
                    bullet = new TextBlock { FontSize = tb.FontSize, FontFamily = tb.FontFamily, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
                    Typography.SetStandardLigatures(bullet, false);
                    bullet.Inlines.Add(br);
                    // an unseen space in the words' own font and size puts the bullet on the first line's baseline
                    var strut = new Run(" ") { FontSize = Math.Max(1, maxSize) };
                    if (bigFont != null) strut.FontFamily = bigFont;
                    bullet.Inlines.Add(strut);
                }
                else
                {
                    br.Tag = tb.Tag; // the bullet is outlined when the words are
                    tb.Inlines.InsertBefore(tb.Inlines.FirstInline, br);
                }
            }

            switch (pp.Algn)
            {
                case "ctr": tb.TextAlignment = TextAlignment.Center; break;
                case "r": tb.TextAlignment = TextAlignment.Right; break;
                case "just": case "dist": tb.TextAlignment = TextAlignment.Justify; break;
                default: tb.TextAlignment = TextAlignment.Left; break;
            }

            // Single spacing is the font's own line height (ascent + descent + line gap, as Windows lays out
            // text): Calibri 1.22, Arial 1.15, Segoe UI 1.33 times the size. Percentages are of that.
            double lineH = maxSize * LineRatio(bigFont ?? tb.FontFamily);
            if (pp.LnPct.HasValue) { tb.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; tb.LineHeight = Math.Max(1, lineH * Math.Max(0.1, pp.LnPct.Value - lnReduce)); }
            else if (pp.LnPts.HasValue) { tb.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; tb.LineHeight = Math.Max(1, pp.LnPts.Value * scale); }
            else if (lnReduce > 0) { tb.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; tb.LineHeight = Math.Max(1, lineH * (1 - lnReduce)); }

            double before = pp.BefPts.HasValue ? pp.BefPts.Value * scale : pp.BefPct.HasValue ? pp.BefPct.Value * lineH : 0;
            double after = pp.AftPts.HasValue ? pp.AftPts.Value * scale : pp.AftPct.HasValue ? pp.AftPct.Value * lineH : 0;
            if (first) before = 0;
            // First line starts at marL + indent (lyrics: one line per paragraph, so use it for the whole paragraph).
            double left = pp.MarL + Math.Min(0, pp.Indent);
            tb.Margin = new Thickness(Math.Max(0, left), before, 0, after);
            if (bullet != null)
            {
                bullet.LineStackingStrategy = tb.LineStackingStrategy; bullet.LineHeight = tb.LineHeight;
                bullet.Margin = new Thickness(Math.Max(0, left), before, 0, 0);
                tb.Margin = new Thickness(Math.Max(0, pp.MarL), before, 0, after);
                if (shadow != null) bullet.Effect = shadow;
            }
            if (shadow != null) tb.Effect = shadow;
            return tb;
        }

        /// <summary>Adds the text as one run, or for small capitals as several (lower-case letters become
        /// smaller capitals). Stacked WordArt puts every letter on its own line.</summary>
        List<Run> AddRuns(TextBlock tb, string t, RProps rp, Ctx c, double scale, bool stacked)
        {
            var made = new List<Run>();
            if (stacked && t.Length > 1)
            {
                // letters one above the other, upright (vertical WordArt); a space is just the line break
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < t.Length; i++)
                {
                    if (char.IsWhiteSpace(t[i])) { if (sb.Length > 0) { made.AddRange(AddRuns(tb, sb.ToString(), rp, c, scale, false)); sb.Clear(); } tb.Inlines.Add(new LineBreak()); continue; }
                    sb.Append(t[i]);
                    if (char.IsHighSurrogate(t[i]) && i + 1 < t.Length) continue;
                    made.AddRange(AddRuns(tb, sb.ToString(), rp, c, scale, false));
                    sb.Clear();
                    if (i < t.Length - 1 && !char.IsWhiteSpace(t[i + 1])) tb.Inlines.Add(new LineBreak());
                }
                if (sb.Length > 0) made.AddRange(AddRuns(tb, sb.ToString(), rp, c, scale, false));
                if (made.Count == 0) made.AddRange(AddRuns(tb, "", rp, c, scale, false));
                return made;
            }
            if (rp.SmallCaps && !rp.Caps && t.Any(char.IsLower))
            {
                // small capitals: lower-case letters drawn as capitals at about 70% of the size ("The LORD")
                int i = 0;
                while (i < t.Length)
                {
                    bool low = char.IsLower(t[i]);
                    int j = i;
                    while (j < t.Length && char.IsLower(t[j]) == low) j++;
                    var piece = new Run(t.Substring(i, j - i).ToUpperInvariant());
                    StyleRun(piece, rp, c, scale);
                    if (low) piece.FontSize = Math.Max(1, piece.FontSize * 0.7);
                    tb.Inlines.Add(piece);
                    made.Add(piece);
                    i = j;
                }
                return made;
            }
            var run = new Run(t);
            StyleRun(run, rp, c, scale);
            tb.Inlines.Add(run);
            made.Add(run);
            return made;
        }

        /// <summary>True when every visible character is a symbol-font character (U+F020..U+F0FF).</summary>
        static bool IsSymbolRun(string t)
        {
            bool any = false;
            foreach (char ch in t)
            {
                if (ch >= '\uF020' && ch <= '\uF0FF') any = true;
                else if (ch != ' ') return false;
            }
            return any;
        }
        static string FromSymbol(string t)
        {
            var ca = t.ToCharArray();
            for (int i = 0; i < ca.Length; i++) if (ca[i] >= '\uF020' && ca[i] <= '\uF0FF') ca[i] = (char)(ca[i] - 0xF000);
            return new string(ca);
        }

        void StyleRun(Run run, RProps rp, Ctx c, double scale)
        {
            run.FontSize = Math.Max(1, rp.Size * scale);
            string fontName = FontName(rp.Font, c);
            if (rp.Bold)
            {
                run.FontWeight = FontWeights.Bold;
                // "Segoe UI Semibold" + bold = Segoe UI Bold in PowerPoint (the named weight has no bold of its own)
                var mw = Regex.Match(fontName, @"^(.+?)\s+(?:semibold|semilight|light|medium|demibold)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (mw.Success) fontName = mw.Groups[1].Value;
            }
            if (rp.Italic) run.FontStyle = FontStyles.Italic;
            var deco = new TextDecorationCollection();
            if (rp.Underline) deco.Add(TextDecorations.Underline);
            if (rp.Strike) deco.Add(TextDecorations.Strikethrough);
            if (deco.Count > 0) run.TextDecorations = deco;
            run.FontFamily = Family(fontName);
            if (rp.Baseline != 0)
            {
                // "1st", "H2O": two-thirds size, raised or lowered
                run.FontSize = Math.Max(1, rp.Size * scale * 0.66);
                run.BaselineAlignment = rp.Baseline > 0 ? BaselineAlignment.Superscript : BaselineAlignment.Subscript;
            }
            if (rp.Highlight.HasValue) run.Background = Frozen(new SolidColorBrush(rp.Highlight.Value));
            if (rp.NoFill) run.Foreground = Brushes.Transparent;
            else run.Foreground = rp.Fill ?? Frozen(new SolidColorBrush(Resolve("tx1", c)));
        }

        static string FontName(string f, Ctx c)
        {
            string r;
            if (string.IsNullOrEmpty(f)) r = c.MinorFont;
            else if (f.StartsWith("+mj")) r = c.MajorFont;
            else if (f.StartsWith("+mn")) r = c.MinorFont;
            else r = f;
            return string.IsNullOrWhiteSpace(r) ? "Calibri" : r;
        }

        static readonly Dictionary<string, FontFamily> families = new Dictionary<string, FontFamily>();
        /// <summary>A font with fallbacks if it isn't installed on this PC (as PowerPoint would substitute).</summary>
        static FontFamily Family(string name)
        {
            FontFamily f;
            lock (families)
            {
                if (families.TryGetValue(name, out f)) return f;
                try { f = new FontFamily(name.Replace(",", " ") + ", Calibri, Segoe UI, Arial"); }
                catch { f = new FontFamily("Segoe UI"); }
                families[name] = f;
            }
            return f;
        }

        static readonly Dictionary<string, double> lineRatios = new Dictionary<string, double>();
        /// <summary>Line height / font size of the first font in the list that is installed (the one WPF draws with).</summary>
        static double LineRatio(FontFamily f)
        {
            if (f == null) return 1.2;
            string key = f.Source ?? "";
            lock (lineRatios)
            {
                double v;
                if (lineRatios.TryGetValue(key, out v)) return v;
                v = 0;
                foreach (var raw in key.Split(','))
                {
                    string name = raw.Trim();
                    if (name.Length == 0) continue;
                    try
                    {
                        var one = new FontFamily(name);
                        GlyphTypeface gt;
                        if (!new Typeface(one, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out gt)) continue;
                        // WPF may hand back a stand-in face for a font that is not installed: check the name
                        if (!gt.FamilyNames.Values.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase))
                            && !gt.Win32FamilyNames.Values.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase))) continue;
                        v = one.LineSpacing;
                        break;
                    }
                    catch { }
                }
                if (!(v > 0.5 && v < 3)) v = 1.2;
                lineRatios[key] = v;
                return v;
            }
        }

        // ---- fills and colors

        Brush BackgroundBrush(XElement bg, Ctx c, string part)
        {
            var bgPr = bg.Element(Ns.P + "bgPr");
            if (bgPr != null) return FillBrush(bgPr, c, part, null) ?? (bgPr.Element(Ns.A + "noFill") != null ? Brushes.White : null);
            var bgRef = bg.Element(Ns.P + "bgRef");
            if (bgRef != null)
            {
                long idx = L(bgRef, "idx", 0);
                return ThemeStyleFill(bgRef, c, idx >= 1001 ? "bgFillStyleLst" : "fillStyleLst", c.ThemePart);
            }
            return null;
        }

        Brush ThemeStyleFill(XElement reference, Ctx c, string listName, string part)
        {
            long idx = L(reference, "idx", 0);
            if (idx >= 1001) idx -= 1000;
            if (idx <= 0) return null;
            var ph = ColorOf(reference, c, null);
            if (c.Theme == null) return ph.HasValue ? new SolidColorBrush(ph.Value) : null;
            var lst = c.Theme.Descendants(Ns.A + listName).FirstOrDefault();
            if (lst == null) return ph.HasValue ? new SolidColorBrush(ph.Value) : null;
            var fills = lst.Elements().ToList();
            if (idx > fills.Count) return ph.HasValue ? new SolidColorBrush(ph.Value) : null;
            var holder = new XElement(Ns.A + "holder", new XElement(fills[(int)idx - 1]));
            return FillBrush(holder, c, c.ThemePart, ph) ?? (ph.HasValue ? new SolidColorBrush(ph.Value) : null);
        }

        Brush FillBrush(XElement holder, Ctx c, string part, Color? phClr)
        {
            var solid = holder.Element(Ns.A + "solidFill");
            if (solid != null)
            {
                var col = ColorOf(solid, c, phClr);
                return col.HasValue ? Frozen(new SolidColorBrush(col.Value)) : null;
            }
            var grad = holder.Element(Ns.A + "gradFill");
            if (grad != null)
            {
                var stops = new GradientStopCollection();
                var gs = grad.Element(Ns.A + "gsLst");
                if (gs != null)
                    foreach (var s in gs.Elements(Ns.A + "gs"))
                    {
                        var col = ColorOf(s, c, phClr);
                        if (col.HasValue) stops.Add(new GradientStop(col.Value, L(s, "pos", 0) / 100000.0));
                    }
                if (stops.Count == 0) return null;
                var path = grad.Element(Ns.A + "path");
                if (path != null)
                {
                    // fillToRect says where the gradient starts ("from corner" presets use 100%/0%)
                    var ftr = path.Element(Ns.A + "fillToRect");
                    double cxp = 0.5, cyp = 0.5;
                    if (ftr != null)
                    {
                        double fl = L(ftr, "l", 50000) / 100000.0, ft = L(ftr, "t", 50000) / 100000.0;
                        double frr = L(ftr, "r", 50000) / 100000.0, fb = L(ftr, "b", 50000) / 100000.0;
                        cxp = (fl + (1 - frr)) / 2; cyp = (ft + (1 - fb)) / 2;
                    }
                    double rad = Math.Max(0.75, Math.Sqrt(Math.Max(cxp, 1 - cxp) * Math.Max(cxp, 1 - cxp) + Math.Max(cyp, 1 - cyp) * Math.Max(cyp, 1 - cyp)));
                    var rb = new RadialGradientBrush(stops) { GradientOrigin = new Point(cxp, cyp), Center = new Point(cxp, cyp), RadiusX = rad, RadiusY = rad };
                    return Frozen(rb);
                }
                double ang = L(grad.Element(Ns.A + "lin"), "ang", 0) / 60000.0 * Math.PI / 180;
                double dx = Math.Cos(ang), dy = Math.Sin(ang);
                double k = (Math.Abs(dx) + Math.Abs(dy)) / 2; // diagonal gradients run corner to corner
                return Frozen(new LinearGradientBrush(stops, new Point(0.5 - dx * k, 0.5 - dy * k), new Point(0.5 + dx * k, 0.5 + dy * k)));
            }
            var blipFill = holder.Element(Ns.A + "blipFill") ?? holder.Element(Ns.P + "blipFill");
            if (blipFill != null)
            {
                var blip = blipFill.Element(Ns.A + "blip");
                if (blip == null) return null;
                // (a tiled picture's size on the slide comes from its pixels, so it is never decoded smaller)
                var img = pkg.Image(pkg.RelTarget(part, (string)blip.Attribute(Ns.R + "embed")), blipFill.Element(Ns.A + "tile") != null ? Package.FullPx : imagePx);
                if (img == null) return null;
                img = Crop(img, blipFill.Element(Ns.A + "srcRect"));
                var ib = new ImageBrush(img) { Stretch = Stretch.Fill, Opacity = AlphaOf(blip) };
                if (blipFill.Element(Ns.A + "tile") != null)
                {
                    ib.TileMode = TileMode.Tile;
                    ib.Stretch = Stretch.None;
                    ib.ViewportUnits = BrushMappingMode.Absolute;
                    ib.Viewport = new Rect(0, 0, img.PixelWidth * 0.75, img.PixelHeight * 0.75);
                }
                RenderOptions.SetBitmapScalingMode(ib, BitmapScalingMode.HighQuality);
                return Frozen(ib);
            }
            var patt = holder.Element(Ns.A + "pattFill");
            if (patt != null)
            {
                var fg = ColorOf(patt.Element(Ns.A + "fgClr"), c, phClr);
                // drawn as one even colour: the two pattern colours mixed by how much of the pattern is foreground
                // (the foreground alone would put white lyrics on a white slide for "white stripes on navy")
                var bgc = ColorOf(patt.Element(Ns.A + "bgClr"), c, phClr) ?? Colors.White;
                if (fg.HasValue)
                {
                    string prst = (string)patt.Attribute("prst") ?? "";
                    double k = 0.5; int pct;
                    if (prst.StartsWith("pct") && int.TryParse(prst.Substring(3), out pct)) k = Math.Max(0, Math.Min(100, pct)) / 100.0;
                    else if (prst.StartsWith("lt") || prst.StartsWith("dot") || prst.StartsWith("dash") || prst.StartsWith("sm") || prst.StartsWith("lg") || prst.StartsWith("nar")) k = 0.25;
                    else if (prst.StartsWith("dk")) k = 0.6;
                    else if (prst.StartsWith("wd") || prst == "horz" || prst == "vert" || prst == "cross" || prst == "diagCross") k = 0.35;
                    Color f0 = fg.Value;
                    return Frozen(new SolidColorBrush(Color.FromArgb((byte)(f0.A * k + bgc.A * (1 - k)), (byte)(f0.R * k + bgc.R * (1 - k)), (byte)(f0.G * k + bgc.G * (1 - k)), (byte)(f0.B * k + bgc.B * (1 - k)))));
                }
            }
            return null;
        }

        static Brush Frozen(Brush b) { if (b.CanFreeze) b.Freeze(); return b; }

        /// <summary>Finds the color element inside e (srgbClr, schemeClr, ...) and resolves it.</summary>
        Color? ColorOf(XElement e, Ctx c, Color? phClr)
        {
            if (e == null) return null;
            foreach (var el in e.Elements())
            {
                string n = el.Name.LocalName;
                Color baseCol;
                switch (n)
                {
                    case "srgbClr":
                        if (!TryHex((string)el.Attribute("val"), out baseCol)) continue;
                        break;
                    case "sysClr":
                        if (!TryHex((string)el.Attribute("lastClr") ?? "000000", out baseCol)) continue;
                        break;
                    case "schemeClr":
                        string v = (string)el.Attribute("val");
                        if (v == "phClr") baseCol = phClr ?? Colors.Black;
                        else baseCol = Resolve(v, c);
                        break;
                    case "prstClr":
                        baseCol = Preset((string)el.Attribute("val"));
                        break;
                    case "scrgbClr":
                        baseCol = Color.FromRgb(Pct255(el, "r"), Pct255(el, "g"), Pct255(el, "b"));
                        break;
                    case "hslClr":
                        baseCol = FromHsl(L(el, "hue", 0) / 60000.0, L(el, "sat", 0) / 100000.0, L(el, "lum", 0) / 100000.0, 255);
                        break;
                    default:
                        continue;
                }
                return Modify(baseCol, el);
            }
            return null;
        }

        static byte Pct255(XElement e, string a) { return (byte)Math.Max(0, Math.Min(255, Math.Round(255 * Math.Pow(L(e, a, 0) / 100000.0, 1 / 2.2)))); }

        static Color Resolve(string name, Ctx c)
        {
            string mapped;
            if (c.ClrMap.TryGetValue(name, out mapped)) name = mapped;
            else if (name == "tx1") name = "dk1";
            else if (name == "bg1") name = "lt1";
            else if (name == "tx2") name = "dk2";
            else if (name == "bg2") name = "lt2";
            Color col;
            if (c.Scheme.TryGetValue(name, out col)) return col;
            return name.StartsWith("lt") ? Colors.White : Colors.Black;
        }

        static Color Modify(Color col, XElement el)
        {
            double r = col.R / 255.0, g = col.G / 255.0, b = col.B / 255.0, a = col.A / 255.0;
            foreach (var m in el.Elements())
            {
                double v = L(m, "val", 100000) / 100000.0;
                switch (m.Name.LocalName)
                {
                    case "alpha": a = v; break;
                    case "alphaMod": a *= v; break;
                    case "alphaOff": a += v; break;
                    case "shade": r *= v; g *= v; b *= v; break;
                    case "tint": r += (1 - r) * (1 - v); g += (1 - g) * (1 - v); b += (1 - b) * (1 - v); break;
                    case "lumMod":
                    case "lumOff":
                    case "satMod":
                        {
                            double h, s, l;
                            ToHsl(r, g, b, out h, out s, out l);
                            if (m.Name.LocalName == "lumMod") l *= v;
                            else if (m.Name.LocalName == "lumOff") l += v;
                            else s *= v;
                            var cc = FromHsl(h, Clamp(s), Clamp(l), 255);
                            r = cc.R / 255.0; g = cc.G / 255.0; b = cc.B / 255.0;
                            break;
                        }
                }
            }
            return Color.FromArgb(B(a), B(r), B(g), B(b));
        }

        static double Clamp(double v) { return Math.Max(0, Math.Min(1, v)); }
        static byte B(double v) { return (byte)Math.Round(Clamp(v) * 255); }

        static void ToHsl(double r, double g, double b, out double h, out double s, out double l)
        {
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            l = (max + min) / 2;
            if (max == min) { h = 0; s = 0; return; }
            double d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h *= 60;
        }

        static Color FromHsl(double h, double s, double l, byte a)
        {
            h = ((h % 360) + 360) % 360 / 360.0;
            Func<double, double, double, double> hue = (p, q, t) =>
            {
                if (t < 0) t += 1; if (t > 1) t -= 1;
                if (t < 1.0 / 6) return p + (q - p) * 6 * t;
                if (t < 0.5) return q;
                if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
                return p;
            };
            double r, g, b;
            if (s == 0) r = g = b = l;
            else
            {
                double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
                r = hue(p, q, h + 1.0 / 3); g = hue(p, q, h); b = hue(p, q, h - 1.0 / 3);
            }
            return Color.FromArgb(a, B(r), B(g), B(b));
        }

        static Color Preset(string name)
        {
            try
            {
                var obj = ColorConverter.ConvertFromString(name ?? "Black");
                if (obj is Color) return (Color)obj;
            }
            catch { }
            return Colors.Black;
        }

        static bool TryHex(string hex, out Color c)
        {
            c = Colors.Black;
            if (hex == null || hex.Length != 6) return false;
            int v;
            if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return false;
            c = Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
            return true;
        }

        static long L(XElement e, string attr, long def)
        {
            if (e == null) return def;
            var a = e.Attribute(attr);
            if (a == null) return def;
            long v;
            if (long.TryParse(a.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
            // "Strict Open XML" files write percentages as "50%" where others write 50000
            double pc;
            if (a.Value.EndsWith("%") && double.TryParse(a.Value.Substring(0, a.Value.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out pc)
                && pc > -100000 && pc < 100000) return (long)Math.Round(pc * 1000);
            return def;
        }

        static bool Bool(XElement e, string attr)
        {
            var v = (string)e.Attribute(attr);
            return v == "1" || v == "true";
        }
    }
}
