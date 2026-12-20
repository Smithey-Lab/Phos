// Phos - self-test for finding a song by its words:  --lyrics-test <songsFolder> [dump | perf <bigFolder>]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Phos
{
    static class LyricsTest
    {
        public static int Run(string[] args)
        {
            string folder = args[1];
            var lib = Library.Scan(folder);
            var idx = new LyricIndex();
            var sw = Stopwatch.StartNew();
            idx.Refresh(lib.Select(x => x.Path).ToList(), true, null);
            sw.Stop();
            if (args.Length >= 3 && args[2] == "dump")
            {
                foreach (var e in lib)
                {
                    string[] slides;
                    try { slides = LyricIndex.ReadSlides(e.Path); } catch (Exception ex) { Console.WriteLine(e + ": " + ex.Message); continue; }
                    Console.WriteLine("== " + e + " (" + slides.Length + " slides)");
                    for (int i = 0; i < slides.Length; i++) Console.WriteLine("  " + (i + 1) + ": " + slides[i].Replace("\n", " / "));
                }
                return 0;
            }
            if (args.Length >= 4 && args[2] == "perf") return Perf(args[3]);
            Console.WriteLine("read the words of " + lib.Count + " songs in " + sw.ElapsedMilliseconds + " ms");
            return Cases(lib, idx);
        }

        /// <summary>What the song list shows for a search: matches by number or name, then songs with the words.</summary>
        static List<SongEntry> Search(List<SongEntry> lib, LyricIndex idx, string q, out int byWords, out bool approx)
        {
            return idx.Search(lib, q, out approx, out byWords);
        }

        static int Cases(List<SongEntry> lib, LyricIndex idx)
        {
            // query | what must come first in the list | the first song found by its words ("-" = none), as number@slide
            // (the first column: "-" for nothing by number or name; the second: "*" when it does not matter)
            var cases = new[]
            {
                // a line of a song, the title unknown
                new[] { "when peace like a river", "-", "015@2" },
                new[] { "When peace, like a river,", "-", "015@2" },
                new[] { "WHEN PEACE LIKE A RIV", "-", "015@2" },             // still typing the last word
                new[] { "sorrows like sea billows", "-", "015@2" },
                new[] { "how sweet the sound", "-", "004@2" },
                new[] { "that saved a wretch like me", "-", "004@2" },
                new[] { "i once was lost", "-", "004@2" },
                new[] { "praise god from whom all blessings flow", "-", "001@2" },
                new[] { "morning by morning new mercies", "-", "027@4" },
                new[] { "you are in the boat", "-", "575@4" },
                new[] { "wide is the water", "-", "575@2" },
                new[] { "the day is almost over", "-", "512@2" },
                new[] { "the day is done", "-", "921@2" },
                new[] { "the day is", "-", "512@2" },                         // the words first, then near misses by name
                new[] { "every knee will bow", "-", "229@6" },
                new[] { "join the song that never ends", "-", "101@2" },
                new[] { "you found me wandering", "-", "245@2" },
                new[] { "mañana vengo", "-", "629@2" },
                new[] { "manana vengo a ti", "-", "629@2" },
                new[] { "todos los dias de mi vida", "-", "634@3" },
                new[] { "Hark! the herald", "006", "*" },
                new[] { "glory to the newborn king", "-", "006@2" },
                new[] { "a mighty fortress is our god", "055", "*" },             // the title wins
                new[] { "o for a thousand tongues", "087", "*" },
                new[] { "silent night holy night", "-", "010@2" },             // was a near miss by name; it has the words
                new[] { "silent nite", "-", "-" },                            // a near miss by name stays one
                new[] { "all is calm all is bright", "-", "010@2" },
                new[] { "fall on your knees", "-", "-" },
                new[] { "joy to the world the lord is come", "-", "007@2" },
                new[] { "let earth receive her king", "-", "007@2" },
                // punctuation, apostrophes, accents
                new[] { "tis so sweet", "028", "*" },
                new[] { "'tis so sweet to trust", "028", "*" },
                new[] { "senor tu luz", "629", "*" },
                // title first, exactly as before; words after
                new[] { "amazing grace", "004", "*" },
                new[] { "great is thy faithfulness", "027", "*" },
                new[] { "holy holy holy", "009", "*" },
                new[] { "jesus", "*", "*" },
                // not worth searching the words: one short word, or a number
                new[] { "grace", "*", "-" },
                new[] { "lord", "*", "-" },
                new[] { "245", "245", "-" },
                new[] { "4", "004", "-" },
                new[] { "#15", "015", "-" },
                // nothing like it anywhere
                new[] { "zzz qqq", "-", "-" },
                new[] { "purple elephant dancing", "-", "-" },
                new[] { "river peace like when", "-", "-" },                  // the words out of order
                new[] { "peace like the river", "-", "-" },                   // a wrong word
                new[] { "when peace like a rivr", "-", "-" },                 // no typo allowance in the words (titles have one)
                // words split over two slides are not found (one slide at a time)
                new[] { "who caused his pain for me who", "-", "-" },
                new[] { "who caused his pain", "-", "003@2" },
            };
            int fails = 0, n = 0;
            foreach (var c in cases)
            {
                int byWords; bool approx;
                var sw = Stopwatch.StartNew();
                var found = Search(lib, idx, c[0], out byWords, out approx);
                sw.Stop();
                bool ok0 = true;
                var titles = found.Where(f => !f.IsLyric).ToList();
                var words = found.Where(f => f.IsLyric).ToList();
                // the words come after every real match by number or name, and before near misses
                if (!approx && titles.Count > 0 && words.Count > 0) ok0 = found.IndexOf(words[0]) == titles.Count;
                if (approx && words.Count > 0) ok0 = found.IndexOf(words[words.Count - 1]) == words.Count - 1;
                string firstTitle = approx || titles.Count == 0 ? "-" : titles[0].Number;
                string firstWords = words.Count == 0 ? "-" : words[0].Number + "@" + words[0].LyricSlide;
                bool ok = ok0 && (c[1] == "*" || c[1] == firstTitle) && (c[2] == "*" || c[2] == firstWords);
                // a song is never listed twice
                ok &= found.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == found.Count;
                n++; if (!ok) fails++;
                Console.WriteLine((ok ? "ok    " : "FAIL  ") + ("\"" + c[0] + "\"").PadRight(42) + " title " + firstTitle.PadRight(4) + " words " + firstWords.PadRight(7)
                    + " (" + (found.Count - byWords) + (approx ? " near" : "") + " + " + byWords + ", " + sw.Elapsed.TotalMilliseconds.ToString("0.0") + " ms)"
                    + (words.Count > 0 ? "  [" + words[0].Hint + "] " + words[0].Words : ""));
            }
            // the words shown under a title are the words as they are on the slide
            foreach (var e in lib)
            {
                string[] slides;
                try { slides = LyricIndex.ReadSlides(e.Path); } catch { continue; }
                foreach (var s in slides)
                {
                    int[] map;
                    string a = LyricIndex.NormalizeMapped(s, out map), b = Library.Normalize(s);
                    if (s.Length > 0 && a != b) { n++; fails++; Console.WriteLine("FAIL  normalise differs for " + e + ": [" + a + "] vs [" + b + "]"); }
                }
            }
            // a song changed, added, deleted; the cache file read back
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lyrics-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                Func<string, string> src = num => lib.First(x => x.Number == num).Path;
                string song = Path.Combine(dir, "900 - Test Song.pptx"), cache = Path.Combine(dir, "cache.txt");
                File.Copy(src("015"), song);
                Func<LyricIndex, string, string> first = (ix, q) =>
                {
                    var l = Library.Scan(dir); bool ap; int bw;
                    var f = ix.Search(l, q, out ap, out bw).Where(x => x.IsLyric).ToList();
                    return f.Count == 0 ? "-" : f[0].Number + "@" + f[0].LyricSlide;
                };
                Action<string, string, string> expect = (name, got, want) =>
                {
                    n++; bool ok = got == want; if (!ok) fails++;
                    Console.WriteLine((ok ? "ok    " : "FAIL  ") + name + (ok ? "" : "   -> " + got + ", expected " + want));
                };
                var ix1 = new LyricIndex { CachePath = cache };
                ix1.Refresh(Library.Scan(dir).Select(x => x.Path).ToList(), true, null);
                expect("a new song is read", first(ix1, "when peace like a river"), "900@2");
                File.Copy(src("004"), song, true);
                File.SetLastWriteTimeUtc(song, DateTime.UtcNow.AddMinutes(1)); // (a copy keeps the old file's time)
                ix1.Refresh(Library.Scan(dir).Select(x => x.Path).ToList(), true, null);
                expect("saved with new words: the old words are gone", first(ix1, "when peace like a river"), "-");
                expect("saved with new words: the new ones are found", first(ix1, "how sweet the sound"), "900@2");
                var ix2 = new LyricIndex { CachePath = cache };
                ix2.Refresh(Library.Scan(dir).Select(x => x.Path).ToList(), true, null);
                expect("next start, from the cache file", first(ix2, "how sweet the sound"), "900@2");
                File.Copy(src("575"), Path.Combine(dir, "901 - Another.pptx"));
                ix2.Refresh(Library.Scan(dir).Select(x => x.Path).ToList(), true, null);
                expect("a song added", first(ix2, "you are in the boat"), "901@4");
                File.Delete(song);
                ix2.Refresh(Library.Scan(dir).Select(x => x.Path).ToList(), true, null);
                expect("a song deleted", first(ix2, "how sweet the sound"), "-");
                expect("cache file has only the songs still there", ix2.Count.ToString(), "1");
                File.WriteAllText(cache, "Phos song words 1\r\nC:\\x.pptx\t1/2\tbad\r\n");
                var ix3 = new LyricIndex { CachePath = cache };
                ix3.Refresh(Library.Scan(dir).Select(x => x.Path).ToList(), true, null);
                expect("a damaged cache file is read again from the songs", first(ix3, "you are in the boat"), "901@4");
                File.WriteAllText(Path.Combine(dir, "902 - Broken.pptx"), "not a zip file");
                var ix4 = new LyricIndex();
                ix4.Refresh(Library.Scan(dir).Select(x => x.Path).ToList(), true, null);
                expect("a damaged song file is skipped, the rest are read", first(ix4, "you are in the boat"), "901@4");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
            Console.WriteLine("lyrics: " + (n - fails) + "/" + n + " passed");
            return fails == 0 ? 0 : 1;
        }

        static int Perf(string big)
        {
            var lib = Library.Scan(big);
            Console.WriteLine(lib.Count + " songs in " + big);
            string cache = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "phos-lyrics-perf-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                long before = GC.GetTotalMemory(true);
                var idx = new LyricIndex { CachePath = cache };
                var sw = Stopwatch.StartNew();
                idx.Refresh(lib.Select(x => x.Path).ToList(), true, null);
                sw.Stop();
                long after = GC.GetTotalMemory(true);
                Console.WriteLine("first time (reads every file, writes the cache): " + sw.ElapsedMilliseconds + " ms, index holds " + ((after - before) / 1024) + " KB, cache file " + (new FileInfo(cache).Length / 1024) + " KB");
                GC.KeepAlive(idx);
                var idx2 = new LyricIndex { CachePath = cache };
                sw = Stopwatch.StartNew();
                idx2.Refresh(lib.Select(x => x.Path).ToList(), true, null);
                sw.Stop();
                Console.WriteLine("next start (from the cache, every file checked for changes): " + sw.ElapsedMilliseconds + " ms, " + idx2.Count + " songs");
                sw = Stopwatch.StartNew();
                idx2.Refresh(lib.Select(x => x.Path).ToList(), true, null);
                sw.Stop();
                Console.WriteLine("check again, nothing changed: " + sw.ElapsedMilliseconds + " ms");
                foreach (int size in new[] { lib.Count, 5000 })
                {
                    // a bigger library: the same songs again under other names
                    var many = new List<SongEntry>();
                    for (int i = 0; many.Count < size; i++) many.Add(lib[i % lib.Count]);
                    var keys = new[] { "w", "wh", "whe", "when", "when ", "when p", "when pe", "when pea", "when peac", "when peace", "when peace l", "when peace like", "the lord", "jesus", "amazing grace how sweet" };
                    double worst = 0, total = 0;
                    foreach (var k in keys)
                    {
                        bool approx;
                        var t = Stopwatch.StartNew();
                        var found = Library.Find(many, k, out approx);
                        if (LyricIndex.Worth(k)) found.AddRange(idx2.Find(many, k, new HashSet<string>(found.Select(f => f.Path), StringComparer.OrdinalIgnoreCase)));
                        t.Stop();
                        total += t.Elapsed.TotalMilliseconds; worst = Math.Max(worst, t.Elapsed.TotalMilliseconds);
                    }
                    var t2 = Stopwatch.StartNew();
                    int reps = 20;
                    for (int r = 0; r < reps; r++) idx2.Find(many, "when peace like a river", null);
                    t2.Stop();
                    Console.WriteLine(size + " songs: words only " + (t2.Elapsed.TotalMilliseconds / reps).ToString("0.0") + " ms a search; whole search per key (name + words) average "
                        + (total / keys.Length).ToString("0.0") + " ms, worst " + worst.ToString("0.0") + " ms");
                }
            }
            finally { try { File.Delete(cache); } catch { } }
            return 0;
        }
    }
}
