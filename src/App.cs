// Phos: find a song by number, show it on the projector, jump between verses.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Phos")]
[assembly: System.Reflection.AssemblyProduct("Phos")]

[assembly: System.Reflection.AssemblyDescription("Shows worship song lyrics from PowerPoint files on a projector.")]
[assembly: System.Reflection.AssemblyCompany("Phos contributors")]
[assembly: System.Reflection.AssemblyCopyright("Copyright © Phos contributors")]
// Lets Windows treat this as a modern .NET 4.8 app (sharp text on monitors with different scaling).
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace Phos
{
    public static class Program
    {
        static Mutex single;
        static bool onTestDesktop;

        [STAThread]
        public static int Main(string[] args)
        {
            // Optional extra for the self-tests: with PHOS_TEST_DESKTOP=1 they run on their own invisible Windows desktop,
            // completely apart from the person using this PC. (A thread can only change desktop before it owns a window,
            // so the test then runs on a fresh thread.)
            if (args.Length > 0 && args[0].StartsWith("--") && Environment.GetEnvironmentVariable("PHOS_TEST_DESKTOP") == "1" && !onTestDesktop)
            {
                int result = 1;
                var t = new Thread(() => { Native.UseTestDesktop(); onTestDesktop = true; result = Main(args); });
                t.SetApartmentState(ApartmentState.STA);
                t.Start(); t.Join();
                return result;
            }
            // Already open: bring that one to the front at once, before any of the window machinery is started here.
            bool created = true;
            if (!(args.Length > 0 && args[0].StartsWith("--")) || args[0]=="--safe") single = new Mutex(true, "Phos-SingleInstance", out created);
            if (!created)
            {
                if (!Native.ActivateExisting())
                    MessageBox.Show("Phos is already open. Look for it on the taskbar.", "Phos", MessageBoxButton.OK, MessageBoxImage.Information);
                return 0;
            }
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (s, e) =>
            {
                // Never crash in the middle of a service: log it, show it quietly in the status bar, keep going.
                Log.Write(e.Exception);
                var w = app.MainWindow as OperatorWindow;
                if (w != null) w.ShowError("Something went wrong, but you can keep going. The details were saved in the log.");
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write(e.ExceptionObject as Exception);

            // Test helpers: --render <file.pptx> <outdir> | --shot <songsFolder> <query> <out.png> | --notes-test
            Settings.Practice = args.Length == 1 && args[0] == "--practice";
            Settings.Safe = args.Length == 1 && args[0]=="--safe";
            Settings.NoSave = args.Length > 0 && args[0].StartsWith("--"); // (also keeps the tests out of the real log)
            if (args.Length >= 3 && args[0] == "--render") return Tools.RenderSlides(args[1], args[2], args.Length >= 4 ? args[3] : null);
            if (args.Length >= 4 && args[0] == "--shot") return Tools.Screenshot(app, args[1], args[2], args[3]);
            if (args.Length >= 1 && args[0] == "--notes-test") return Tools.NotesTest();
            if (args.Length >= 2 && args[0] == "--operator-test") return OperatorWindow.OperatorTest(args[1], args.Contains("--stress"));
            if (args.Length >= 2 && args[0] == "--screens-test") return Tools.ScreensTest(args[1]);
            if (args.Length >= 2 && args[0] == "--help-test") return OperatorWindow.HelpTest(args[1]);
#if !PHOS_DESKTOP
            if (args.Length >= 2 && args[0] == "--lyrics-test") return LyricsTest.Run(args);
#endif

            // Keep the screen awake while the program is open (no sleep or screen saver mid-song).
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS | Native.ES_DISPLAY_REQUIRED | Native.ES_SYSTEM_REQUIRED);
            // Opens full size straight away (maximising it once it was already on the screen made it visibly jump).
            var win = new OperatorWindow { WindowState = WindowState.Maximized };
            app.Run(win);
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
            GC.KeepAlive(single);
            return 0;
        }
    }

    /// <summary>Time that only ever moves forward. The PC clock can jump (Windows time sync after waking up, daylight saving,
    /// someone setting the date); "was that click a moment ago?" must not break when it does.</summary>
    static class Clock
    {
        static readonly DateTime start = DateTime.Now;
        static readonly System.Diagnostics.Stopwatch run = System.Diagnostics.Stopwatch.StartNew();
        public static DateTime Now { get { return start + run.Elapsed; } }
    }

    static class Native
    {
        public const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;
        [DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr devmode, int flags, uint access, IntPtr sa);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(IntPtr h);

        public static void UseTestDesktop()
        {
            IntPtr d = CreateDesktop("PhosTest-" + System.Diagnostics.Process.GetCurrentProcess().Id, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000 /*GENERIC_ALL*/, IntPtr.Zero);
            if (d == IntPtr.Zero || !SetThreadDesktop(d)) Console.WriteLine("(could not make a test desktop, error " + Marshal.GetLastWin32Error() + ": running on the real one)");
        }
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int idx, int value);
        [DllImport("user32.dll")] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);

        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_FRAMECHANGED = 0x20;

        /// <summary>Moves a window to an exact rectangle in screen pixels (works across monitors with different scaling).</summary>
        public static void Place(Window w, System.Drawing.Rectangle r, bool topmost)
        {
            var h = new WindowInteropHelper(w).EnsureHandle();
            SetWindowPos(h, topmost ? HWND_TOPMOST : IntPtr.Zero, r.X, r.Y, r.Width, r.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED);
        }

        /// <summary>Clicking the window never takes keyboard focus away from the operator screen.</summary>
        public static void MakeNoActivate(Window w)
        {
            var h = new WindowInteropHelper(w).EnsureHandle();
            const int GWL_EXSTYLE = -20, WS_EX_NOACTIVATE = 0x08000000;
            SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_NOACTIVATE);
        }

        /// <summary>Second launch: bring the copy that is already running to the front.</summary>
        public static bool ActivateExisting()
        {
            try
            {
                var me = System.Diagnostics.Process.GetCurrentProcess();
                foreach (var p in System.Diagnostics.Process.GetProcessesByName(me.ProcessName))
                {
                    if (p.Id == me.Id) continue;
                    var h = p.MainWindowHandle;
                    if (h == IntPtr.Zero) continue;
                    if (IsIconic(h)) ShowWindow(h, 9 /*SW_RESTORE*/);
                    SetForegroundWindow(h);
                    return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>Puts the projector back on top (the taskbar or a pop-up can cover it, and it is never the active window).</summary>
        public static void KeepOnTop(Window w)
        {
            var h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2;
            SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

        /// <summary>Dark title bar to match the window (Windows 10 2004+ / Windows 11; ignored elsewhere).</summary>
        public static void TitleBar(Window w, bool dark)
        {
            try
            {
                var h = new WindowInteropHelper(w).EnsureHandle();
                int on = dark ? 1 : 0;
                if (DwmSetWindowAttribute(h, 20, ref on, 4) != 0) DwmSetWindowAttribute(h, 19, ref on, 4);
                int caption = dark ? 0x292520 : 0xFFFFFF; // COLORREF
                DwmSetWindowAttribute(h, 35, ref caption, 4);
            }
            catch { }
        }

        // Tells Windows the projector window is a full-screen presentation, so the taskbar stays off it.
        [ComImport, Guid("602D4995-B13A-429b-A66E-1935E44F4317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ITaskbarList2
        {
            void HrInit(); void AddTab(IntPtr h); void DeleteTab(IntPtr h); void ActivateTab(IntPtr h); void SetActiveAlt(IntPtr h);
            void MarkFullscreenWindow(IntPtr h, [MarshalAs(UnmanagedType.Bool)] bool full);
        }
        [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")] class TaskbarList { }

        public static void MarkFullscreen(Window w, bool full)
        {
            try
            {
                var tb = (ITaskbarList2)new TaskbarList();
                tb.HrInit();
                tb.MarkFullscreenWindow(new WindowInteropHelper(w).EnsureHandle(), full);
            }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);

        /// <summary>Where a window really is, in screen pixels.</summary>
        public static System.Drawing.Rectangle RectOf(Window w)
        {
            RECT r;
            var h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero || !GetWindowRect(h, out r)) return System.Drawing.Rectangle.Empty;
            return new System.Drawing.Rectangle(r.L, r.T, r.R - r.L, r.B - r.T);
        }

        [DllImport("user32.dll")] static extern bool EnableWindow(IntPtr h, bool enable);

        /// <summary>Test windows only: a disabled window can never become the active window or take the keyboard.</summary>
        public static void Disable(Window w) { EnableWindow(new WindowInteropHelper(w).EnsureHandle(), false); }

        public static int ExStyleOf(Window w) { return GetWindowLong(new WindowInteropHelper(w).Handle, -20); }

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        /// <summary>True when the window that has the keyboard is one of ours (the folder window, "Close Phos?").</summary>
        public static bool ForegroundIsMine()
        {
            try
            {
                IntPtr h = GetForegroundWindow();
                if (h == IntPtr.Zero) return false;
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                return pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            }
            catch { return false; }
        }

        public static double ScaleOf(Visual v)
        {
            try { return VisualTreeHelper.GetDpi(v).DpiScaleX; } catch { return 1; }
        }
    }

    /// <summary>Problems go to %LocalAppData%\Phos\log.txt instead of popping up mid-service.</summary>
    static class Log
    {
        // loaded by another program (a test harness), not started as itself
        static readonly bool hosted = System.Reflection.Assembly.GetEntryAssembly() != typeof(Log).Assembly;

        public static void Write(Exception ex) { if (ex != null) Write(ex.ToString()); }

        /// <summary>The log file: next to the test program for the self-tests, else in AppData\Local\Phos (About Phos shows it).</summary>
        public static string FilePath
        {
            get
            {
                bool test = Settings.NoSave || Settings.TestLog || hosted;
                string dir = test ? AppDomain.CurrentDomain.BaseDirectory : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Phos");
                return Path.Combine(dir, test ? "Phos-test.log.txt" : "log.txt");
            }
        }

        public static void Write(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                // The self-tests (any "--" command, Settings.NoSave) keep their own log next to the test program,
                // so the real log only ever holds what happened in a real service.
                string f = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                if (File.Exists(f) && new FileInfo(f).Length > 1000000) File.Delete(f);
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine + Environment.NewLine);
            }
            catch { }
        }
    }

    // ---------------------------------------------------------------- settings

    public partial class Settings
    {
        public string SongsFolder = "";
        public string Projector = "";   // monitor device name, "window", or "" = automatic
        public string ProjectorSig = ""; // what that monitor looked like when it was picked ("1024x768|second"): Windows can renumber screens
        public string Aspect = "4:3";   // screen shape: "4:3" or "16:9"
        public string KeepProjector = ""; // not in the file itself: the real choice, written while Projector is "window"
        public string Today = "";       // today's song list: "2026-12-20;2026-12-20|path|path" (the day it was last changed; the day it was last used, or empty)
        public static bool Safe;
        public static bool NoSave;      // self-tests never touch the real settings
        public static bool TestLog;     // a test that does save settings (to its own folder) still keeps out of the real log

        // Settings live next to the program when that folder is writable (portable), else in AppData.
        // A settings file placed next to the program in a read-only folder is still read, until the
        // AppData copy exists (made the first time something is changed).
        internal static string TestSettingsPath;
        static string LocalPath { get { return TestSettingsPath ?? Path.Combine(Update.Data, "Phos.settings.txt"); } }
        static string AppDataPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Phos", "settings.txt"); } }
        static bool? exeDirWritable;
        static bool LocalWritable { get { if (TestSettingsPath != null || Update.Root != null) return true; if (!exeDirWritable.HasValue) exeDirWritable = CanWrite(AppDomain.CurrentDomain.BaseDirectory); return exeDirWritable.Value; } }

        static string ReadPath
        {
            get
            {
                if (LocalWritable) return LocalPath;
                if (File.Exists(AppDataPath)) return AppDataPath;
                return LocalPath;
            }
        }

        static string WritePath
        {
            get
            {
                if (LocalWritable) return LocalPath;
                try { Directory.CreateDirectory(Path.GetDirectoryName(AppDataPath)); } catch { }
                return AppDataPath;
            }
        }

        /// <summary>A file kept in the same folder as the settings (the song-use list).</summary>
        public static string NextToSettings(string name) { return Path.Combine(Path.GetDirectoryName(WritePath), name); }

        /// <summary>The settings file in use (for the log).</summary>
        public static string Where { get { try { return ReadPath; } catch { return "?"; } } }

        static bool CanWrite(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        public static Settings Load()
        {
            var s = new Settings();
            if(Safe){ s.Projector="window"; s.Fade="off"; return s; }
            if (NoSave && !Practice && TestSettingsPath == null) return s;
            unreadable = false;
            try
            {
                string f = ReadPath;
                if (!File.Exists(f)) return s;
                // Another program can hold the file for a moment (virus scanner, cloud sync, backup): wait a little
                // rather than start as if nothing had ever been set up.
                var lines = new List<string>();
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (var rd = new StreamReader(fs, System.Text.Encoding.UTF8, true))
                        {
                            string l;
                            while ((l = rd.ReadLine()) != null) lines.Add(l);
                        }
                        break;
                    }
                    catch (FileNotFoundException) { return s; }
                    catch (DirectoryNotFoundException) { return s; }
                    catch (Exception ex)
                    {
                        lines.Clear();
                        if (attempt >= 5) { unreadable = true; Log.Write("The settings file could not be read: " + ex.Message); return s; }
                        Thread.Sleep(150);
                    }
                }
                foreach (var line in lines)
                {
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    if (k == "SongsFolder") s.SongsFolder = v.Trim('"').Trim(); // "Copy as path" in Windows adds quotes
                    else if (k == "Projector") s.Projector = v;
                    else if(k=="Catalog") { try { s.Catalog=XElement.Parse(v); } catch(Exception ex) { Log.Write(ex); } }
                    else if (k == "Destinations") s.ReadDestinations(v);
                    // Preserve only assignments actually saved by older installations.
                    else if (k == "Direct" && v!="") s.Destinations["Direct projector"]=v;
                    else if (k == "Sony" && v!="") s.Destinations["Sony / OBS"]=v;
                    else if (k == "ProjectorSig") s.ProjectorSig = v;
                    else if (k == "Profiles") s.ReadProfiles(v);
                    else if (k == "Theme") s.Dark = v == "Dark";
                    else if (k == "Aspect") s.Aspect = v == "16:9" ? "16:9" : "4:3";
                    else if (k == "Today") s.Today = v;
                    else if (k == "Fade") s.Fade = v == "off" ? "off" : v == "on" ? "on" : "";
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            // "window" (the small test preview) is never saved: on Sunday the projector must take over by itself
            string proj = Projector == "window" ? (KeepProjector ?? "") : Projector;
            if (NoSave) return;
            // The file was there at start but could not be read: don't replace what it holds with blanks.
            // (Choosing a songs folder is a fresh start, and is saved.)
            if (unreadable && string.IsNullOrEmpty(SongsFolder)) return;
            var lines = new[] { "Catalog="+Catalog.ToString(SaveOptions.DisableFormatting), "Destinations=" + DestinationData(), "SongsFolder=" + SongsFolder, "Projector=" + proj, "ProjectorSig=" + (proj == "" ? "" : ProjectorSig), "Aspect=" + Aspect, "Today=" + Today, "Fade=" + Fade, "Theme=" + (Dark ? "Dark" : "Light"), "Profiles=" + ProfileData() };
            try
            {
                // Written to a spare file first and swapped in, so a power cut never leaves half a settings file.
                string path = WritePath, tmp = path + ".tmp";
                File.WriteAllLines(tmp, lines);
                try { if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path); }
                catch { File.Copy(tmp, path, true); File.Delete(tmp); }
                unreadable = false;
            }
            catch
            {
                try { File.WriteAllLines(WritePath, lines); unreadable = false; } catch { }
            }
        }

        internal static bool unreadable;
    }

    // ---------------------------------------------------------------- song library

    public class SongEntry
    {
        public string Path, Search;
        public string Number { get; set; }   // properties so the song list can show them in columns
        public string Title { get; set; }
        public string Folder { get; set; }   // sub-folder it is in ("Hymnal", "Christmas\2024"), "" for the songs folder itself
        public string Hint { get; set; }     // the sub-folder, shown in the list only when another song has the same number or name
        public string Tip { get; set; }      // file name with its sub-folder, shown when the mouse rests on the row
        internal bool Old;                   // in a folder called Old, Archive, Backup...: listed after its namesakes
        internal bool Weak;                  // "500 Miles": only a space after the number, so it may be part of the title
        internal string normTitle, normTitleOf; // the search's working copy of Title, and the Title it was made from
        /// <summary>The number as the list shows it: "0004" reads "4" (typing 4, 04 or 0004 all still find it).</summary>
        public string ShownNumber { get { string n = (Number ?? "").TrimStart('0'); return n.Length == 0 || !char.IsDigit(n[0]) ? ((Number ?? "").Length > 0 ? "0" + n : "") : n; } }
        public override string ToString() { return Number.Length > 0 ? ShownNumber + " " + Title : Title; }
        // Found by its words (LyricIndex.Find): a copy of the library entry that knows the slide, and the words
        // around the match for the second line of its row (worked out only when the row is shown).
        internal SongEntry Original;
        internal int LyricSlide;
        internal Func<string> MakeWords;
        string words;
        public string Words { get { if (words == null && MakeWords != null) { try { words = MakeWords(); } catch { words = ""; } MakeWords = null; } return words; } }
        public bool IsLyric { get { return LyricSlide > 0; } }
        internal SongEntry Copy() { return (SongEntry)MemberwiseClone(); }
    }

    public static class Library
    {
        static readonly Regex NumTitle = new Regex(@"^\s*#?\s*([0-9]+[A-Za-z]?)(?=$|[\s\-–—._])(?![-–—./][0-9])(?!\s*(?:[&+]|and\s)\s*#?[0-9])[\s\-–—._]*(.*)$");
        // "Sing to God - 123": the number at the end, after a dash (up to 3 digits, so "Easter - 2024" is not song 2024)
        static readonly Regex TitleNum = new Regex(@"^(.*[^\s\-–—#])\s*[-–—]\s*#?\s*([0-9]{1,3}[A-Za-z]?)\s*$");
        static readonly Regex OldFolder = new Regex(@"(?:^|[\\/])(?:old|older|old (?:songs?|versions?|files?)|archive[sd]?|backups?|unused|retired|not used|do not use|trash)(?:$|[\\/])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static List<SongEntry> Scan(string folder)
        {
            var list = new List<SongEntry>();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return list;
            var files = new List<string>();
            CollectFiles(folder, files, 0);
            string root = folder.TrimEnd('\\', '/');
            foreach (var f in files)
            {
                string name = System.IO.Path.GetFileNameWithoutExtension(f);
                if (name.StartsWith("~$") || name.StartsWith("._")) continue; // PowerPoint lock files / Mac junk
                var m = NumTitle.Match(name);
                var e = new SongEntry { Path = f, Hint = "" };
                if (m.Success) { e.Number = m.Groups[1].Value; e.Title = m.Groups[2].Value.Trim(); e.Weak = !name.TrimStart().StartsWith("#") && Regex.IsMatch(name.Substring(m.Groups[1].Index + m.Groups[1].Length), @"^\s+[^\s\-–—._]"); }
                else if ((m = TitleNum.Match(name)).Success) { e.Number = m.Groups[2].Value; e.Title = m.Groups[1].Value.Trim(); }
                else { e.Number = ""; e.Title = name.Trim(); }
                if (e.Title.Length == 0) e.Title = name.Trim();
                // plain text work, no Path calls: those refuse very long paths
                int cut = f.LastIndexOfAny(new[] { '\\', '/' });
                e.Folder = cut > root.Length && f.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? f.Substring(root.Length, cut - root.Length).Trim('\\', '/') : "";
                e.Tip = f.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? f.Substring(root.Length).TrimStart('\\', '/') : f;
                e.Old = OldFolder.IsMatch(e.Folder);
                e.Search = Normalize(e.Number + " " + e.Title); // before the hint, so "open" or "save" don't find every .ppt
                if (IsOldPpt(f)) e.Title += " (old .ppt)"; // opening it explains what to do
                list.Add(e);
            }
            list.Sort(Compare);
            // Songs that share a number (Hymnal\245 and Chorus\245) or a name show their folder, so the operator can tell them apart.
            foreach (var g in list.GroupBy(x => x.Number.Length > 0 ? "#" + Bare(x.Number).ToLowerInvariant() : x.Search))
            {
                var same = g.ToList();
                if (same.Count > 1) foreach (var x in same) x.Hint = x.Folder;
            }
            return list;
        }

        /// <summary>.pptx, .ppsx (saved as a show) and .pptm are the same inside; old .ppt is listed so it can be found and converted.</summary>
        public static bool IsSongFile(string path)
        {
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            string name = System.IO.Path.GetFileName(path);
            if (name.StartsWith("~$") || name.StartsWith("._")) return false;
            return ext == ".pptx" || ext == ".ppsx" || ext == ".pptm" || ext == ".ppt" || ext == ".pps";
        }

        public static bool IsOldPpt(string path)
        {
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            return ext == ".ppt" || ext == ".pps";
        }

        // Walks sub-folders but skips ones we can't read instead of giving up on everything.
        static readonly HashSet<string> deepLogged = new HashSet<string>();

        static void CollectFiles(string dir, List<string> files, int depth)
        {
            try { files.AddRange(Directory.GetFiles(dir, "*.pp*").Where(IsSongFile)); } catch { }
            if (depth > 12) { if (deepLogged.Add(dir)) Log.Write("Folders nested too deep, skipped below: " + dir); return; }
            string[] subs;
            try { subs = Directory.GetDirectories(dir); } catch { return; }
            foreach (var d in subs) CollectFiles(d, files, depth + 1);
        }

        static int Compare(SongEntry a, SongEntry b)
        {
            long na, nb;
            bool ha = long.TryParse(LeadingDigits(a.Number), out na); // (no Regex here: sorting 5,000 songs calls this 60,000 times)
            bool hb = long.TryParse(LeadingDigits(b.Number), out nb);
            if (ha && hb && na != nb) return na.CompareTo(nb);
            if (ha != hb) return ha ? -1 : 1;
            // the same number twice: the copy in an "Old" or "Archive" folder comes second
            if (ha && a.Old != b.Old) return a.Old ? 1 : -1;
            if (ha && string.Equals(Bare(a.Number), Bare(b.Number), StringComparison.OrdinalIgnoreCase))
            {
                // "500 - Zion Song" before "500 Miles" (which may not be song 500 at all), then the songs folder itself before a folder inside it
                if (a.Weak != b.Weak) return a.Weak ? 1 : -1;
                if ((a.Folder.Length == 0) != (b.Folder.Length == 0)) return a.Folder.Length == 0 ? -1 : 1;
            }
            int c = string.Compare(a.Number, b.Number, StringComparison.OrdinalIgnoreCase);
            if (c == 0) c = string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
            if (c == 0 && a.Old != b.Old) c = a.Old ? 1 : -1;
            // never a tie: the same files always come out in the same order, so "245" always opens the same one
            return c != 0 ? c : string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The digits 0-9 at the start ("245" of "245b"), "" if none.</summary>
        static string LeadingDigits(string s)
        {
            int i = 0;
            while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
            return s.Substring(0, i);
        }

        /// <summary>Normalize(Title) without the spaces round it, worked out once per title (each key press used to redo it for every match).</summary>
        static string NormTitle(SongEntry e)
        {
            string t = e.Title;
            if (!ReferenceEquals(e.normTitleOf, t)) { e.normTitle = Normalize(t).Trim(); e.normTitleOf = t; }
            return e.normTitle;
        }

        public static string Normalize(string s)
        {
            // Lower case, no accents, punctuation or apostrophes: "God's" matches "gods", "senor" matches "Señor",
            // and "10000" matches "10,000 Reasons".
            var sb = new System.Text.StringBuilder();
            string d = s.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
            for (int i = 0; i < d.Length; i++)
            {
                char ch = d[i];
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
                if (ch == '\'' || ch == '’') continue;
                if ((ch == ',' || ch == '.') && i > 0 && i + 1 < d.Length && char.IsDigit(d[i - 1]) && char.IsDigit(d[i + 1])) continue;
                sb.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' '); // (again: a Turkish İ only becomes a plain I once its dot is taken off)
            }
            return " " + Regex.Replace(sb.ToString(), @"\s+", " ").Trim() + " ";
        }

        static string Bare(string n) { var t = n.TrimStart('0'); return t.Length == 0 && n.Length > 0 ? "0" : t; }

        /// <summary>"#4", "Hymn 4", "No. 4", "4." all mean song 4, the way bulletins print it.</summary>
        public static string CleanQuery(string q)
        {
            q = (q ?? "").Trim();
            q = Regex.Replace(q, @"^(?:#|(?:no|number|hymn|song)\.?\s*#?)\s*(?=[0-9])", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            q = Regex.Replace(q, @"\.pp(?:tx|sx|tm|t|s)$", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); // a pasted file name
            if (Regex.IsMatch(q, @"^[0-9]+[A-Za-z]?\.$")) q = q.TrimEnd('.');
            return q.Trim();
        }

        /// <summary>True when a search has nothing to look for (empty, or only "#", "-" and such).</summary>
        public static bool IsBlankQuery(string q)
        {
            return Normalize(CleanQuery(q)).Trim().Length == 0;
        }

        public static List<SongEntry> Find(List<SongEntry> all, string query)
        {
            bool approx;
            return Find(all, query, out approx);
        }

        /// <summary>True when a and b differ by one letter at most (one wrong, missing, extra, or two swapped).</summary>
        static bool OneOff(string a, string b)
        {
            if (Math.Abs(a.Length - b.Length) > 1) return false;
            int i = 0;
            while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
            if (i == a.Length && i == b.Length) return true;
            string ra = a.Substring(i), rb = b.Substring(i);
            if (ra.Length == rb.Length)
                return ra.Substring(1) == rb.Substring(1)
                    || (ra.Length >= 2 && ra[0] == rb[1] && ra[1] == rb[0] && ra.Substring(2) == rb.Substring(2));
            return ra.Length > rb.Length ? ra.Substring(1) == rb : rb.Substring(1) == ra;
        }

        /// <summary>A typed word of 4+ letters that is one letter off the start of a word in the title ("faithfull", "amzing").</summary>
        static bool Near(string w, string search)
        {
            if (w.Length < 4 || char.IsDigit(w[0])) return false;
            foreach (var t in search.Split(' '))
            {
                if (t.Length < w.Length - 1 || t[0] != w[0]) continue;
                for (int len = w.Length - 1; len <= w.Length + 1 && len <= t.Length; len++)
                    if (OneOff(w, t.Substring(0, len))) return true;
            }
            return false;
        }

        /// <summary>approx is true when nothing matched as typed and the list holds the closest songs instead
        /// (a typo, or one wrong word). The caller must not open one of those without the operator choosing it.</summary>
        public static List<SongEntry> Find(List<SongEntry> all, string query, out bool approx)
        {
            approx = false;
            query = CleanQuery(query);
            if (query.Length == 0) return all.ToList();
            if (Regex.IsMatch(query, @"^[0-9]+[A-Za-z]?$"))
            {
                string q = Bare(query).ToLowerInvariant();
                var exact = all.Where(e => Bare(e.Number).ToLowerInvariant() == q).ToList();
                var exactSet = new HashSet<SongEntry>(exact);
                var starts = all.Where(e => !exactSet.Contains(e) && Bare(e.Number).ToLowerInvariant().StartsWith(q)).ToList();
                var startSet = new HashSet<SongEntry>(starts);
                var inTitle = all.Where(e => !exactSet.Contains(e) && !startSet.Contains(e) && e.Search.Contains(" " + query.ToLowerInvariant())).ToList();
                return exact.Concat(starts).Concat(inTitle).ToList();
            }
            var nq = Normalize(query).Trim();
            if (nq.Length == 0) return new List<SongEntry>(); // only punctuation ("#", "-"): nothing, not everything
            var words = nq.Split(' ');
            // a word that is a number also matches the song number ("4 amazing" finds 004 Amazing Grace)
            var hits = all.Where(e => words.All(w => e.Search.Contains(" " + w)
                || (e.Number.Length > 0 && Regex.IsMatch(w, "^[0-9]+$") && Bare(w) == Bare(e.Number).ToLowerInvariant()))).ToList();
            if (hits.Count == 0)
            {
                // "oh come" finds "O Come", "grace and peace" finds "Grace & Peace", "the old rugged cross" finds "Old Rugged Cross"
                var loose = words.Where(w => w != "and" && w != "the" && w != "a").Select(w => w == "oh" ? "o" : w).ToArray();
                if (loose.Length > 0 && !loose.SequenceEqual(words))
                    hits = all.Where(e => loose.All(w => e.Search.Contains(" " + w))).ToList();
                if (hits.Count == 0 && nq.Length >= 4)
                {
                    // Nothing as typed: offer the closest. One word may be a letter off ("amzing grace"),
                    // or, with three or more words, one word may be wrong altogether ("how grate thou art").
                    var close = new List<SongEntry>(); var rest = new List<SongEntry>();
                    foreach (var e in all)
                    {
                        string bad = null; int misses = 0;
                        foreach (var w in words) if (!e.Search.Contains(" " + w)) { misses++; bad = w; if (misses > 1) break; }
                        if (misses != 1) continue;
                        if (Near(bad, e.Search)) close.Add(e);
                        else if (words.Length >= 3) rest.Add(e);
                    }
                    hits = close.Concat(rest).ToList();
                    approx = hits.Count > 0;
                    return hits;
                }
            }
            // Titles that start with the typed words first.
            var first = new List<SongEntry>(); var later = new List<SongEntry>();
            foreach (var e in hits) ((" " + NormTitle(e)).StartsWith(" " + nq) ? first : later).Add(e);
            first.AddRange(later);
            return first;
        }
    }

    /// <summary>Lets a Windows Forms dialog open in front of this window, not behind it.</summary>
    class OwnerHandle : WinForms.IWin32Window
    {
        readonly IntPtr h;
        public OwnerHandle(Window w) { h = new WindowInteropHelper(w).Handle; }
        public IntPtr Handle { get { return h; } }
    }

    /// <summary>Windows' own "pick a folder" window (the Explorer-style one, Vista and later).</summary>
    static class FolderPicker
    {
        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class FileOpenDialog { }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr specs);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
            void AddPlace(IShellItem item, int place);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string ext);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid iid, out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

        /// <summary>The chosen folder, or null when the person cancelled. Throws if Windows cannot show the window
        /// (the caller then uses the older folder tree).</summary>
        public static string Show(Window owner, string title, string startFolder)
        {
            const uint FOS_NOCHANGEDIR = 0x8, FOS_PICKFOLDERS = 0x20, FOS_FORCEFILESYSTEM = 0x40, FOS_PATHMUSTEXIST = 0x800;
            const uint SIGDN_FILESYSPATH = 0x80058000;
            const int Cancelled = unchecked((int)0x800704C7);
            var dlg = (IFileDialog)new FileOpenDialog();
            try
            {
                uint options;
                dlg.GetOptions(out options);
                dlg.SetOptions(options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_NOCHANGEDIR);
                dlg.SetTitle(title);
                if (!string.IsNullOrEmpty(startFolder))
                {
                    try
                    {
                        IShellItem at;
                        var iid = typeof(IShellItem).GUID;
                        SHCreateItemFromParsingName(startFolder, IntPtr.Zero, ref iid, out at);
                        dlg.SetFolder(at);
                    }
                    catch { } // it opens where Windows last left it
                }
                int hr = dlg.Show(new WindowInteropHelper(owner).Handle);
                if (hr == Cancelled) return null;
                if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                IShellItem picked;
                dlg.GetResult(out picked);
                string path;
                picked.GetDisplayName(SIGDN_FILESYSPATH, out path);
                return path;
            }
            finally { Marshal.FinalReleaseComObject(dlg); }
        }
    }

    /// <summary>One monitor. The real ones come from Windows; the self-test supplies made-up ones.</summary>
    public class ScreenInfo
    {
        public string DeviceName, Identity, Model;
        public System.Drawing.Rectangle Bounds, WorkingArea;
        public bool Primary;

        public static List<ScreenInfo> Fake; // set only by --screens-test

        public static ScreenInfo[] All()
        {
            if (Fake != null) return Fake.ToArray();
            return WinForms.Screen.AllScreens.Select(s => new ScreenInfo { DeviceName = s.DeviceName, Bounds = s.Bounds, WorkingArea = s.WorkingArea, Primary = s.Primary }).Select(Displays.Describe).ToArray();
        }

        public static ScreenInfo Of(Window w)
        {
            var all = All();
            if (Fake == null)
            {
                string name = WinForms.Screen.FromHandle(new WindowInteropHelper(w).Handle).DeviceName;
                return all.FirstOrDefault(s => s.DeviceName == name) ?? all.FirstOrDefault(s => s.Primary) ?? all[0];
            }
            var r = Native.RectOf(w);
            var mid = new System.Drawing.Point(r.X + r.Width / 2, r.Y + r.Height / 2);
            return all.FirstOrDefault(s => s.Bounds.Contains(mid)) ?? all.FirstOrDefault(s => s.Primary) ?? all[0];
        }
    }

    // ---------------------------------------------------------------- projector window

    public class DisplayWindow : Window
    {
        readonly Grid root = new Grid { Background = Brushes.Black };
        readonly Border cover = new Border { Background = Brushes.Black, Opacity = 0, IsHitTestVisible = false };
        readonly Border logoLayer = new Border { Opacity = 0, IsHitTestVisible = false };
        readonly Image guestImage = new Image { Stretch=Stretch.Uniform };
        readonly Border guestLayer = new Border { Background=Brushes.Black, Visibility=Visibility.Collapsed };
        public void SetGuest(bool visible,ImageSource frame)
        {
            guestImage.Source=frame;
            guestLayer.Visibility=visible ? Visibility.Visible : Visibility.Collapsed;
        }
        internal bool GuestVisible { get { return guestLayer.Visibility==Visibility.Visible; } }
        internal ImageSource GuestImage { get { return guestImage.Source; } }
        readonly Grid content = new Grid(); // the slide; for a moment two of them while one fades into the next
        public string Monitor; // device name when full screen, null when a small window

        /// <summary>Fade between slides (Projector menu). Never on the operator's own screen.</summary>
        public bool Fade;
        public const int SlideFadeMs = 200, BlankFadeMs = 120;
        public int FadesStarted; // (for the self-test: on a busy computer a fade can be over before the test looks)

        public DisplayWindow()
        {
            Title = "Phos - Projector";
            Background = Brushes.Black;
            ShowActivated = false;
            ShowInTaskbar = false;
            root.Children.Add(content);
            guestLayer.Child=guestImage;
            root.Children.Add(guestLayer);
            root.Children.Add(logoLayer);
            root.Children.Add(cover);
            Content = root;
            // Start off-screen so nothing flashes on the main screen before it is placed.
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000; Top = -32000; Width = 320; Height = 180;
            SourceInitialized += (s, e) =>
            {
                Native.MakeNoActivate(this);
                // never a white flash on the projector before the first slide is drawn
                var src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                if (src != null && src.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Black;
            };
            // Win+D or "show desktop" must not hide the projector; pop-ups must not stay over it.
            StateChanged += (s, e) => { if (WindowState != WindowState.Normal) WindowState = WindowState.Normal; }; // (maximised too: a double-click on the small window's title bar would cover the operator's screen)
            topTimer.Tick += (s, e) =>
            {
                if (Monitor == null || !IsVisible) return;
                // something moved or resized it (a scaling change, a window tool): back to the whole screen, no F5 needed
                if (!wanted.IsEmpty && Native.RectOf(this) != wanted) Native.Place(this, wanted, true);
                Native.KeepOnTop(this);
            };
            topTimer.Start();
            Closed += (s, e) => { gone = true; topTimer.Stop(); };
        }

        readonly DispatcherTimer topTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        bool gone; // closed
        System.Drawing.Rectangle wanted; // the screen it should fill (empty while it is a small window)

        /// <summary>Holds off "back on top" for 3 seconds (the Identify numbers must stay visible on this screen).</summary>
        public void PauseTop() { topTimer.Stop(); topTimer.Start(); }

        public void ShowSlide(FrameworkElement slide) { ShowSlide(slide, null); }

        /// <summary>Puts a slide up. id says which slide it is ("file#3"): the same one again (a new shape, the projector
        /// plugged back in) is swapped in at once; another one fades in when Fade is on. The new slide is in place the
        /// moment this returns: a fade only changes how it looks for 0.2 s, never which slide ends up showing.</summary>
        public void ShowSlide(FrameworkElement slide, string id)
        {
            bool animate = Fade && slide != null && id != null && id != shownId && content.Children.Count > 0 && !covered && IsVisible;
            shownId = slide == null ? null : id;
            SettleSlides(); // a fade still running ends now: the newest slide always wins
            if (slide == null) { content.Children.Clear(); return; }
            var layer = new Viewbox { Child = slide, Stretch = Stretch.Uniform };
            if (!animate) { content.Children.Clear(); content.Children.Add(layer); return; }
            FadesStarted++;
            content.Children.Add(layer); // over the old one, which goes once this is fully in
            // both slides are drawn once into a picture for the fade, instead of every one of its frames
            foreach (UIElement c in content.Children) c.CacheMode = new BitmapCache { SnapsToDevicePixels = true };
            var an = new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(SlideFadeMs)) { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop };
            an.Completed += (s, e) => { if (content.Children.Count > 0 && content.Children[content.Children.Count - 1] == layer) SettleSlides(); };
            layer.BeginAnimation(OpacityProperty, an);
        }

        public void SettleSlides()
        {
            int n = content.Children.Count;
            if (n == 0) return;
            content.Children[n - 1].BeginAnimation(OpacityProperty, null);
            content.Children[n - 1].CacheMode = null; // (drawn directly again: always sharp)
            while (content.Children.Count > 1) content.Children.RemoveAt(0);
        }

        string shownId;
        bool covered;
        readonly HashSet<UIElement> fading = new HashSet<UIElement>(); // black/white or logo still fading (for the self-tests)
        readonly object[] fadingWith = new object[2];
        string coverKind = "none";

        public bool HasSlide { get { return content.Children.Count > 0; } }
        public bool Covered { get { return covered; } }

        public void SetCover(Brush color) { SetCover(color, null, null, 4.0 / 3.0); } // null = show the slide

        /// <summary>Black, white, or the church's logo over the slide (logo given: color is ignored); nothing = the slide.</summary>
        public void SetCover(Brush color, ImageSource logo, Brush logoBack, double aspect)
        {
            bool showLogo = logo != null, blank = !showLogo && color != null;
            if (showLogo)
            {
                logoLayer.Background = logoBack ?? Brushes.Black;
                logoLayer.Child = LogoPicture(logo, aspect);
            }
            if (blank) cover.Background = color; // (white to black while blanked: the colour just changes)
            FadeTo(cover, blank ? 1 : 0);
            FadeTo(logoLayer, showLogo ? 1 : 0);
            covered = showLogo || blank;
            coverKind = showLogo ? "logo" : !blank ? "none" : color == Brushes.White ? "white" : "black";
        }

        /// <summary>The logo, as large as fits inside the slide shape (4:3 or 16:9), in the middle of the screen.</summary>
        public static FrameworkElement LogoPicture(ImageSource logo, double aspect)
        {
            var img = new Image { Source = logo, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var frame = new Grid { Width = 1000 * aspect, Height = 1000 };
            frame.Children.Add(img);
            return new Viewbox { Child = frame, Stretch = Stretch.Uniform };
        }

        void FadeTo(UIElement el, double to)
        {
            double now = (double)el.GetValue(OpacityProperty); // (mid-fade: where it is right now)
            el.Opacity = to;
            if (!Fade || !IsVisible || Math.Abs(now - to) < 0.01) { el.BeginAnimation(OpacityProperty, null); fading.Remove(el); return; }
            var an = new System.Windows.Media.Animation.DoubleAnimation(now, to, TimeSpan.FromMilliseconds(BlankFadeMs * Math.Abs(to - now)))
                { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop };
            an.Completed += (s, e) => { if (fading.Contains(el) && fadingWith[el == cover ? 0 : 1] == an) fading.Remove(el); };
            fading.Add(el); fadingWith[el == cover ? 0 : 1] = an;
            el.BeginAnimation(OpacityProperty, an);
        }

        /// <summary>For the self-tests: which slide is up, what covers it, and whether a fade is still running.</summary>
        public string TestState()
        {
            double top = content.Children.Count == 0 ? 0 : (double)content.Children[content.Children.Count - 1].GetValue(OpacityProperty);
            double co = (double)cover.GetValue(OpacityProperty), lo = (double)logoLayer.GetValue(OpacityProperty);
            bool settled = content.Children.Count <= 1 && (content.Children.Count == 0 || top == 1)
                && co == (coverKind == "black" || coverKind == "white" ? 1 : 0) && lo == (coverKind == "logo" ? 1 : 0) && fading.Count == 0;
            return "slide=" + (shownId ?? "-") + " cover=" + coverKind + " layers=" + content.Children.Count + " opacity=" + top.ToString("0.##")
                + " coverOpacity=" + co.ToString("0.##") + "/" + lo.ToString("0.##") + (settled ? " settled" : " fading");
        }

        /// <summary>Takes over a whole monitor, like PowerPoint's slide show.</summary>
        public void TakeOver(ScreenInfo screen)
        {
            Monitor = screen.DeviceName;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            Cursor = Cursors.None;
            if (!IsVisible) Show();
            wanted = screen.Bounds;
            Native.Place(this, screen.Bounds, true);
            // Crossing to a monitor with different scaling makes Windows resize the window once; place it again at once
            // so the projector never shows a half-covered screen, and once more after things settle.
            if (Native.RectOf(this) != screen.Bounds) Native.Place(this, screen.Bounds, true);
            Native.MarkFullscreen(this, true);
            // A second pass after Windows finishes any scaling change between monitors.
            Dispatcher.BeginInvoke(new Action(() => { if (!gone && Monitor == screen.DeviceName) Native.Place(this, screen.Bounds, true); }), DispatcherPriority.Background);
        }

        /// <summary>A small always-on-top preview window (for testing on one screen).</summary>
        public void AsWindow(ScreenInfo screen, double scale, double aspect)
        {
            Monitor = null;
            wanted = System.Drawing.Rectangle.Empty;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.ToolWindow;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            Topmost = true;
            Cursor = null;
            if (!IsVisible) Show();
            Native.MarkFullscreen(this, false);
            // the chosen screen shape, bottom-left (over the end of the song list, not over the notes)
            int w = (int)(400 * scale), h = (int)(400 * scale / aspect) + (int)(24 * scale);
            var wa = screen.WorkingArea;
            var rect = new System.Drawing.Rectangle(wa.Left + (int)(12 * scale), wa.Bottom - h - (int)(40 * scale), w, h);
            Native.Place(this, rect, true);
            Dispatcher.BeginInvoke(new Action(() => { if (!gone && Monitor == null) Native.Place(this, rect, true); }), DispatcherPriority.Background);
        }
    }

    // ---------------------------------------------------------------- operator window

    public partial class OperatorWindow : Window
    {
        // palette
        const double RightWidth = 400; // the right column on any normal screen
        double rightWidth = RightWidth; // narrower on a short screen (FitRightColumn)
        double LiveWidth { get { return rightWidth - 28 - 1; } } // right column minus its margins and divider
        ColumnDefinition rightCol;
        Border topBarBorder;

        enum Mode { Find, Show }

        readonly Settings settings = Settings.Load();
        List<SongEntry> library = new List<SongEntry>();
        readonly List<SongEntry> recent = new List<SongEntry>();
        Presentation song;
        SongEntry songEntry;
        int live = 0;              // 1-based slide on screen, 0 = none
        Brush cover;               // null, black, white or LogoCover
        // the church's logo (logo.png or logo.jpg in the songs folder) shown in place of the slide: L, like B and W
        static readonly Brush LogoCover = new SolidColorBrush(Colors.Black);
        BitmapSource logo;         // null = no logo file: the Logo button is hidden and L is a plain letter
        Brush logoBack = Brushes.Black; // the colour around the logo: its own edge colour, else black
        string logoFile, logoStamp; // which file it came from, and its time and size when read
        readonly DispatcherTimer logoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        FileSystemWatcher logoWatcher;
        int logoRetries;
        string logoBad; // a logo file that could not be read, with its time and size
        string gotoDigits = "";    // PowerPoint-style "type 3, press Enter"
        Mode mode = Mode.Find;
        DisplayWindow display;
        FileSystemWatcher watcher;
        public bool TestMode;
        readonly DispatcherTimer rescanTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        readonly DispatcherTimer errorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };

        readonly TextBox search = new TextBox();
        readonly TextBlock searchHint = new TextBlock();
        readonly Border searchBorder = new Border();
        readonly ListBox results = new ListBox();
        readonly WrapPanel recentBar = new WrapPanel(), todayBar = new WrapPanel();
        readonly List<string> today = new List<string>(); // today's songs (file paths), in service order
        int todayPos = -1;                                  // which of them is open
        Border leftPanel;
        readonly TextBlock songTitle = new TextBlock(), status = new TextBlock(), countText = new TextBlock(), libraryText = new TextBlock();
        readonly WrapPanel sectionBar = new WrapPanel();
        readonly WrapPanel thumbs = new WrapPanel();
        readonly ScrollViewer thumbScroll = new ScrollViewer();
        readonly DockPanel outputPanel = new DockPanel { Margin = new Thickness(14, 12, 14, 0) };
        void RefreshTransport(double height)
        {
            transport.Visibility = song != null ? Visibility.Visible : Visibility.Collapsed;
        }

        readonly UniformGrid transport = new UniformGrid { Columns = 2, Margin = new Thickness(0, 10, 0, 4), Visibility = Visibility.Collapsed };
        readonly Grid details = new Grid { Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed };
        readonly Border livePreview = new Border(), nextPreview = new Border();
        readonly TextBlock liveInfo = new TextBlock(), gotoText = new TextBlock(), notesText = new TextBlock();
        readonly Border gotoBox = new Border();
        readonly Button outputSwitch = new Button();
        bool outputEnabled;
        bool OnAir { get { return outputEnabled && display!=null && display.Monitor!=null; } }
        readonly Button blackBtn = new Button(), whiteBtn = new Button(), logoBtn = new Button(), projectorBtn = new Button(), folderBtn = new Button(), btn43 = new Button(), btn169 = new Button();
        readonly List<Border> thumbFrames = new List<Border>();

        public OperatorWindow()
        {
            SetPalette(settings.Dark);
            Title = Settings.Practice ? "Phos — Practice only" : "Phos";
            // The minimum is what the window can be dragged down to, but WPF also lays a MAXIMISED window out no smaller than
            // this: on a screen with less room (1366x768 at 125% leaves about 1093x566) the status bar would be off the bottom.
            Width = 1280; Height = 780; MinWidth = 820; MinHeight = 450;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = BgDark;
            SnapsToDevicePixels = true;
            Foreground = Fg;
            FontFamily = UiFont;
            LoadTheme();
            FontSize = 15;
            Content = BuildLayout();
            SourceInitialized += (s, e) =>
            {
                Native.TitleBar(this, darkMode);
                var src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                if (src != null) src.AddHook(KeyMenuHook);
                // Match the first frame to the chosen theme.
                if (src != null && src.CompositionTarget != null) src.CompositionTarget.BackgroundColor = BgDark.Color;
            };
            songTitle.Text = IdleText;
            UpdateHint(); // the search box says what it is for from the very first moment, not only once a song has been opened
            ((FrameworkElement)Content).SizeChanged += (s, e) => FitRightColumn();
            songTitle.Foreground = FgDim; songTitle.FontSize = 16; songTitle.FontWeight = FontWeights.Normal;
            UpdateLiveInfo();

            PreviewKeyDown += OnPreviewKeyDown;
            PreviewTextInput += OnPreviewTextInput;
            PreviewMouseDown += OnWindowMouseDown;
            PreviewMouseUp += (s,e)=>{
                if(!deferWorkspace) return;
                Dispatcher.BeginInvoke(new Action(()=>{deferWorkspace=false; Workspace();}),DispatcherPriority.Input);
            };
            LostMouseCapture += (s,e)=>{ if(deferWorkspace && Mouse.LeftButton!=MouseButtonState.Pressed) {deferWorkspace=false;Workspace();} };
            LoadToday();
            ApplyOperator();
            Loaded += (s, e) => { UpdateAspect(); if (!TestMode) { Startup(); StartUpdates(); } };
            Activated += (s, e) => { if (keyboardAway) { keyboardAway = false; UpdateStatus(); } RestoreFocus(); };
            // (after Windows has finished switching, so the window that took the keyboard can be looked at)
            Deactivated += (s, e) => Dispatcher.BeginInvoke(new Action(NoteKeyboardAway), DispatcherPriority.ApplicationIdle);
            Closed += (s, e) =>
            {
                closed = true;
                ReleaseGuest();
                roomTimer.Stop();
                if(room!=null) room.Dispose();
                patternTimer.Stop();
                ClearRecovery();
                slowTimer.Stop(); rescanTimer.Stop(); displayTimer.Stop(); letterTimer.Stop(); errorTimer.Stop(); logoTimer.Stop();
                if (display != null) display.Close();
                if (watcher != null) watcher.Dispose();
                if (logoWatcher != null) logoWatcher.Dispose();
                lyrics.Stop(); lyricsTimer.Stop();
                SongUse.Flush(1500); // the last song's line, if it is still being written
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
            };
            lyricsTimer.Tick += (s, e) => { lyricsTimer.Stop(); if (!closed && !folderMissing && library.Count > 0) RefreshLyrics(); };
            rescanTimer.Tick += (s, e) => { rescanTimer.Stop(); Rescan(false); };
            letterTimer.Tick += (s, e) => CommitPendingLetter();
            errorTimer.Tick += (s, e) => { errorTimer.Stop(); status.Foreground = FgDim; UpdateStatus(); };
            logoTimer.Tick += (s, e) => { logoTimer.Stop(); ReadLogo(settings.SongsFolder, true); };
        }

        static Brush Hex(string h) { var b = (Brush)new BrushConverter().ConvertFromString(h); b.Freeze(); return b; }

        /// <summary>A tap on Alt (or F10) makes Windows put the keyboard into the window's title-bar menu: nothing shows,
        /// but the next Space opens that menu and the arrow keys walk through it instead of moving the slides, until Esc.
        /// This window has no menu bar, so that is switched off. Alt+Space (the window menu, asked for on purpose),
        /// Alt+F4 and Alt+Tab are not touched. Alt+letter is swallowed too: with no menu to go to, Windows only beeps.</summary>
        static IntPtr KeyMenuHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_SYSCOMMAND = 0x0112, SC_KEYMENU = 0xF100;
            if (msg == WM_SYSCOMMAND && (wParam.ToInt64() & 0xFFF0) == SC_KEYMENU && lParam.ToInt64() != ' ') handled = true;
            return IntPtr.Zero;
        }

        // ============================================================ layout
        //  Looks like a Windows tool for a dark sound booth: neutral greys, small corners, dividers
        //  instead of boxes. Color means something: red = on the screen now, amber = careful,
        //  steel blue = what you have selected.

        static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        static readonly FontFamily UiFont = new FontFamily("Segoe UI Variable Text, Segoe UI");
        const string GlyphDown = "", GlyphFolder = "", GlyphScreen = "";

        Border statusBar, coverOverlay;
        readonly Border coverLogo = new Border();
        TextBlock coverText;
        System.Windows.Shapes.Ellipse liveDot;

        UIElement BuildLayout()
        {
            var rootGrid = new Grid { Background = BgDark };
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rootGrid.RowDefinitions.Add(new RowDefinition());
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var top = new DockPanel { Margin = new Thickness(16, 9, 16, 9) };
            var leftTools = new StackPanel { Orientation = Orientation.Horizontal };
            var brand = Wordmark();
            leftTools.Children.Add(brand);
            leftTools.Children.Add(Divider());
            ToolAction(findTool,new TextBlock {Text="Find"},()=>{CloseOverlay();EnterFind(null);});
            leftTools.Children.Add(findTool);
            ToolAction(manageTool,new TextBlock {Text="Manage"},ShowManage);
            leftTools.Children.Add(manageTool);
            SetupConnect(leftTools);
            AddSettings(leftTools);
            ToolAction(todayTool, IconText("\uE8FD", "Today", false), ShowPlan);
            leftTools.Children.Add(todayTool);
            var helpTool = new Button();
            ToolAction(helpTool, IconText("\uE897", "Help", false), ShowHelp);
            leftTools.Children.Add(helpTool);
            ToolAction(appearance, null, ToggleAppearance);
            UpdateAppearanceButton();
            leftTools.Children.Add(appearance);
            top.Children.Add(leftTools);

            searchBorder.Background = BgPanel;
            searchBorder.BorderThickness = new Thickness(1); searchBorder.BorderBrush = Line;
            searchBorder.Padding = new Thickness(10, 3, 10, 3);
            searchBorder.Cursor = Cursors.IBeam;
            searchBorder.ToolTip = "Press F or Tab to find the next song by number, title or lyrics.";
            var searchGrid = new Grid();
            searchHint.Foreground = FgDim; searchHint.FontSize = 15; searchHint.VerticalAlignment = VerticalAlignment.Center;
            searchHint.IsHitTestVisible = false; searchHint.Margin = new Thickness(3, 0, 0, 0);
            search.FontSize = 21; search.Background = Brushes.Transparent; search.Foreground = Fg; search.BorderThickness = new Thickness(0);
            search.CaretBrush = Fg; search.VerticalContentAlignment = VerticalAlignment.Center;
            search.SelectionBrush = FocusRing; // drawn at 40% over the text: the darker blue hardly showed on the dark box
            System.Windows.Automation.AutomationProperties.SetName(search, "Find a song by number or name");
            System.Windows.Automation.AutomationProperties.SetName(results, "Songs");
            search.TextChanged += (s, e) => { UpdateHint(); Filter(); };
            search.GotKeyboardFocus += (s, e) => SetMode(Mode.Find);
            searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            searchGrid.ColumnDefinitions.Add(new ColumnDefinition());
            searchGrid.Children.Add(new TextBlock { Text = "\uE721", FontFamily = IconFont, Foreground = FgFaint,
                FontSize = 16, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false });
            Grid.SetColumn(searchHint, 1); Grid.SetColumn(search, 1);
            searchGrid.Children.Add(searchHint); searchGrid.Children.Add(search);
            searchBorder.Child = searchGrid;
            searchBorder.MouseLeftButtonDown += (s, e) => EnterFind(null);
            searchBorder.MinHeight = 42;
            searchBorder.Margin = new Thickness(14, 0, 14, 8);
            searchHint.TextTrimming = TextTrimming.CharacterEllipsis;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            // slide shape: a small two-way switch
            var shape = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            shapeArea = shape;
            whiteArea = whiteBtn;
            shape.Children.Add(new TextBlock { Text = "Shape", Foreground = FgDim, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            StyleButton(btn43, "4:3"); btn43.Click += (s, e) => SetAspect("4:3");
            StyleButton(btn169, "16:9"); btn169.Click += (s, e) => SetAspect("16:9");
            btn43.Margin = new Thickness(0); btn169.Margin = new Thickness(0);
            btn43.Padding = btn169.Padding = new Thickness(12, 7, 12, 7);
            btn43.MinWidth = btn169.MinWidth = 52;
            btn43.Height = btn169.Height = projectorBtn.Height = blackBtn.Height = whiteBtn.Height = 36; // one row, one height
            btn43.ToolTip = "Squarer screens. Pick this if slides show black bars above and below.";
            btn169.ToolTip = "Wide screens. Pick this if slides show black bars on the left and right.";
            shape.Children.Add(btn43); shape.Children.Add(btn169);
            buttons.Children.Add(shape);

            StyleButton(projectorBtn, IconText(GlyphScreen, "Projector", true));
            projectorBtn.Margin = new Thickness(14, 0, 0, 0);
            projectorBtn.Click += (s, e) => ShowProjectorMenu();
            projectorBtn.ToolTip = "Choose which screen the songs go to";
            System.Windows.Automation.AutomationProperties.SetName(projectorBtn, "Projector");
            projectorBtn.MaxWidth=183;
            buttons.Children.Add(projectorBtn);
            StyleButton(outputSwitch,"Start output");
            outputSwitch.Height=36;
            outputSwitch.Margin=new Thickness(6,0,0,0);
            outputSwitch.PreviewMouseLeftButtonDown+=(s,e)=>{ if(e.ClickCount>1) e.Handled=true; };
            outputSwitch.Click+=(s,e)=>ToggleOutput();
            buttons.Children.Add(outputSwitch);

            buttons.Children.Add(new Border { Width = 1, Background = Line, Margin = new Thickness(14, 4, 6, 4) });
            // (the 2nd click of a double-click must not undo the first: people who double-click everything would get no blank at all)
            StyleButton(blackBtn, Swatch("Black", Brushes.Black)); blackBtn.Click += (s, e) => { if (!TooSoon(lastCoverClick)) { lastCoverClick = Clock.Now; ToggleCover(Brushes.Black); } };
            StyleButton(whiteBtn, Swatch("White", Brushes.White)); whiteBtn.Click += (s, e) => { if (!TooSoon(lastCoverClick)) { lastCoverClick = Clock.Now; ToggleCover(Brushes.White); } };
            StyleButton(logoBtn, "Logo"); logoBtn.Click += (s, e) => { if (!TooSoon(lastCoverClick)) { lastCoverClick = Clock.Now; ToggleCover(LogoCover); } };
            blackBtn.MinWidth = 104; whiteBtn.MinWidth = 104; logoBtn.MinWidth = 104;
            logoBtn.Height = 36;
            logoBtn.Visibility = Visibility.Collapsed; // only once there is a logo file in the songs folder
            System.Windows.Automation.AutomationProperties.SetName(blackBtn, "Black screen");
            System.Windows.Automation.AutomationProperties.SetName(whiteBtn, "White screen");
            System.Windows.Automation.AutomationProperties.SetName(logoBtn, "Show the logo");
            System.Windows.Automation.AutomationProperties.SetName(btn43, "Screen shape 4:3");
            System.Windows.Automation.AutomationProperties.SetName(btn169, "Screen shape 16:9");
            blackBtn.BorderThickness = whiteBtn.BorderThickness = logoBtn.BorderThickness = new Thickness(1);
            blackBtn.BorderBrush = whiteBtn.BorderBrush = logoBtn.BorderBrush = ButtonLine;
            blackBtn.ToolTip = "Blank the projector to black (press again to bring the slide back)";
            whiteBtn.ToolTip = "Blank the projector to white (press again to bring the slide back)";
            logoBtn.ToolTip = "Show the church logo instead of the slide (press again to bring the slide back)";
            buttons.Children.Add(blackBtn); buttons.Children.Add(whiteBtn); buttons.Children.Add(logoBtn);
            DockPanel.SetDock(buttons, Dock.Right);
            top.Children.Add(buttons);
            top.SizeChanged += (s, e) =>
            {
                tiny=top.ActualWidth<1300;
                connectTool.Visibility=top.ActualWidth<940 ? Visibility.Collapsed : Visibility.Visible;
                projectorBtn.MaxWidth=top.ActualWidth<930 ? 128 : 183;
                outputSwitch.Padding=new Thickness(top.ActualWidth<930 ? 5 : 10,5,top.ActualWidth<930 ? 5 : 10,5);
                shapeArea.Visibility=tiny || Pref.Simple ? Visibility.Collapsed : Visibility.Visible;
                helpTool.Visibility=top.ActualWidth<1100 ? Visibility.Collapsed : Visibility.Visible;
                bool compact = top.ActualWidth < 1280;
                narrowTools = top.ActualWidth < 1340;
                UpdateProfileButton();
                appearance.Visibility = top.ActualWidth < 1560 ? Visibility.Collapsed : Visibility.Visible;
                brand.Visibility = top.ActualWidth < 1450 ? Visibility.Collapsed : Visibility.Visible;
                leftTools.Children[1].Visibility = brand.Visibility;
                shape.Children[0].Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                todayTool.Content = compact ? (object)"Today" : IconText("\uE8FD", "Today", false);
                helpTool.Content = compact ? (object)"Help" : IconText("\uE897", "Help", false);
                btn43.MinWidth = btn169.MinWidth = compact ? 42 : 54;
                btn43.Padding = btn169.Padding = new Thickness(compact ? 4 : 12, 5, compact ? 4 : 12, 5);
                foreach (var b in new[] { blackBtn, whiteBtn, logoBtn })
                {
                    b.MinWidth = compact ? 62 : 92;
                    b.Padding = new Thickness(compact ? 5 : 12, 5, compact ? 5 : 12, 5);
                }
            };
            var topBar = topBarBorder = new Border { Child = top, Background = BgPanel, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 0, 1) };
            Grid.SetRow(topBar, 0);
            rootGrid.Children.Add(topBar);

            // --- main area: songs | this song | on screen
            var main = new Grid();
            main.ColumnDefinitions.Add(libraryColumn=new ColumnDefinition { Width = new GridLength(36, GridUnitType.Star), MinWidth = 230, MaxWidth = 320 });
            main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64, GridUnitType.Star) });
            main.ColumnDefinitions.Add(rightCol = new ColumnDefinition { Width = new GridLength(RightWidth) });

            // song list
            var resPanel = new DockPanel { Background = BgPanel };
            var libraryHead = new DockPanel { Margin = new Thickness(14, 14, 14, 10) };
            var previewButton = new Button();
            results.SelectionChanged += (s, e) => previewButton.Visibility = results.SelectedItem != null ? Visibility.Visible : Visibility.Hidden;
            previewButton.Visibility = Visibility.Hidden;
            StyleLink(previewButton, IconText("\uE890", "Preview", false));
            previewButton.Foreground = Accent;
            previewButton.FontSize = 14;
            previewButton.Padding = new Thickness(10, 4, 10, 4);
            previewButton.ToolTip = "Check the selected song privately (Ctrl+P)";
            previewButton.Click += (s, e) => PreviewSong(results.SelectedItem as SongEntry);
            DockPanel.SetDock(previewButton, Dock.Right);
            libraryHead.Children.Add(previewButton);
            libraryHead.Children.Add(new TextBlock { Text = "Songs", FontSize = 19, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            DockPanel.SetDock(libraryHead, Dock.Top);
            resPanel.Children.Add(libraryHead);
            DockPanel.SetDock(searchBorder, Dock.Top);
            resPanel.Children.Add(searchBorder);
            var listHead = new DockPanel { Margin = new Thickness(14, 1, 12, 8) };
            countText.Foreground = FgDim; countText.FontSize = 12.5; countText.VerticalAlignment = VerticalAlignment.Center;
            countText.TextWrapping = TextWrapping.Wrap; // its advice ("press Down to pick") must never be cut off by the narrow column
            countText.MaxHeight = 70; countText.TextTrimming = TextTrimming.CharacterEllipsis; // four lines at most (its own advice is one or two)
            listHead.Children.Add(countText);
            DockPanel.SetDock(listHead, Dock.Top);
            resPanel.Children.Add(listHead);
            todayBar.Margin = new Thickness(14, 0, 8, 4); todayBar.Visibility = Visibility.Collapsed;
            var todayScroll = Capped(todayBar, 180); // 5 rows of buttons; a 40-song list must not push the song list off a small screen
            todayArea = todayScroll;
            DockPanel.SetDock(todayScroll, Dock.Top);
            resPanel.Children.Add(todayScroll);
            recentBar.Margin = new Thickness(14, 0, 8, 8);
            var recentScroll = Capped(recentBar, 86);
            var recentFooter = new Border { Child = recentScroll, BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Line, Padding = new Thickness(0, 10, 0, 0) };
            recentArea = recentFooter;
            recentBar.IsVisibleChanged += (s, e) => { if (recentBar.Visibility != Visibility.Visible) recentFooter.Visibility = Visibility.Collapsed; };
            DockPanel.SetDock(recentFooter, Dock.Bottom);
            resPanel.Children.Add(recentFooter);
            resPanel.SizeChanged += (s, e) =>
            {
                todayScroll.MaxHeight = Math.Max(56, Math.Min(148, resPanel.ActualHeight * 0.22));
                recentScroll.MaxHeight = resPanel.ActualHeight < 500 ? 46 : 86;
            };
            results.Background = Brushes.Transparent; results.Foreground = Fg; results.BorderThickness = new Thickness(0);
            results.FontSize = 15; results.Padding = new Thickness(0, 0, 0, 4);
            results.Focusable = false; // the search box keeps the keyboard; the list is for clicking
            ScrollViewer.SetHorizontalScrollBarVisibility(results, ScrollBarVisibility.Disabled);
            VirtualizingStackPanel.SetIsVirtualizing(results, true);
            VirtualizingStackPanel.SetVirtualizationMode(results, VirtualizationMode.Recycling);
            results.ItemContainerStyle = ResultItemStyle();
            results.ItemTemplate = SongRowTemplate();
            results.SelectionChanged += (s, e) => UpdateSongPrompt();
            results.PreviewMouseLeftButtonDown += OnResultPress;
            results.PreviewMouseLeftButtonUp += OnResultClick;
            results.PreviewMouseRightButtonUp += OnResultRightClick;
            resPanel.Children.Add(results);
            var resBorder = leftPanel = new Border { Child = resPanel, BorderBrush = Line, BorderThickness = new Thickness(0, 0, 1, 0) };
            Grid.SetColumn(resBorder, 0);
            main.Children.Add(resBorder);

            // this song: title, verse buttons, slides
            var songPanel = new DockPanel { Margin = new Thickness(20, 14, 12, 0) };
            songTitle.FontSize = 24; songTitle.FontWeight = FontWeights.SemiBold; songTitle.Margin = new Thickness(0, 0, 0, 10);
            songTitle.TextWrapping = TextWrapping.Wrap;
            songTitle.MaxHeight = 92; songTitle.TextTrimming = TextTrimming.CharacterEllipsis; // three lines at most, then "..."
            var songHead = new DockPanel();
            DockPanel.SetDock(songHead, Dock.Top);
            BuildSongTools(songHead);
            songHead.Children.Add(songTitle);
            songPanel.Children.Add(songHead);
            var firstRun = BuildFirstRun(); // the getting-started steps, until a songs folder is chosen

            sectionBar.Margin = new Thickness(0, 0, 0, 10);
            var sectionScroll = Capped(sectionBar, 216); // 5 rows of verse buttons; a song with 60 parts must not push the slides off the screen
            songPanel.SizeChanged += (s, e) =>
            {
                sectionScroll.MaxHeight = Math.Min(216, Math.Max(52, songPanel.ActualHeight * 0.30));
                songTitle.MaxHeight = songPanel.ActualHeight < 400 ? 64 : 100;
            };
            DockPanel.SetDock(sectionScroll, Dock.Top);
            songPanel.Children.Add(sectionScroll);
            thumbScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            thumbScroll.Content = thumbs;
            thumbScroll.Focusable = true;           // holds the keyboard while a song is showing
            thumbScroll.FocusVisualStyle = null;
            thumbScroll.IsTabStop = false;
            thumbScroll.PreviewMouseDown += OnThumbAreaMouseDown;
            thumbScroll.SizeChanged += (s, e) =>
            {
                // window made smaller or larger: the slides re-flow to fill the width, and the slide on the screen stays in view
                if (FitThumbs()) Dispatcher.BeginInvoke(new Action(() => { if (!closed) HighlightLive(); }), DispatcherPriority.Loaded);
                else HighlightLive();
            };
            thumbs.HorizontalAlignment = HorizontalAlignment.Left;
            var workspace = new Grid();
            workspace.Children.Add(thumbScroll);
            workspace.Children.Add(servicePlan);
            workspace.Children.Add(BuildSongPrompt());
            var setupScroll = new ScrollViewer { Content = firstRun, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
            workspace.Children.Add(setupScroll);
            setupScroll.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding("Visibility") { Source = firstRun });
            songPanel.Children.Add(workspace);
            songWorkspace=songPanel;
            Grid.SetColumn(songPanel, 1);
            main.Children.Add(songPanel);

            // on screen now / next / notes
            var right = outputPanel;
            var rightTop = new StackPanel();
            var liveHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var dot = liveDot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = FgFaint, Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            liveHeader.Children.Add(dot);
            liveHeader.Children.Add(liveCaption=new TextBlock { Text = "Live", FontSize = 19, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            liveInfo.Foreground = FgDim; liveInfo.FontSize = 14; liveInfo.HorizontalAlignment = HorizontalAlignment.Right;
            liveInfo.VerticalAlignment = VerticalAlignment.Center; liveInfo.TextTrimming = TextTrimming.CharacterEllipsis;
            liveHeader.Children.Add(liveInfo);
            rightTop.Children.Add(liveHeader);
            var liveGrid = new Grid();
            livePreview.Background = Brushes.Black; livePreview.BorderBrush = Live; livePreview.BorderThickness = new Thickness(3);
            liveGrid.Children.Add(livePreview);
            // before the first slide: a quiet word inside the empty boxes, so they read as waiting, not broken
            // (only here: the projector itself stays plain black; the first slide replaces it)
            livePreview.Child = EmptyCaption("Waiting for a song");
            // what the projector shows while blanked: black or white, said in words
            coverText = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Hex("#111111"), TextAlignment = TextAlignment.Center };
            // on an amber label: at a half-second glance a blanked screen never looks like a slide that happens to be black or white
            var coverLabel = new Border { Child = coverText, Background = Hex("#FFC363"), Padding = new Thickness(18, 8, 18, 10), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var coverGrid = new Grid();
            coverGrid.Children.Add(coverLogo); // (the logo itself, under the label, while the logo is showing)
            coverGrid.Children.Add(coverLabel);
            coverOverlay = new Border { Child = coverGrid, Margin = new Thickness(3), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            liveGrid.Children.Add(coverOverlay);
            gotoBox.Background = BgPanel; gotoBox.Padding = new Thickness(18, 10, 18, 12);
            gotoBox.HorizontalAlignment = HorizontalAlignment.Center; gotoBox.VerticalAlignment = VerticalAlignment.Center; gotoBox.MaxWidth = LiveWidth - 32;
            gotoBox.BorderBrush = Accent; gotoBox.BorderThickness = new Thickness(1); gotoBox.Visibility = Visibility.Collapsed;
            gotoText.Foreground = Fg; gotoText.FontSize = 22; gotoText.TextAlignment = TextAlignment.Center; gotoText.TextWrapping = TextWrapping.Wrap;
            gotoBox.Child = gotoText;
            liveGrid.Children.Add(gotoBox);
            rightTop.Children.Add(liveGrid);
            DockPanel.SetDock(rightTop, Dock.Top);
            right.Children.Add(rightTop);

            var controls = transport;
            Action<string, Action> control = (label, action) =>
            {
                var button = new Button();
                StyleButton(button, IconText(label == "Previous" ? "\uE76B" : "\uE76C", label, false));
                System.Windows.Automation.AutomationProperties.SetName(button, label);
                if (label == "Next slide") { button.Background = Mark; button.Foreground = Brushes.White; button.BorderBrush = Mark; }
                button.Padding = new Thickness(2, 6, 2, 6);
                button.Margin = new Thickness(controls.Children.Count == 0 ? 0 : 4, 0, 0, 0);
                button.Click += (s, e) => action();
                controls.Children.Add(button);
            };
            control("Previous", () => StepByMouse(-1));
            control("Next slide", () => StepByMouse(1));
            rightTop.Children.Add(controls);
            nextCue=new TextBlock { FontSize=15,TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold,
                Margin=new Thickness(0,4,0,0),Visibility=Visibility.Collapsed };
            rightTop.Children.Add(nextCue);
            right.SizeChanged += (s, e) => RefreshTransport(right.ActualHeight);

            // next slide and notes side by side, so the notes keep their room on a short screen
            var below = details;
            below.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            below.ColumnDefinitions.Add(new ColumnDefinition());
            var nextCol = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
            var nextCap = Caption("Up next"); nextCap.Margin = new Thickness(0, 0, 0, 6);
            nextCol.Children.Add(nextCap);
            nextPreview.Width = 168; nextPreview.HorizontalAlignment = HorizontalAlignment.Left;
            nextPreview.Background = Brushes.Black; nextPreview.BorderBrush = Line; nextPreview.BorderThickness = new Thickness(2);
            nextPreview.Cursor = Cursors.Hand; nextPreview.ToolTip = "Click to go to the next slide";
            nextPreview.MouseLeftButtonUp += (s, e) => { if (!TooSoon(lastJump)) { lastJump = Clock.Now; Step(+1); } };
            nextPreview.Child = EmptyCaption("Next slide");
            nextCol.Children.Add(nextPreview);
            below.Children.Add(nextCol);
            var notesPanel = new DockPanel();
            var notesCap = Caption("Slide notes"); notesCap.Margin = new Thickness(0, 0, 0, 6);
            DockPanel.SetDock(notesCap, Dock.Top);
            notesPanel.Children.Add(notesCap);
            notesText.Foreground = Fg; notesText.FontSize = 15; notesText.TextWrapping = TextWrapping.Wrap; notesText.LineHeight = 22;
            notesPanel.Children.Add(new ScrollViewer { Content = notesText, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
            Grid.SetColumn(notesPanel, 1);
            below.Children.Add(notesPanel);
            right.Children.Add(below);
            var rightBorder = new Border { Child = right, Background = BgPanel, BorderBrush = Line, BorderThickness = new Thickness(1, 0, 0, 0) };
            mainOutput=rightBorder;
            notesPane=notesPanel;
            Grid.SetColumn(rightBorder, 2);
            main.Children.Add(rightBorder);
            AddDivider(main);
            main.Children.Add(BuildOverlay()); // Keys and mouse / About Phos (Help.cs)
            Grid.SetRow(main, 1);
            rootGrid.Children.Add(main);

            // status bar: messages on the left, the song folder on the right
            var bar = new DockPanel { Margin = new Thickness(14, 5, 6, 5) };
            StyleLink(folderBtn, IconText(GlyphFolder, "Songs folder", false));
            folderBtn.Click += (s, e) => ChooseFolder();
            folderBtn.ToolTip = "Choose the folder your song files are in";
            System.Windows.Automation.AutomationProperties.SetName(folderBtn, "Songs folder");
            AddFolderMenuButton(bar); // the small arrow beside it: Check songs folder, Song use report
            DockPanel.SetDock(folderBtn, Dock.Right);
            bar.Children.Add(folderBtn);
            updateBadge.Click+=(s,e)=>ShowUpdates();
            DockPanel.SetDock(updateBadge,Dock.Right);
            bar.Children.Add(updateBadge);
            libraryText.Foreground = FgFaint; libraryText.FontSize = 12.5; libraryText.VerticalAlignment = VerticalAlignment.Center;
            libraryText.Margin = new Thickness(12, 0, 6, 0); libraryText.TextTrimming = TextTrimming.CharacterEllipsis; libraryText.MaxWidth = 300; // messages matter more than the path
            DockPanel.SetDock(libraryText, Dock.Right);
            bar.Children.Add(libraryText);
            status.Foreground = FgDim; status.FontSize = 14; status.VerticalAlignment = VerticalAlignment.Center;
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            bar.Children.Add(status);
            statusBar = new Border { Child = bar, Background = BgStatus, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0) };
            Grid.SetRow(statusBar, 2);
            rootGrid.Children.Add(statusBar);
            return rootGrid;
        }

        /// <summary>A row of buttons that can grow (verse buttons, Today's list) never takes the whole column:
        /// past the given height it scrolls instead. Songs and lists of ordinary length are not affected.</summary>
        static ScrollViewer Capped(FrameworkElement panel, double maxHeight)
        {
            // one pixel of slack on the left and top, so the scroll area never shaves the soft edge off a button border
            var m = panel.Margin;
            panel.Margin = new Thickness(m.Left + 1, m.Top + 1, m.Right, m.Bottom);
            return new ScrollViewer { Content = panel, MaxHeight = maxHeight, Margin = new Thickness(-1, -1, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        }

        /// <summary>Faint words centred in an empty picture box (Live, Next) before anything is showing.</summary>
        static TextBlock EmptyCaption(string text)
        {
            return new TextBlock { Text = text, Foreground = Hex("#BAC4CD"), FontSize = 13, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4) };
        }

        static TextBlock Caption(string text)
        {
            return new TextBlock { Text = text, Foreground = FgDim, FontWeight = FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        }

        /// <summary>An icon from Windows' own icon font next to a label, optionally with a drop-down chevron.</summary>
        static UIElement IconText(string glyph, string text, bool chevron)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0) });
            var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            p.Children.Add(t);
            if (chevron) p.Children.Add(new TextBlock { Text = GlyphDown, FontFamily = IconFont, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 2, 0, 0), Opacity = 0.8 });
            return p;
        }

        /// <summary>A small keyboard key, so shortcuts read like the keys on the keyboard.</summary>
        static Border KeyCap(string key)
        {
            return new Border
            {
                BorderBrush = ButtonLine, BorderThickness = new Thickness(1, 1, 1, 2),
                Background = BgItem, Padding = new Thickness(5, 0, 5, 1), Margin = new Thickness(0, 0, 4, 0), MinWidth = 20,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = key, FontSize = 12.5, Foreground = Fg, HorizontalAlignment = HorizontalAlignment.Center }
            };
        }

        static DataTemplate SongRowTemplate()
        {
            // number in its own column (right-aligned, even digits) so a long list scans like a hymnal index
            var grid = new FrameworkElementFactory(typeof(Grid));
            var c1 = new FrameworkElementFactory(typeof(ColumnDefinition)); c1.SetValue(ColumnDefinition.WidthProperty, new GridLength(53));
            var c2 = new FrameworkElementFactory(typeof(ColumnDefinition));
            var c3 = new FrameworkElementFactory(typeof(ColumnDefinition)); c3.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
            grid.AppendChild(c1); grid.AppendChild(c2); grid.AppendChild(c3);
            var num = new FrameworkElementFactory(typeof(TextBlock));
            num.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("ShownNumber")); // "0004" reads "4": a padded number never overflows the column
            num.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            num.SetValue(TextBlock.MarginProperty, new Thickness(0, 0, 12, 0));
            num.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            num.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
            var title = new FrameworkElementFactory(typeof(TextBlock));
            title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Title"));
            title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            title.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("Tip"));
            // a song found by its words: the words, dim and smaller, on a second line under the title
            var words = new FrameworkElementFactory(typeof(TextBlock), "words");
            words.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Words"));
            words.SetValue(TextBlock.FontSizeProperty, 12.5);
            words.SetValue(TextBlock.OpacityProperty, 0.7);
            words.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            words.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            words.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("Words"));
            var titleStack = new FrameworkElementFactory(typeof(StackPanel));
            titleStack.SetValue(Grid.ColumnProperty, 1);
            titleStack.AppendChild(title); titleStack.AppendChild(words);
            // the sub-folder, only on songs that share their number or name with another ("245 ... Hymnal" / "245 ... Chorus")
            var hint = new FrameworkElementFactory(typeof(TextBlock), "hint");
            hint.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Hint"));
            hint.SetValue(Grid.ColumnProperty, 2);
            hint.SetValue(TextBlock.FontSizeProperty, 12.5);
            hint.SetValue(TextBlock.OpacityProperty, 0.6);
            hint.SetValue(TextBlock.MaxWidthProperty, 110.0);
            hint.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            hint.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            hint.SetValue(TextBlock.MarginProperty, new Thickness(8, 0, 0, 0));
            grid.AppendChild(num); grid.AppendChild(titleStack); grid.AppendChild(hint);
            var dt = new DataTemplate { VisualTree = grid };
            var lyric = new DataTrigger { Binding = new System.Windows.Data.Binding("IsLyric"), Value = true };
            lyric.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "words"));
            lyric.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top, "hint")); // the folder, beside the title
            lyric.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(8, 3, 0, 0), "hint"));
            dt.Triggers.Add(lyric);
            return dt;
        }

        static Style ResultItemStyle()
        {
            var st = new Style(typeof(ListBoxItem));
            st.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4, 0, 8, 0)));
            st.Setters.Add(new Setter(FrameworkElement.HeightProperty, 36.0)); // whole pixels: every row the same height
            st.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("PhosText")));
            st.Setters.Add(new Setter(UIElement.FocusableProperty, false));
            st.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
            var tpl = new ControlTemplate(typeof(ListBoxItem));
            var bd = new FrameworkElementFactory(typeof(Border), "bd");
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            var hov = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hov.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("PhosHover"), "bd"));
            tpl.Triggers.Add(hov);
            var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("PhosSelection"), "bd"));
            sel.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("PhosAccent")));
            sel.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            tpl.Triggers.Add(sel); // added last so "selected" wins over "hover"
            st.Setters.Add(new Setter(Control.TemplateProperty, tpl));
            // a song found by its words has a second line: a taller row (still whole pixels)
            var lyric = new DataTrigger { Binding = new System.Windows.Data.Binding("IsLyric"), Value = true };
            lyric.Setters.Add(new Setter(FrameworkElement.HeightProperty, 50.0));
            st.Triggers.Add(lyric);
            return st;
        }

        static void StyleButton(Button b, object content)
        {
            b.Content = content;
            b.Margin = new Thickness(8, 0, 0, 0);
            b.Padding = new Thickness(12, 7, 12, 7);
            b.FontSize = 14;
            b.Foreground = Fg;
            b.Background = BgItem;
            b.BorderThickness = new Thickness(1);
            b.BorderBrush = ButtonLine;
            b.FontWeight = FontWeights.SemiBold;
            b.Focusable = false; // buttons never steal the keyboard
            b.Cursor = Cursors.Hand;
            var tpl = new ControlTemplate(typeof(Button));
            var root = new FrameworkElementFactory(typeof(Grid));
            var bd = new FrameworkElementFactory(typeof(Border), "bd");
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            // hover lightens a little, like Windows' own buttons (a see-through white layer)
            var hl = new FrameworkElementFactory(typeof(Border), "hl");
            hl.SetValue(Border.BackgroundProperty, Hex("#207098A0"));
            hl.SetValue(UIElement.VisibilityProperty, Visibility.Hidden);
            hl.SetValue(UIElement.IsHitTestVisibleProperty, false);
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            cp.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
            root.AppendChild(bd); root.AppendChild(hl); root.AppendChild(cp);
            tpl.VisualTree = root;
            var hov = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hov.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "hl"));
            tpl.Triggers.Add(hov);
            var press = new Trigger { Property = Button.IsPressedProperty, Value = true };
            press.Setters.Add(new Setter(Border.BackgroundProperty, Hex("#38668888"), "hl"));
            tpl.Triggers.Add(press);            b.Template = tpl;
        }

        /// <summary>A quiet text button for things you set once (the status bar).</summary>
        static void StyleLink(Button b, object content)
        {
            StyleButton(b, content);
            b.Background = Brushes.Transparent;
            b.BorderThickness = new Thickness(0);
            b.Foreground = FgDim;
            b.FontSize = 12.5;
            b.Padding = new Thickness(8, 3, 8, 3);
            b.Margin = new Thickness(0);
        }

        // Shared resources keep open menus, hints and scrollbars in sync with the operator palette.
        const string ThemeXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style x:Key='WsThumb' TargetType='Thumb'>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Thumb'>
      <Border x:Name='b' Background='{DynamicResource PhosScroll}'/>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource PhosMuted}'/></Trigger>
        <Trigger Property='IsDragging' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource PhosAccent}'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='WsThumbV' TargetType='Thumb'>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Thumb'>
      <Border Background='Transparent'><Border x:Name='b' Background='{DynamicResource PhosScroll}' Margin='2,0,3,0'/></Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource PhosMuted}'/></Trigger>
        <Trigger Property='IsDragging' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource PhosAccent}'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='WsPage' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/><Setter Property='IsTabStop' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></Setter.Value></Setter>
  </Style>
  <ControlTemplate x:Key='WsVBar' TargetType='ScrollBar'>
    <Grid Background='Transparent' Width='11'>
      <Track x:Name='PART_Track' IsDirectionReversed='True' Margin='0,3,0,3'>
        <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource WsPage}' Command='ScrollBar.PageUpCommand'/></Track.DecreaseRepeatButton>
        <Track.Thumb><Thumb Style='{StaticResource WsThumbV}'/></Track.Thumb>
        <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource WsPage}' Command='ScrollBar.PageDownCommand'/></Track.IncreaseRepeatButton>
      </Track>
    </Grid>
  </ControlTemplate>
  <ControlTemplate x:Key='WsHBar' TargetType='ScrollBar'>
    <Grid Background='Transparent' Height='11'>
      <Track x:Name='PART_Track' Margin='3,2,3,3'>
        <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource WsPage}' Command='ScrollBar.PageLeftCommand'/></Track.DecreaseRepeatButton>
        <Track.Thumb><Thumb Style='{StaticResource WsThumb}'/></Track.Thumb>
        <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource WsPage}' Command='ScrollBar.PageRightCommand'/></Track.IncreaseRepeatButton>
      </Track>
    </Grid>
  </ControlTemplate>
  <Style TargetType='ScrollBar'>
    <Setter Property='Template' Value='{StaticResource WsVBar}'/>
    <Style.Triggers><Trigger Property='Orientation' Value='Horizontal'><Setter Property='Template' Value='{StaticResource WsHBar}'/></Trigger></Style.Triggers>
  </Style>
  <Style TargetType='ContextMenu'>
    <Setter Property='Foreground' Value='{DynamicResource PhosText}'/>
    <Setter Property='FontSize' Value='15'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ContextMenu'>
      <Border Background='{DynamicResource PhosSurface}' BorderBrush='{DynamicResource PhosLine}' BorderThickness='1' Padding='4'>
        <StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Cycle'/>
      </Border>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType='MenuItem'>
    <Setter Property='Foreground' Value='{DynamicResource PhosText}'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='MenuItem'>
      <Border x:Name='bd' Background='Transparent' Padding='6,7,18,7'>
        <Grid>
          <Grid.ColumnDefinitions><ColumnDefinition Width='26'/><ColumnDefinition/></Grid.ColumnDefinitions>
          <TextBlock x:Name='check' Text='&#xE73E;' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='12' VerticalAlignment='Center' HorizontalAlignment='Center' Visibility='Hidden'/>
          <ContentPresenter Grid.Column='1' ContentSource='Header' RecognizesAccessKey='True' VerticalAlignment='Center'/>
        </Grid>
      </Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='bd' Property='Background' Value='{DynamicResource PhosSelection}'/></Trigger>
        <Trigger Property='IsChecked' Value='True'><Setter TargetName='check' Property='Visibility' Value='Visible'/></Trigger>
        <Trigger Property='IsEnabled' Value='False'><Setter Property='Foreground' Value='{DynamicResource PhosMuted}'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='WsMenuSeparator' TargetType='Separator'>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Separator'>
      <Border Height='1' Background='{DynamicResource PhosLine}' Margin='8,4'/>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType='ToolTip'>
    <Setter Property='Foreground' Value='{DynamicResource PhosText}'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ToolTip'>
      <Border Background='{DynamicResource PhosSurface}' BorderBrush='{DynamicResource PhosLine}' BorderThickness='1' Padding='9,5'>
        <ContentPresenter/>
      </Border>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
</ResourceDictionary>";

        static bool themeLoaded;
        static void LoadTheme()
        {
            if (themeLoaded || Application.Current == null) return;
            themeLoaded = true;
            // Tooltips after half a second on every PC (WPF's own default differs between Windows updates: 0.4 s or a full second;
            // the Today and Recent buttons show a song's name only in their tooltip).
            try { ToolTipService.InitialShowDelayProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(500)); }
            catch (Exception ex) { Log.Write(ex); }
            try { Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Parse(ThemeXaml)); }
            catch (Exception ex) { Log.Write(ex); } // the app still works with Windows' own look
        }

        static Separator MenuSeparator()
        {
            var s = new Separator();
            if (Application.Current != null)
            {
                var st = Application.Current.TryFindResource("WsMenuSeparator") as Style;
                if (st != null) s.Style = st;
            }
            return s;
        }

        // ============================================================ modes and focus
        //  Find: the search box has the keyboard; typing finds songs, Enter shows the highlighted one.
        //  Show: a song is on screen; arrows/space move slides, "3 Enter" jumps to slide 3.

        DateTime lastLoad = DateTime.MinValue, lastJump = DateTime.MinValue, lastCoverClick = DateTime.MinValue;
        int loadToken;
        bool folderMissing;
        bool scanning, rescanPending, rescanPendingWatch;
        readonly DispatcherTimer displayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        readonly DispatcherTimer slowTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };

        static bool TooSoon(DateTime last)
        {
            // The 2nd click of a double-click must not act again (the list may have moved under the mouse).
            // (a time "in the future" is never a moment ago: nothing may leave Enter and the mouse dead)
            double ms = (Clock.Now - last).TotalMilliseconds;
            return ms >= 0 && ms < WinForms.SystemInformation.DoubleClickTime + 50;
        }

        void SetMode(Mode m)
        {
            mode = m;
            if(Mouse.LeftButton!=MouseButtonState.Pressed) deferWorkspace=false;
            Workspace();
            userMovedSelection = false; // arrowing in an earlier search never carries over
            if (m == Mode.Find) ClearGoto();
            searchBorder.BorderBrush = m == Mode.Find ? FocusRing : Line;
            searchBorder.BorderThickness = new Thickness(m == Mode.Find ? 2 : 1);
            searchBorder.Padding = m == Mode.Find ? new Thickness(9, 2, 9, 2) : new Thickness(10, 3, 10, 3); // no jump when the border changes
            searchBorder.Opacity = 1;
            UpdateHint();
        }

        IInputElement focusSent; // where the keyboard was last sent (what the self-tests report: their window is never active)

        void EnterFind(string firstChar)
        {
            SetMode(Mode.Find);
            focusSent = search;
            search.Focus();
            Keyboard.Focus(search);
            if (firstChar != null) { search.Text = firstChar; search.CaretIndex = search.Text.Length; }
            else search.SelectAll();
        }

        void EnterShow()
        {
            if (song == null) { EnterFind(null); return; }
            if (search.Text.Length > 0) search.Text = "";
            SetMode(Mode.Show);
            focusSent = thumbScroll;
            thumbScroll.Focus();
            Keyboard.Focus(thumbScroll);
        }

        void RestoreFocus()
        {
            if (mode == Mode.Show && song != null) { focusSent = thumbScroll; thumbScroll.Focus(); Keyboard.Focus(thumbScroll); }
            else { focusSent = search; search.Focus(); Keyboard.Focus(search); }
        }

        void UpdateHint()
        {
            searchHint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            searchHint.Text = mode == Mode.Find ? "Song number or title" : "Find another song";
        }

        void OnThumbAreaMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (song == null) return;
            // Dragging the scroll bar is not "I'm done searching".
            DependencyObject d = e.OriginalSource as DependencyObject;
            while (d != null)
            {
                if (d is ScrollBar) return;
                d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            EnterShow();
        }

        /// <summary>A click anywhere outside the search box and the song list means "done searching":
        /// the keyboard goes back to the song on screen (arrows, slide numbers, B/W).</summary>
        void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (IsInside(e.OriginalSource, appearance)) return;
            rescueLetter = (char)0; // a click after B/W: the next letter is not the rest of a name, and must not put the old blank back
            if (overlayKind != null) { if (IsInside(e.OriginalSource, overlay)) return; CloseOverlay(); } // Keys and mouse / About
            if (mode != Mode.Find || song == null) return;
            if(IsInside(e.OriginalSource,divider)) return;
            DependencyObject d = e.OriginalSource as DependencyObject;
            while (d != null)
            {
                if (d == searchBorder || d == leftPanel || d is ScrollBar) return; // still searching
                d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            deferWorkspace=!TestMode && e.ChangedButton==MouseButton.Left;
            EnterShow();
        }

        // today's list (the Today row, Ctrl+Right, save / open / paste / copy, drag to reorder): TodayList.cs

        // ============================================================ startup / library

        public void Startup()
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
            Closing += OnClosingWindow;
            if (!Settings.NoSave) { try { SongUse.FilePath = Settings.NextToSettings(SongUse.FileName); } catch (Exception ex) { Log.Write(ex); } }
            if (Application.Current != null) Application.Current.SessionEnding += (s, e) => sessionEnding = true;
            displayTimer.Tick += (s, e) => { displayTimer.Stop(); if (closed) return; CheckTopology(); if (display != null || settings.Projector != "window") ApplyProjector(false); else UpdateProjectorButton(); LogScreens("Screens changed"); };
            slowTimer.Tick += (s, e) => Rescan(watcher == null); // also reconnects a network folder that came back
            slowTimer.Start();
            WindowState = WindowState.Maximized;
            CheckTopology();
            StartProjector();
            LogScreens("Started");
            if (string.IsNullOrEmpty(settings.SongsFolder))
            {
                SetStatus("Choose the folder with your song files.");
                songTitle.Text = NoSongsYet;
                folderBtn.Foreground = Warn; // the one button they need now: amber, like when the folder can't be reached
                Dispatcher.BeginInvoke(new Action(ChooseFolder), DispatcherPriority.ApplicationIdle);
            }
            else Rescan(true);
            EnterFind(null);
            Dispatcher.BeginInvoke(new Action(WarmUp), DispatcherPriority.ApplicationIdle); // once the window is on the screen
        }

        /// <summary>The first song of the day used to open several times slower than the rest, while .NET turned this
        /// program's slide-drawing code into machine code. That is done here, once, on a quiet background thread after the
        /// window is up. It only compiles; nothing is run or drawn, so it cannot change anything.</summary>
        static void WarmUp()
        {
            var t = new Thread(() =>
            {
                try
                {
                    foreach (var type in typeof(OperatorWindow).Assembly.GetTypes())
                    {
                        if (type.ContainsGenericParameters) continue;
                        foreach (var m in type.GetMethods(System.Reflection.BindingFlags.DeclaredOnly | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
                                                         | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                        {
                            if (m.IsAbstract || m.ContainsGenericParameters) continue;
                            try { System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(m.MethodHandle); } catch { }
                        }
                    }
                }
                catch { }
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        void StartProjector()
        {
            // Automatic projector: this window belongs on the main screen (the mouse may have been left on the projector).
            var main = Screens().FirstOrDefault(s => s.Primary);
            // Windows can renumber screens between boots or when a dock is used. If the remembered name now belongs to a
            // screen that looks different (other size, or it is now the main one), it is not the projector: go automatic.
            var kept = Screens().FirstOrDefault(s => s.DeviceName == settings.Projector);
            if (kept != null && !Pinned && settings.ProjectorSig != "" && SigOf(kept) != settings.ProjectorSig)
            {
                Log.Write("Remembered projector " + settings.Projector + " (" + settings.ProjectorSig + ") is now " + SigOf(kept) + ": using automatic.");
                settings.Projector = ""; settings.ProjectorSig = "";
            }
            lastRealProjector = settings.Projector == "window" ? "" : settings.Projector; settings.KeepProjector = lastRealProjector;
            if (Settings.Practice) { projectorBtn.Content="Practice"; outputSwitch.Visibility=Visibility.Collapsed; return; }
            if (outputEnabled && settings.Projector == "" && Screens().Length > 1 && main != null && !MyScreen().Primary) MoveOperatorTo(main);
            ApplyProjector(true);
        }

        static bool IsLocalDisk(string path)
        {
            try
            {
                if (path.StartsWith(@"\\")) return false;
                var d = new DriveInfo(System.IO.Path.GetPathRoot(path));
                return d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable;
            }
            catch { return false; }
        }

        bool sessionEnding; // Windows is shutting down or logging off: don't hold it up with a question

        void OnClosingWindow(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if ((song == null && !OutputLocked && !GuestLayer) || sessionEnding || !OnAir) return;
            var r = MessageBox.Show(this, "Close Phos?\n\nThe projector will go back to showing the computer's desktop.", "Phos",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel); // (a Yes/No box ignores Esc; this one cancels on Esc)
            if (r != MessageBoxResult.OK) { e.Cancel = true; RestoreFocus(); }
        }

        public void UseFolder(string folder)
        {
            settings.SongsFolder = folder;
            Rescan(true);
        }

        void ChooseFolder()
        {
            // a network path is not checked first: an offline share can freeze the screen for 20 seconds
            string cur = settings.SongsFolder ?? "";
            string start = cur.Length > 0 && IsLocalDisk(cur) && Directory.Exists(cur) ? cur : null;
            string picked = null;
            bool asked = false;
            // The folder window everyone knows from "Open" and "Save As" (This PC, USB sticks, paste a path).
            try { picked = FolderPicker.Show(this, "Choose the folder with your song files", start); asked = true; }
            catch (Exception ex) { Log.Write(ex); }
            if (!asked)
            {
                // Windows could not show it: the older folder tree does the same job.
                using (var dlg = new WinForms.FolderBrowserDialog())
                {
                    dlg.Description = "Choose the folder that holds your song PowerPoint (.pptx) files";
                    dlg.ShowNewFolderButton = false;
                    if (start != null) dlg.SelectedPath = start;
                    if (dlg.ShowDialog(new OwnerHandle(this)) == WinForms.DialogResult.OK) picked = dlg.SelectedPath;
                }
            }
            if (!string.IsNullOrEmpty(picked))
            {
                settings.SongsFolder = picked;
                settings.Save();
                Rescan(true);
            }
            else if (folderMissing) Rescan(true); // a drive plugged back in: look again now
            RestoreFocus();
        }

        /// <summary>Reads the song list in the background so a slow network drive never freezes the screen.</summary>
        void Rescan(bool rewatch)
        {
            string folder = settings.SongsFolder;
            if (TestMode) { ApplyLibrary(folder, Library.Scan(folder), Directory.Exists(folder), false); return; }
            if (scanning) { rescanPending = true; rescanPendingWatch |= rewatch; return; }
            scanning = true;
            if (library.Count == 0) Filter(); // "Reading songs…" while the first list is read
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<SongEntry> list;
                bool exists = false;
                try { exists = !string.IsNullOrEmpty(folder) && Directory.Exists(folder); list = Library.Scan(folder); }
                catch (Exception ex) { Log.Write(ex); list = new List<SongEntry>(); }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    scanning = false;
                    if (folder == settings.SongsFolder) ApplyLibrary(folder, list, exists, rewatch);
                    if (rescanPending || folder != settings.SongsFolder)
                    {
                        bool w = rescanPendingWatch || folder != settings.SongsFolder;
                        rescanPending = false; rescanPendingWatch = false;
                        Rescan(w);
                    }
                }));
            });
        }

        bool closed;

        const string IdleText = "Type a song number or name and press Enter, or click a song in the list.";
        const string NoSongsYet = "No songs yet. Click Songs folder (bottom right) and pick the folder with your song files.";

        /// <summary>The last part of a folder path ("Songs" for C:\Church\Songs), or the whole thing for a drive.</summary>
        static string FolderName(string folder)
        {
            string f = (folder ?? "").TrimEnd('\\', '/');
            int cut = f.LastIndexOfAny(new[] { '\\', '/' });
            return cut >= 0 && cut + 1 < f.Length ? f.Substring(cut + 1) : folder;
        }

        void ApplyLibrary(string folder, List<SongEntry> list, bool exists, bool rewatch)
        {
            if (closed) return;
            UpdateFirstRun();
            // A drive that vanished mid-service: keep the list we had rather than emptying it.
            if (!exists && library.Count > 0 && folder == settings.SongsFolder)
            {
                folderMissing = true;
                folderBtn.Foreground = Warn;
                if (watcher != null) { watcher.Dispose(); watcher = null; } // rebuilt when the drive comes back
                slowTimer.Interval = TimeSpan.FromSeconds(4);                // and look for it often
                UpdateStatus();
                return;
            }
            slowTimer.Interval = exists ? TimeSpan.FromMinutes(2) : TimeSpan.FromSeconds(4);
            // Same songs as before: leave the list alone, so it doesn't jump while someone is scrolling it.
            bool same = library.Count > 0 && list.Count == library.Count && !folderMissing && exists && list.Select(x => x.Path + "|" + x.Title).SequenceEqual(library.Select(x => x.Path + "|" + x.Title));
            folderMissing = !exists && !string.IsNullOrEmpty(folder);
            if (song == null)
                songTitle.Text = string.IsNullOrEmpty(folder) || !exists ? NoSongsYet
                    // a folder was picked but it holds no songs (the wrong folder?): name it, so "I just did that" has an answer
                    : list.Count == 0 ? "No PowerPoint song files were found in \"" + FolderName(folder) + "\". Click Songs folder (bottom right) and pick the folder your songs are in."
                    : IdleText;
            if (!same)
            {
                library = list;
                if(book!="" && !list.Any(x=>x.Folder==book)) book="";
                recent.RemoveAll(r => !library.Any(l => l.Path == r.Path));
                UpdateToday();
                ShowNextUp();
                Filter();
                UpdateRecent();
            }
            if (same && song == null) RefreshPlan();
            UpdateSongPrompt();
            if (exists) RefreshLyrics(); // also catches a song edited in PowerPoint (same name, new words)
            UpdateStatus();
            folderBtn.Foreground = (folderMissing || (exists && list.Count == 0)) ? Warn : FgDim;
            StartupTools(exists);
            if (!exists) { if (watcher != null) { watcher.Dispose(); watcher = null; } return; }
            ReadLogo(folder, false);
            if (rewatch || logoWatcher == null) WatchLogo(folder);
            if (!rewatch && watcher != null) return;
            if (watcher != null) { watcher.Dispose(); watcher = null; }
            try
            {
                watcher = new FileSystemWatcher(folder, "*.pp*") { IncludeSubdirectories = true };
                Action later = () => Dispatcher.BeginInvoke(new Action(() => { rescanTimer.Stop(); rescanTimer.Start(); }));
                // PowerPoint's "~$" lock files appear whenever someone opens a song: ignore them.
                watcher.Created += (s, e) => { if (!IsIgnoredFile(e.Name)) later(); };
                watcher.Deleted += (s, e) => { if (!IsIgnoredFile(e.Name)) later(); };
                // a song saved again in PowerPoint: only its words are read again (the list itself has not changed)
                watcher.Changed += (s, e) => { if (!IsIgnoredFile(e.Name)) Dispatcher.BeginInvoke(new Action(() => { lyricsTimer.Stop(); lyricsTimer.Start(); })); };
                watcher.Renamed += (s, e) => { if (!IsIgnoredFile(e.Name) || !IsIgnoredFile(e.OldName)) later(); };
                watcher.Error += (s, e) => Dispatcher.BeginInvoke(new Action(() => Rescan(true)));
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) { Log.Write(ex); watcher = null; }
        }

        /// <summary>True for files the song list ignores (PowerPoint "~$" lock files, other file types).</summary>
        static bool IsIgnoredFile(string name)
        {
            // (called on a background thread by the folder watcher: an odd file name must never take the program down)
            try { return name == null || !Library.IsSongFile(name); } catch { return true; }
        }

        static bool IsNumberQuery(string q) { return Regex.IsMatch(q, @"^[0-9]+[A-Za-z]?$"); }

        static bool NumberIs(SongEntry e, string q)
        {
            string a = e.Number.TrimStart('0'), b = q.TrimStart('0');
            return e.Number.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        SongEntry FindByNumber(string q)
        {
            return CurrentBook().FirstOrDefault(x => NumberIs(x, q));
        }

        string lastQuery = "";
        bool lastApprox; // the list shows near misses, not real matches
        readonly LyricIndex lyrics = new LyricIndex(); // the words of every song, read in the background
        readonly DispatcherTimer lyricsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) }; // a song file was saved: read its words when the saving is done
        int wordsHint; // the status line says "the words you searched for are on slide N" (cleared once N is shown)

        /// <summary>Reads the words of new and changed songs in the background; the list is searched again when done.</summary>
        void RefreshLyrics()
        {
            if (TestMode) { lyrics.Refresh(library.Select(x => x.Path).ToList(), true, null); return; }
            if (!Settings.NoSave && lyrics.CachePath == null) lyrics.CachePath = LyricIndex.DefaultCachePath();
            lyrics.Refresh(library.Select(x => x.Path).ToList(), false, () => Dispatcher.BeginInvoke(new Action(() =>
            {
                // only when the words could change what the list shows
                if (!closed && mode == Mode.Find && LyricIndex.Worth(search.Text)) Filter();
            }), DispatcherPriority.Background));
        }

        void Filter()
        {
            string q = Library.CleanQuery(search.Text);
            var prev = results.SelectedItem as SongEntry;
            if (q != lastQuery) userMovedSelection = false;
            bool approx;
            // matches by number or name as always, then songs that have the typed words in them ("when peace like a river")
            int byWords;
            var found = lyrics.Search(CurrentBook(), q, out approx, out byWords);
            bool onlyWords = byWords > 0 && byWords == found.Count;
            lastApprox = approx || (onlyWords && byWords > 1);
            // Reuse virtualized rows when the same matches come back.
            var oldRows = results.ItemsSource as IList<SongEntry>;
            if (oldRows == null || oldRows.Count != found.Count || !oldRows.SequenceEqual(found))
                results.ItemsSource = found;
            SongEntry pick = null;
            if (q.Length == 0) pick = songEntry == null ? null : found.FirstOrDefault(f => f.Path == songEntry.Path);
            else if (q == lastQuery && prev != null) pick = found.FirstOrDefault(f => f.Path == prev.Path); // list refreshed while choosing
            else if (IsNumberQuery(q))
            {
                pick = found.FirstOrDefault(f => NumberIs(f, q)); // only an exact number, never "starts with"
                // "10000" when the only thing found is "10,000 Reasons": that is the one
                if (pick == null && found.Count == 1 && found[0].Search.Contains(" " + q.ToLowerInvariant() + " ")) pick = found[0];
            }
            else if (approx) pick = null; // a guess is never opened by Enter alone
            else if (onlyWords) pick = byWords == 1 ? found[0] : null; // nor is one of several songs that only have the words in them
            else pick = found.FirstOrDefault();
            lastQuery = q;
            results.SelectedItem = pick;
            if (pick != null) results.ScrollIntoView(pick);
            else if (found.Count > 0) results.ScrollIntoView(found[0]);

            countText.Foreground = FgDim;
            if (library.Count == 0) countText.Text = scanning && !string.IsNullOrEmpty(settings.SongsFolder) ? "Reading songs…" : "No songs found yet";
            else if (q.Length == 0) countText.Text = found.Count + " songs"+(book=="" ? "" : " in "+book);
            else if (IsNumberQuery(q) && pick == null)
            {
                countText.Text = "No song " + q + (found.Count > 0 ? ". Press Down to pick one below." : ".");
                countText.Foreground = Warn;
            }
            else if (IsNumberQuery(q) && found.Count(f => NumberIs(f, q)) > 1)
            {
                // Hymnal\245 and Chorus\245: say so, the first one is not always the one the leader meant
                countText.Text = found.Count(f => NumberIs(f, q)) + " songs are numbered " + q + ". Down picks another.";
                countText.Foreground = Warn;
            }
            else if (byWords > 0 && (approx || (onlyWords && byWords > 1)))
            {
                // nothing by that name: songs with those words in them (never opened by Enter alone)
                countText.Text = "Found in the words of " + (byWords == 1 ? "1 song. Press Down to pick it." : byWords + " songs. Press Down to pick one.");
                countText.Foreground = Warn;
            }
            else if (approx)
            {
                countText.Text = "No exact match. Closest below: press Down to pick.";
                countText.Foreground = Warn;
            }
            else if (onlyWords) countText.Text = "Found in the words of 1 song";
            else if (found.Count == 0) countText.Text = "No song matches \"" + q + "\". Esc clears the search."
                + (LyricIndex.Worth(q) && lyrics.Busy ? " (Still reading the words of the songs.)" : "");
            else if (byWords > 0) countText.Text = (found.Count - byWords) + (found.Count - byWords == 1 ? " match" : " matches") + ", and " + byWords + " more with these words";
            else countText.Text = found.Count + (found.Count == 1 ? " match" : " matches");
            UpdateSongPrompt();
            recentBar.Visibility = q.Length == 0 && recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            recentArea.Visibility = Pref.Simple ? Visibility.Collapsed : recentBar.Visibility;
        }

        void UpdateRecent()
        {
            recentBar.Children.Clear();
            if (recent.Count > 0)
                recentBar.Children.Add(new TextBlock { Text = "Recent", Foreground = FgDim, FontSize = 12.5, Width = 42, Margin = new Thickness(0, 5, 4, 0) });
            foreach (var r in recent)
            {
                var entry = r;
                var b = new Button();
                StyleButton(b, r.Number.Length > 0 ? r.ShownNumber : (r.Title.Length > 14 ? r.Title.Substring(0, 14) + "…" : r.Title));
                b.Margin = new Thickness(0, 0, 6, 6); b.Padding = new Thickness(10, 4, 10, 4); b.FontSize = 14;
                b.ToolTip = r.ToString();
                System.Windows.Automation.AutomationProperties.SetName(b, "Recent: " + (r.Number.Length > 0 ? r.ShownNumber + " " : "") + r.Title);
                b.Click += (s, e) => { if (!TooSoon(lastLoad)) LoadSong(entry); };
                recentBar.Children.Add(b);
            }
            recentBar.Visibility = search.Text.Length == 0 && recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            recentArea.Visibility = Pref.Simple ? Visibility.Collapsed : recentBar.Visibility;
        }

        void SetStatus(string s) { status.Foreground = FgDim; status.Text = s; status.ToolTip = null; statusBar.Background = BgStatus; libraryText.Visibility = Visibility.Visible; }

        public void ShowError(string message)
        {
            status.Foreground = Warn;
            status.Text = message;
            status.ToolTip = message;
            libraryText.Visibility = Visibility.Collapsed; // a warning gets the whole bar: its advice must not be cut off
            statusBar.Background = WarningBand; // a warning band, hard to miss
            errorTimer.Stop(); errorTimer.Start();
        }

        /// <summary>A long folder path with its middle left out, so the end (the folder's own name) is what shows: "C:\…\Sample Songs".</summary>
        static string ShortPath(string path)
        {
            try
            {
                string p = (path ?? "").TrimEnd('\\', '/');
                string name = System.IO.Path.GetFileName(p), root = System.IO.Path.GetPathRoot(p) ?? "";
                if (p.Length <= 34 || name.Length == 0 || root.Length + name.Length + 1 >= p.Length) return path ?? "";
                return root.TrimEnd('\\', '/') + "\\…\\" + name;
            }
            catch { return path ?? ""; }
        }

        void UpdateStatus()
        {
            if (folderMissing)
            {
                status.Foreground = Warn;
                statusBar.Background = WarningBand;
                libraryText.Visibility = Visibility.Collapsed;
                errorAfterRescan = null;
                // what to do comes first: a long folder path at the front pushed the advice off the end of the bar
                status.Text = "Can't reach the songs folder. Is the drive plugged in? To pick another folder, click Songs folder.  (" + settings.SongsFolder + ")";
                status.ToolTip = status.Text;
                return;
            }
            string lib = library.Count + " songs in " + settings.SongsFolder;
            libraryText.Text = library.Count + " songs in " + ShortPath(settings.SongsFolder); libraryText.ToolTip = lib; // the whole path is in the tooltip
            if (string.IsNullOrEmpty(settings.SongsFolder)) { libraryText.Text = ""; libraryText.ToolTip = null; } // a new computer: Getting started says what to do
            if(Settings.Practice) SetStatus("Practice only. Output and records are off.");
            else if(!outputEnabled) SetStatus("Output off. Prepare slides privately, then choose Start output.");
            else if(guestSlate) SetStatus("Output protected. Open Connect to return to a prepared song.");
            else if(guestActive) SetStatus((!OnAir ? "Guest in local window." : cover!=null ? "Guest covered." : guestPaused ? "Guest held." : "Guest live.")+" Song controls prepare slides privately.");
            else if(held!=null) SetStatus("Output held on slide "+heldSlide+". Release shows the staged slide.");
            else if(display!=null && display.Monitor==null && Pinned && settings.Projector!="window") SetStatus("Saved output missing. Reconnect it or choose another destination.");
            else if (Screens().Length == 1) SetStatus("Only one screen found. Projector plugged in? Press Windows+P and choose Extend.");
            // "Small window instead" was chosen and a projector is there: say how to get the songs back on it
            else if (display != null && display.Monitor == null) SetStatus("Local window only. Choose a display to send the song there.");
            else if (songEntry != null && song != null) SetStatus("Showing " + songEntry + ", " + song.Slides.Count + " slides");
            else SetStatus("Ready");
            if (keyboardAway && song != null)
            {
                // the keys and the clicker go to whatever program was clicked last: say so until this window has them back
                status.Foreground = Warn; statusBar.Background = WarningBand; libraryText.Visibility = Visibility.Collapsed;
                status.Text = "Another program has the keyboard: the arrow keys and the clicker will not change the slide. Click this line to take it back.";
                status.ToolTip = status.Text;
                return;
            }
            if (errorAfterRescan != null) { string again = errorAfterRescan; errorAfterRescan = null; ShowError(again); }
        }

        bool keyboardAway; // another program has the keyboard: keys and the clicker do nothing here until this window is clicked

        void NoteKeyboardAway()
        {
            // Our own pop-ups (the folder window, "Close Phos?") are not another program.
            if (closed || IsActive || keyboardAway || Native.ForegroundIsMine()) return;
            keyboardAway = true;
            if (!errorTimer.IsEnabled) UpdateStatus(); // a warning that is up stays its 20 seconds; this follows it
        }

        /// <summary>One line in the log when the program starts and each time the screens change: what someone helping from
        /// far away needs to know (which Windows, where the program and its settings are, every screen, where the songs went).</summary>
        void LogScreens(string what)
        {
            try
            {
                var sb = new System.Text.StringBuilder(what + ": Phos " + VersionText + ", Windows " + Environment.OSVersion.Version
                    + (Environment.Is64BitProcess ? " 64-bit" : " 32-bit") + ", .NET " + Environment.Version + ", program in " + AppDomain.CurrentDomain.BaseDirectory
                    + ", settings in " + Settings.Where + ", shape " + settings.Aspect + ", projector setting \"" + settings.Projector + "\". Screens:");
                foreach (var s in Screens())
                    sb.Append(" [" + s.DeviceName + " " + s.Bounds.Width + "x" + s.Bounds.Height + " at " + s.Bounds.X + "," + s.Bounds.Y + (s.Primary ? " main" : "") + "]");
                sb.Append(". Songs on " + (display == null ? "nothing" : display.Monitor ?? "the small window") + (display == null ? "" : " " + Native.RectOf(display))
                    + "; this window on " + MyScreen().DeviceName + ", scaling " + Native.ScaleOf(this) + ".");
                Log.Write(sb.ToString());
            }
            catch { }
        }

        // ============================================================ song loading

        ListBoxItem pressedRow; // a click counts only if it starts and ends on the same song

        void OnResultPress(object sender, MouseButtonEventArgs e)
        {
            pressedRow = ItemsControl.ContainerFromElement(results, e.OriginalSource as DependencyObject) as ListBoxItem;
        }

        void OnResultClick(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(results, e.OriginalSource as DependencyObject) as ListBoxItem;
            bool same = item != null && item == pressedRow;
            pressedRow = null;
            if (!same) return; // clicked the scroll bar or empty space, or dragged off a row
            var entry = item.DataContext as SongEntry;
            if (entry == null) return;
            e.Handled = true;
            if (TooSoon(lastLoad)) return;
            LoadSong(entry);
        }

        void LoadSelected()
        {
            var e = results.SelectedItem as SongEntry;
            if (e != null) { LoadSong(e); return; }
            string q = Library.CleanQuery(search.Text);
            if (library.Count == 0 && scanning) return; // the list above says "Reading songs…"; it picks the song when they are in
            // a number that isn't a song is already said above the list; a name gets a message
            if (q.Length > 0 && !IsNumberQuery(q))
                ShowError(lastApprox && results.Items.Count > 0 ? "No song is called \"" + q + "\". Press Down to pick one from the list." : "No song matches \"" + q + "\".");
        }

        string loadedStamp; // last-write time and size of the song file when it was opened
        string errorAfterRescan; // "the file is gone" message to put back once the list has been read again
        bool loadRetryable; // the last LoadSong failed only because the file was busy

        static string FileStamp(string path)
        {
            try { var fi = new FileInfo(path); return fi.LastWriteTimeUtc.Ticks + "/" + fi.Length; }
            catch { return null; }
        }

        /// <summary>Old .ppt and password-protected files both start with the OLE signature D0 CF 11 E0.</summary>
        static bool IsOldFormat(string path)
        {
            if (Library.IsOldPpt(path)) return true;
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

        readonly HashSet<string> animationTold = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public void LoadSong(SongEntry e) { LoadAt(e, 0, null, null); }

        void LoadAt(SongEntry e, int requested, HashSet<int> skips, Brush restoreCover, List<int> seq=null, int pos=-1)
        {
            // Picking the song that is already showing just goes back to it (no restart at slide 1).
            // If the file was edited since (someone fixed a typo in PowerPoint), reload it and keep the slide.
            // Found by its words: it still opens at the start (the title, never the middle of the song on the
            // screen); the status line says which slide has the words.
            if(Pref.Locked && songEntry!=null && e.Path!=songEntry.Path && !restoring &&
                (TestMode || MessageBox.Show(this,"Replace "+songEntry+" with "+e+"?","Presentation lock",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)) return;
            int wordsSlide = e.LyricSlide;
            if (e.Original != null) e = e.Original;
            wordsHint = 0;
            int keepSlide = requested;
            if (requested == 0 && song != null && songEntry != null && e.Path == songEntry.Path)
            {
                string now = folderMissing ? null : FileStamp(e.Path);
                if (now == null || now == loadedStamp || loadedStamp == null) { EnterShow(); Filter(); return; }
                keepSlide = live;
            }

            Presentation p;
            string stamp = null;
            loadRetryable = false;
            errorAfterRescan = null;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                stamp = FileStamp(e.Path);
                p = new Presentation(e.Path);
                ApplyMap(e,p);
                p.TargetAspect = AspectValue;
            }
            catch (Exception ex)
            {
                Log.Write(ex);
                string why = ex is FileNotFoundException || ex is DirectoryNotFoundException ? "the file is gone (renamed or deleted?)"
                    : ex is UnauthorizedAccessException ? "no permission to read it"
                    : IsOldFormat(e.Path) ? "it is an old .ppt or password-protected file. Open it in PowerPoint once and Save As .pptx"
                    : ex is InvalidDataException || ex is System.Xml.XmlException ? "the file looks damaged. Try opening it in PowerPoint and saving it again"
                    : ex is IOException ? "the file is busy or the drive is not reachable. Try again in a moment"
                    : "something in the file is not what this program expected (details are in the log)";
                loadRetryable = why.StartsWith("the file is busy");
                ShowError("Can't open " + System.IO.Path.GetFileName(e.Path) + ": " + why + ".");
                if (ex is FileNotFoundException || ex is DirectoryNotFoundException)
                {
                    // The list is out of date (a song or the whole folder was renamed or moved): read it again now
                    // instead of waiting for the two-minute check. The message stays up unless the folder itself is gone.
                    errorAfterRescan = status.Text;
                    Rescan(true);
                }
                if (keepSlide > 0) EnterShow(); // the version already on the screen stays up
                return;
            }
            finally { Mouse.OverrideCursor = null; }
            if (p.Slides.Count == 0) { ShowError(System.IO.Path.GetFileName(e.Path) + " has no slides."); return; }

            lastLoad = Clock.Now;
            try
            {
                // Prepare both pictures before changing the selected song or recording its use.
                var first = p.Slides.FirstOrDefault(x => !x.Hidden);
                int start = keepSlide > 0 && keepSlide <= p.Slides.Count ? keepSlide : first == null ? 1 : first.Number;
                var output = display == null ? null : p.BuildSlide(start);
                var monitor = p.BuildSlide(start);
                RememberStep();
                if (songEntry != null && songEntry.Path != e.Path)
                {
                    previousEntry = songEntry;
                    previousSlide = live;
                    previousSkips = new HashSet<int>(omitted);
                    previousOrder=CopyOrder(order); previousCursor=cursor;
                }
                omitted = skips == null || !Pref.SelectVerses ? new HashSet<int>() :
                    new HashSet<int>(skips.Where(n => n > 0 && n <= p.Slides.Count));
                if (requested > 0 && song == null && restoreCover != null)
                {
                    cover = restoreCover;
                    UpdateCover();
                }
                servicePlan.Visibility = songPrompt.Visibility = Visibility.Collapsed;
                song = p;
                SetOrder(seq,pos,start);
                songTitle.Visibility = Visibility.Visible;
                songEntry = e;
                loadedStamp = stamp;
                RefreshSongTools();
                live = 0;
                recent.RemoveAll(r => r.Path == e.Path);
                recent.Insert(0, e);
                if (recent.Count > 10) recent.RemoveAt(recent.Count - 1);
                UpdateRecent();
                // opened by number while it is on today's list: the list follows along
                FollowToday(e);

                Title = (e.Number.Length > 0 ? e.ShownNumber + " " : "") + e.Title + " - Phos"; // what the taskbar and Alt+Tab show
                songTitle.Inlines.Clear();
                songTitle.Foreground = Fg; songTitle.FontSize = 24; songTitle.FontWeight = FontWeights.SemiBold;
                if (e.Number.Length > 0) songTitle.Inlines.Add(new System.Windows.Documents.Run(e.ShownNumber + "   ") { Foreground = Accent });
                songTitle.Inlines.Add(new System.Windows.Documents.Run(e.Title));
                BuildSections();
                thumbs.Children.Clear();
                thumbFrames.Clear();
                NoteSongOpened(e, p); // (song use: counted once its words are on the projector)
                PresentSlide(start, output, monitor); // the projector updates first...
                EnterShow();
                Filter();
                UpdateStatus();
                // said once per song: click animations are not played here
                var anim = p.Slides.Where(x => x.Animated).Select(x => x.Number).ToList();
                if (anim.Count > 0 && animationTold.Add(e.Path))
                {
                    SetStatus((anim.Count == 1 ? "Slide " + anim[0] + " has" : "Slides " + string.Join(", ", anim.Take(6)) + (anim.Count > 6 ? "…" : "") + " have")
                        + " click animations. Here everything on the slide shows at once. Check how it looks.");
                    status.Foreground = Warn;
                }
                else if (wordsSlide > 1 && wordsSlide <= p.Slides.Count && live != wordsSlide)
                {
                    var part = p.Sections.FirstOrDefault(x => x.Slides.Contains(wordsSlide)); // "slide 6 (Bridge)", when the notes say
                    SetStatus("The words you searched for are on slide " + wordsSlide + (part != null && !string.IsNullOrEmpty(part.Name) ? " (" + part.Name + ")" : "")
                        + ". To go there, type " + wordsSlide + " and press Enter.");
                    wordsHint = wordsSlide;
                }
                UpdateToday();
                thumbScroll.ScrollToTop();
                int token = ++loadToken;   // ...then the thumbnails fill in
                Dispatcher.BeginInvoke(new Action(() => { if (token == loadToken) { BuildThumbs(); HighlightLive(); } }), DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                Log.Write(ex);
                ShowError("Trouble showing " + e + ". The details were saved in the log.");
            }
        }

        int FirstVisible()
        {
            if (song == null) return 0;
            var s = song.Slides.FirstOrDefault(x => !x.Hidden);
            return s != null ? s.Number : 1;
        }

        // Expand common note abbreviations for volunteers without changing section matching.
        static string PartName(string name)
        {
            if (name == "C" || name == "Ch") return "Chorus";
            if (name == "Ref") return "Refrain";
            if (name != null && Regex.IsMatch(name, @"^[Vv][0-9]{1,2}$")) return "Verse " + name.Substring(1);
            return name;
        }

        void BuildSections()
        {
            sectionBar.Children.Clear();
            if (song == null) return;
            if (song.Sections.Count == 0)
            {
                sectionBar.Children.Add(new TextBlock { Text = "No verse buttons for this song. Click a slide, or type its number and press Enter.", Foreground = FgDim, FontSize = 13, Margin = new Thickness(2, 4, 0, 4) });
                return;
            }
            foreach (var sec in song.Sections)
            {
                // The slide number comes first: exactly what you would type to jump there.
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new TextBlock { Text = SlideList(sec.Slides, 3), FontWeight = FontWeights.SemiBold, Foreground = Accent, Margin = new Thickness(0, 0, 7, 0) });
                bool skipped=sec.Slides.All(omitted.Contains);
                row.Children.Add(new TextBlock { Text = (skipped ? "+ " : "") + PartName(sec.Name), Foreground=skipped ? Warn : Fg });
                var b = new Button();
                StyleButton(b, row);
                b.Margin = new Thickness(0, 0, 6, 6);
                b.Padding = new Thickness(12, 7, 12, 7);
                b.FontSize = 16;
                b.Background = BgPanel;
                b.BorderBrush = ButtonLine;
                b.BorderThickness = new Thickness(0, 0, 0, 2);
                b.Tag = sec;
                var target = sec;
                b.Click += (s, e) =>
                {
                    if (TooSoon(lastJump) || TooSoon(lastLoad)) return; // double-click must not skip ahead twice
                    lastJump = Clock.Now;
                    JumpToSection(target);
                    EnterShow();
                };
                b.MouseEnter += (s, e) => { if (target.Slides.Count > 0) { int nxt = target.Slides.FirstOrDefault(x => x > live); PrepareSlide(nxt > 0 ? nxt : target.Slides[0]); } };
                if(VerseNumber(sec)>0 && Pref.SelectVerses)
                {
                    var menu=new ContextMenu();
                    MenuAction(menu,"Sing now",()=>RestorePart(target,true));
                    MenuAction(menu,"Sing next",()=>RestorePart(target,false));
                    b.ContextMenu=menu;
                }
                b.ToolTip = (skipped ? "Restore and sing now. " : "")+"Slide " + string.Join(", ", sec.Slides);
                System.Windows.Automation.AutomationProperties.SetName(b, sec.Name + ", slide " + SlideList(sec.Slides, 3));
                sectionBar.Children.Add(b);
            }
        }

        /// <summary>"7,8" shows as "7-8"; "3,6" stays "3,6".</summary>
        static string SlideList(List<int> slides, int max)
        {
            var parts = new List<string>();
            for (int i = 0; i < slides.Count; i++)
            {
                int start = slides[i];
                while (i + 1 < slides.Count && slides[i + 1] == slides[i] + 1) i++;
                parts.Add(start == slides[i] ? start.ToString() : start + "-" + slides[i]);
            }
            if (parts.Count > max) return string.Join(", ", parts.Take(max)) + "…";
            return string.Join(", ", parts);
        }

        void JumpToSection(Section sec)
        {
            if(VerseNumber(sec)>0 && sec.Slides.Any(omitted.Contains)) { RestorePart(sec,true); return; }
            // Chorus on 3 and 6: go to the next one after where we are. A 2-slide part (7-8) counts as one.
            var starts = sec.Slides.Where((n, i) => i == 0 || sec.Slides[i - 1] != n - 1).ToList();
            int next = starts.FirstOrDefault(n => n > live);
            if (cover != null) { cover = null; UpdateCover(); }
            GoTo(next > 0 ? next : starts[0]);
        }

        int thumbToken;

        // ---- the slide pictures in the middle: as many across as the width allows, filling it evenly.
        // Sized by HEIGHT, so a song's words come out the same size in either screen shape (a 4:3 song shown
        // at 16:9 keeps its height). At the usual smallest (132), 44 pt lyrics on a 4:3 slide are about 11 px:
        // readable at arm's length; only a small screen goes down to 110 (about 9 px). At the largest the
        // pictures still use the small copy of each photo (640 px wide).
        const double ThumbGap = 12, ThumbMinH = 132, ThumbFloorH = 110, ThumbMaxH = 195;
        const double ThumbFrame = 6;  // the 3 px frame (red when live) on each side
        const double ThumbLabel = 29; // the verse name under each picture
        double thumbW = 224, thumbH = 168;

        /// <summary>Works out how many slides fit across and how wide each is; resizes the ones already there.
        /// True when anything changed.</summary>
        bool FitThumbs()
        {
            // room kept for the scroll bar, so the columns don't change when it comes and goes
            double avail = Math.Floor(thumbScroll.ActualWidth) - SystemParameters.VerticalScrollBarWidth;
            double tall = thumbScroll.ActualHeight;
            if (avail < 60 || tall < 60) return false; // not laid out yet
            double ar = song != null && song.FrameHeight > 0 ? song.FrameWidth / song.FrameHeight : AspectValue;
            Func<int, double> heightFor = k => Math.Floor((avail - (k - 1) * ThumbGap) / k - ThumbFrame) / ar;
            Func<double, double> rows = ht => tall / (ht + ThumbFrame + ThumbLabel + ThumbGap);
            // fewest across that are not too big...
            int n = Math.Max(1, (int)Math.Ceiling((avail + ThumbGap) / (ThumbMaxH * ar + ThumbFrame + ThumbGap)));
            // ...never so small the words can't be read...
            while (n > 1 && heightFor(n) < ThumbFloorH) n--;
            // ...and rather larger than small, unless one fewer across would leave hardly a row and a half in view (a short window)
            if (n > 1 && heightFor(n) < ThumbMinH && rows(heightFor(n - 1)) >= 1.6) n--;
            if (Pref.Size < 0 && heightFor(n+1) >= 78) n++;
            if (Pref.Size > 0 && n > 1) n--;
            double h = heightFor(n);
            if (Pref.Size <= 0 && rows(h) < 1.4)
            {
                // a short window: smaller, so part of the next row still shows (and one more across, if they now fit)
                h = Math.Max(Math.Min(ThumbFloorH, tall - ThumbLabel - ThumbFrame), tall / 1.4 - ThumbFrame - ThumbLabel - ThumbGap);
                while (n < 12 && Math.Max(ThumbFloorH, h * 0.8) <= heightFor(n + 1)) { n++; h = Math.Min(h, heightFor(n)); } // (rather than one picture beside an empty half)
            }
            double w = Math.Max(40, Math.Min(Math.Floor(Math.Min(h, heightFor(n)) * ar), Package.ThumbPx));
            h = Math.Round(w / ar);
            if (Math.Abs(w - thumbW) < 0.5 && Math.Abs(h - thumbH) < 0.5 && thumbs.Width == n * (w + ThumbFrame + ThumbGap)) return false;
            thumbW = w; thumbH = h;
            thumbs.Width = n * (w + ThumbFrame + ThumbGap); // (the last column's gap falls under the scroll bar)
            foreach (var cell in thumbs.Children.OfType<Border>()) SizeThumb(cell);
            return true;
        }

        void SizeThumb(Border cell)
        {
            var stack = cell.Child as StackPanel;
            if (stack == null) return;
            foreach (var child in stack.Children)
            {
                var frame = child as Border;
                var g = frame == null ? null : frame.Child as Grid;
                var vb = g == null ? null : g.Children.OfType<Viewbox>().FirstOrDefault();
                if (vb != null) { vb.Width = thumbW; vb.Height = thumbH; }
                var label = child as TextBlock;
                if (label != null) label.Width = thumbW;
            }
        }

        /// <summary>Fills the slide list a few slides at a time, so the keyboard keeps working while a long
        /// song (or one with a big photo on every slide) is still being drawn.</summary>
        void BuildThumbs()
        {
            thumbs.Children.Clear();
            thumbFrames.Clear();
            FitThumbs(); // (the shape may have changed)
            int token = ++thumbToken;
            if (song == null) return;
            if(Pref.Simple){BuildSimpleList();return;}
            thumbScroll.Content=thumbs;
            BuildThumbBatch(token, song, 0);
        }

        void BuildThumbBatch(int token, Presentation p, int from)
        {
            if (token != thumbToken || p != song || closed) return; // another song or shape was chosen meanwhile
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int i = from;
            for (; i < p.Slides.Count && (i == from || sw.ElapsedMilliseconds < 30); i++) AddThumb(p.Slides[i]);
            if (live > from && live <= i) HighlightLive(); // the slide on the screen just got its picture: mark it
            if (i >= p.Slides.Count)
            {
                // all drawn (song re-read or shape changed while on a later slide): once they are laid out,
                // scroll so the row after the live slide is in view too
                if (live > 1) Dispatcher.BeginInvoke(new Action(() => { if (token == thumbToken && !closed) HighlightLive(); }), DispatcherPriority.Loaded);
                return;
            }
            int next = i;
            Dispatcher.BeginInvoke(new Action(() => BuildThumbBatch(token, p, next)), DispatcherPriority.Background);
        }

        /// <summary>Gets a slide's photo ready at full size in a quiet moment, so the projector changes the
        /// instant that slide is asked for (the next slide, a typed slide number, a verse button under the mouse).</summary>
        void PrepareSlide(int n)
        {
            if (song == null || n < 1 || n > song.Slides.Count || n == live) return;
            var p = song; int from = live;
            Dispatcher.BeginInvoke(new Action(() => { if (p == song && live == from && !closed) { try { p.BuildSlide(n); } catch { } } }), DispatcherPriority.Background);
        }

        void AddThumb(SlideRef s)
        {
            double tw = thumbW, th = thumbH; // (FitThumbs: from the width of the middle)
            {
                var slide = s;
                var stack = new StackPanel();
                FrameworkElement pic;
                try { pic = song.BuildSlide(s.Number, true); }
                catch (Exception ex) { Log.Write(ex); pic = new Border { Background = Brushes.Black }; }
                var vb = new Viewbox { Width = tw, Height = th, Child = pic, Stretch = Stretch.Uniform };
                var g = new Grid();
                g.Children.Add(vb);
                var frame = new Border { BorderThickness = new Thickness(3), BorderBrush = Brushes.Transparent, Child = g, Background = Brushes.Black };
                stack.Children.Add(frame);
                string label = s.Label.Length > 0 ? PartName(s.Label) : (s.Number == 1 && song.Sections.Count > 0 ? "Title" : "");
                if (omitted.Contains(s.Number)) label = "Skipped  " + label;
                if (s.Hidden) label += (label.Length > 0 ? "  " : "") + "(hidden)";
                // click animations are not played: say so under the slide, quietly (in place of an empty label, or under a verse name)
                var caption = new TextBlock { Width = tw, Margin = new Thickness(3, 4, 0, 2), FontSize = 15,
                    FontWeight = FontWeights.SemiBold, Foreground = Fg, TextTrimming = TextTrimming.CharacterEllipsis };
                caption.Inlines.Add(new System.Windows.Documents.Run(s.Number.ToString()) { Foreground = Accent });
                if (label.Length > 0) caption.Inlines.Add(new System.Windows.Documents.Run("   " + label));
                stack.Children.Add(caption);
                if (s.Animated)
                    stack.Children.Add(new TextBlock { Text = "Animation: shows all at once", Foreground = Warn, FontSize = 13, Margin = new Thickness(3, label.Length == 0 ? 4 : 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Width = tw,
                        ToolTip = "This slide has click animations in PowerPoint. Here everything on it shows at once." });
                var cell = new Border { Child = stack, Margin = new Thickness(0, 0, ThumbGap, ThumbGap), Cursor = Cursors.Hand, Background = Brushes.Transparent, Opacity = s.Hidden || omitted.Contains(s.Number) ? 0.45 : 1 };
                cell.MouseLeftButtonUp += (o, e) =>
                {
                    if (cover != null) { cover = null; UpdateCover(); }
                    GoTo(slide.Number);
                    EnterShow();
                };
                thumbs.Children.Add(cell);
                thumbFrames.Add(frame);
            }
        }

        // ============================================================ live control

        void GoTo(int n,int pos=-1,bool remember=true)
        {
            if (song == null || n < 1 || n > song.Slides.Count) return;
            try
            {
                var output = display == null ? null : song.BuildSlide(n);
                var monitor = song.BuildSlide(n);
                if(remember) RememberStep();
                if(order!=null) cursor=pos>=0 && pos<order.Count && order[pos]==n ? pos : order.IndexOf(n);
                PresentSlide(n, output, monitor);
            }
            catch (Exception ex)
            {
                Log.Write(ex);
                ShowError("Trouble showing slide " + n + ". Check the projector and try another slide.");
            }
        }

        void PresentSlide(int n, FrameworkElement output, FrameworkElement monitor)
        {
            ClearGoto();
            if (display != null && held==null) display.ShowSlide(output, SlideId(n));
            livePreview.Child = new Viewbox { Child = monitor, Stretch = Stretch.Uniform };
            live = n;
            if (details.Visibility != Visibility.Visible)
            {
                details.Visibility = Visibility.Visible;
                RefreshTransport(outputPanel.ActualHeight);
            }
            HighlightLive();
            if (wordsHint > 0 && live == wordsHint) { wordsHint = 0; if (!errorTimer.IsEnabled) UpdateStatus(); } // "the words are on slide 4": done

            // section buttons: outline the part we are in
            foreach (var child in sectionBar.Children.OfType<Button>())
            {
                var sec = child.Tag as Section;
                bool active = sec != null && sec.Slides.Contains(live);
                child.BorderBrush = active ? Live : ButtonLine;
                child.Background = active ? BgPanel : BgItem;
                if (sec != null && sec.Slides.Contains(live)) child.BringIntoView(); // (only matters when there are more verse buttons than fit)
            }

            RefreshNavigation();
            SaveRecovery();
            if (!GuestLayer && (OnAir || Settings.Practice) && held==null && cover==null) NoteTodaySlide();
        }

        void RefreshNavigation()
        {
            int nx = NextVisible(live, +1);
            nextPreview.Child = null;
            if (nx > 0)
            {
                try { nextPreview.Child = new Viewbox { Child = song.BuildSlide(nx, true), Stretch = Stretch.Uniform }; }
                catch (Exception ex) { Log.Write(ex); nextPreview.Child = EmptyCaption("No preview"); }
            }
            UpdateCue(nx);
            PrepareSlide(nx);
            ShowNextUp();
            var sl = song.Slides[live - 1];
            string nt = sl.Notes.Length > 0 ? sl.Notes : song.Slides[0].Notes;
            notesText.Text = nt.Length > 4000 ? nt.Substring(0, 4000) + "…" : nt; // a huge paste must not freeze the screen
            UpdateLiveInfo();

        }

        void HighlightLive()
        {
            for (int i = 0; i < thumbFrames.Count; i++)
                {
                    thumbFrames[i].BorderBrush = (i + 1 == live) ? Accent : Brushes.Transparent;
                    if(Pref.Simple) thumbFrames[i].Background=i+1==live ? Selected : BgPanel;
                }
            if (live >= 1 && live - 1 < thumbFrames.Count)
            {
                if(Pref.Simple){
                    var row=thumbFrames[live-1];
                    if(row.ActualHeight>0)
                    {
                        double y=row.TranslatePoint(new Point(),thumbScroll).Y;
                        if(y<2 || y+row.ActualHeight>thumbScroll.ActualHeight-4)
                            thumbScroll.ScrollToVerticalOffset(Math.Max(0,thumbScroll.VerticalOffset+y-38));
                    }
                    return;
                }
                var cell = thumbFrames[live - 1].Parent as FrameworkElement;
                // Scroll so the slide on the screen AND the row after it are in view: the next slide's picture is
                // then always there to glance at (before, it was below the edge on every second step forward).
                // On a window too short for two rows, as much of the next row as fits.
                double rowBelow = cell == null ? 0 : Math.Max(0, Math.Min(cell.ActualHeight + 12, thumbScroll.ViewportHeight - cell.ActualHeight));
                if (cell != null) cell.BringIntoView(new Rect(0, 0, cell.ActualWidth, cell.ActualHeight + rowBelow));
            }
        }

        void UpdateLiveInfo()
        {
            // (while the screen is blanked this line still says which slide is waiting behind it:
            //  the amber label over the Live picture says "Screen is black" and how to bring it back)
            holdTool.Visibility=outputEnabled && !Settings.Practice ? Visibility.Visible : Visibility.Collapsed;
            liveCaption.Text=GuestLayer ? "Staged" : Settings.Practice ? "Practice" : !outputEnabled ? "Output off" : held!=null ? "Held · staging" : display==null || display.Monitor==null ? "Local" : "Live";
            NoteSongShown();
            for (int i = 0; i < transport.Children.Count; i++)
            {
                var button = (Button)transport.Children[i];
                bool usable = song != null && (cover != null || NextVisible(live, i == 0 ? -1 : 1) != 0);
                button.IsEnabled = usable;
                button.Opacity = usable ? 1 : 0.55;
            }
            liveInfo.Foreground = Fg; liveInfo.FontWeight = FontWeights.Normal;
            livePreview.BorderBrush = GuestLayer || song == null || live < 1 || display==null || display.Monitor==null ? Line : held!=null ? Warn : Live; // red only when something is on the screen
            liveDot.Fill = GuestLayer || song == null || live < 1 || display==null || display.Monitor==null ? FgFaint : held!=null ? Warn : Live;
            if (song == null || live < 1) { liveInfo.Text = cover == LogoCover ? "Logo on the screen" : "No song open"; liveInfo.Foreground = FgDim; return; }
            if (displayShut && display == null)
            {
                liveInfo.Text = "Not being shown. Output off."; liveInfo.Foreground = Warn; liveInfo.FontWeight = FontWeights.SemiBold;
                livePreview.BorderBrush = Line; liveDot.Fill = FgFaint;
                return;
            }
            var sl = song.Slides[live - 1];
            liveInfo.Text = (sl.Label.Length > 0 ? PartName(sl.Label)+Occurrence(song,sl) + ", slide " : "Slide ") + live + " of " + song.Slides.Count;
        }

        int NextVisible(int from, int dir)
        {
            if (song == null) return 0;
            if(order!=null)
            {
                if(from==0) return order[0];
                if(from==song.Slides.Count+1) return order.Last();
                if(from==live && cursor>=0) return cursor+dir>=0 && cursor+dir<order.Count ? order[cursor+dir] : 0;
            }
            for (int n = from + dir; n >= 1 && n <= song.Slides.Count; n += dir)
                if (!song.Slides[n - 1].Hidden && !omitted.Contains(n)) return n;
            return 0;
        }

        void StepByMouse(int direction)
        {
            if (TooSoon(lastJump)) return;
            lastJump = Clock.Now;
            Step(direction);
        }

        void Step(int dir)
        {
            if (song == null) return;
            ClearGoto();
            // Moving on while the screen is blacked out brings the picture back, like PowerPoint.
            if (!GuestLayer && cover != null) { RememberStep(); cover = null; UpdateCover(); return; }
            int n = NextVisible(live, dir);
            if (n > 0) GoTo(n, cursor<0 ? -1 : cursor+dir);
        }

        void ToggleCover(Brush color)
        {
            letterTimer.Stop(); pendingLetter = (char)0; // a B waiting to be decided is now decided
            if (color == LogoCover && logo == null) return; // (no logo file: nothing to show)
            RememberStep();
            if(guestSlate) { SetStatus("Output protected. Use Connect to return to a song."); return; }
            cover = cover == color ? null : color;
            if(guestActive) guestCover=cover;
            UpdateCover();
        }

        void UpdateCover()
        {
            if(GuestLayer) cover=guestCover;
            if (cover == LogoCover && logo == null) cover = null; // (never a blank "logo")
            if (cover != LogoCover && logo != null && logoFile == null) { logo = null; logoBtn.Visibility = Visibility.Collapsed; } // its file was taken away while it showed
            if (display != null) SendCover();
            if(room!=null) SyncGuest();
            if (!GuestLayer && (OnAir || Settings.Practice) && held==null && cover==null && song!=null) NoteTodaySlide();
            NoteSongShown(); // (the logo is not words on the screen, like black and white)
            // a blanked screen is impossible to miss: black button turns black with a red edge, white turns white
            bool blk = cover == Brushes.Black, wht = cover == Brushes.White, lg = cover == LogoCover;
            blackBtn.Foreground = blk ? Brushes.White : Fg;
            logoBtn.Foreground = lg ? Brushes.White : Fg;
            blackBtn.Background = blk ? Brushes.Black : BgItem;
            blackBtn.BorderBrush = blk ? Live : ButtonLine;
            whiteBtn.Background = wht ? Hex("#F2F2F2") : BgItem;
            whiteBtn.Foreground = wht ? Hex("#111111") : Fg;
            whiteBtn.BorderBrush = wht ? Live : ButtonLine;
            logoBtn.Background = lg ? Brushes.Black : BgItem; // like Black: what the button shows is what is on the screen
            logoBtn.BorderBrush = lg ? Live : ButtonLine;
            coverOverlay.Visibility = cover != null ? Visibility.Visible : Visibility.Collapsed;
            coverLogo.Child = lg ? DisplayWindow.LogoPicture(logo, AspectValue) : null;
            // over the logo the label sits low, so the logo itself can be seen above it
            var label = (FrameworkElement)coverText.Parent;
            label.VerticalAlignment = lg ? VerticalAlignment.Bottom : VerticalAlignment.Center;
            label.Margin = new Thickness(0, 0, 0, lg ? 12 : 0);
            if (cover != null)
            {
                bool black = cover == Brushes.Black;
                coverOverlay.Background = lg ? logoBack : black ? Brushes.Black : Hex("#F2F2F2");
                coverText.Inlines.Clear();
                coverText.Inlines.Add(new System.Windows.Documents.Run(lg ? "Logo is showing" : black ? "Screen is black" : "Screen is white"));
                coverText.Inlines.Add(new System.Windows.Documents.LineBreak());
                coverText.Inlines.Add(new System.Windows.Documents.Run(lg ? "Press L to show the slide" : black ? "Press B to show the slide" : "Press W to show the slide") { FontSize = 14, FontWeight = FontWeights.Normal });
            }
            UpdateLiveInfo();
            SaveRecovery();
        }

        void SendCover()
        {
            if (display == null) return;
            if (cover == LogoCover && logo != null) display.SetCover(null, logo, logoBack, AspectValue);
            else display.SetCover(cover == LogoCover ? null : cover);
        }

        /// <summary>Which slide is up, as the projector is told it: the same id twice is never faded.</summary>
        string SlideId(int n) { return (songEntry != null ? songEntry.Path : "") + "#" + n + "@" + settings.Aspect + "/" + loadedStamp; }

        SongEntry gotoSong;   // set when the typed number is a song number, not a slide
        int gotoSlide;        // set when the typed number is a slide in this song
        bool gotoStale;       // the last Enter found nothing: the next digit starts a new number

        void TypeGotoDigit(string d)
        {
            if (gotoStale || gotoDigits.Length >= 6) { gotoDigits = ""; gotoStale = false; }
            gotoDigits += d;
            ShowGoto();
        }

        /// <summary>Works out what the typed number means: a slide here, or another song ("004" is always a song).</summary>
        void ResolveGoto()
        {
            gotoSlide = 0; gotoSong = null;
            if (gotoDigits.Length == 0) return;
            bool padded = gotoDigits.Length > 1 && gotoDigits[0] == '0';
            int n;
            if (!padded && int.TryParse(gotoDigits, out n) && song != null && n >= 1 && n <= song.Slides.Count) gotoSlide = n;
            else if (!slideCommand) gotoSong = FindByNumber(gotoDigits);
        }

        Section NumberedVerse(string digits)
        {
            int number;
            if (song == null || !int.TryParse(digits, out number) || number < 1) return null;
            // Ambiguous labels should not silently send the wrong slide.
            var matches=Verses(song).Where(s=>VerseNumber(s)==number).Take(2).ToArray();
            return matches.Length==1 ? matches[0] : null;
        }

        void JumpByVerse(string digits)
        {
            var verse=NumberedVerse(digits);
            ClearGoto();
            EnterShow();
            if (verse==null)
            {
                ShowError("No unique marker for verse "+digits+". Check Song > Song information > Verse map.");
                return;
            }
            RestorePart(verse,true);
        }

        void ShowGoto()
        {
            if (gotoDigits.Length == 0) { ClearGoto(); return; }
            ResolveGoto();
            bool ok = gotoSlide > 0;
            gotoText.Inlines.Clear();
            string head = ok ? "Go to slide " + gotoSlide : gotoSong != null ? "Song " + gotoSong.ShownNumber : (slideCommand ? "No slide " : "No slide or song ") + gotoDigits;
            gotoText.Inlines.Add(new System.Windows.Documents.Run(head) { FontWeight = FontWeights.SemiBold });
            gotoText.Inlines.Add(new System.Windows.Documents.LineBreak());
            string sub;
            if (ok) PrepareSlide(gotoSlide);
            if (ok) { string label = song.Slides[gotoSlide - 1].Label; sub = (label.Length > 0 ? label + ". " : "") + "Press Enter."; }
            else if (gotoSong != null) sub = gotoSong.Title + (string.IsNullOrEmpty(gotoSong.Hint) ? "" : " (" + gotoSong.Hint + ")") + ". Press Enter to open it.";
            else sub = "Only " + (song == null ? 0 : song.Slides.Count) + " slides in this song. Press Esc.";
            gotoText.Inlines.Add(new System.Windows.Documents.Run(sub) { FontSize = 14, Foreground = ok || gotoSong != null ? FgDim : Warn });
            var verse = NumberedVerse(gotoDigits);
            gotoText.Inlines.Add(new System.Windows.Documents.LineBreak());
            gotoText.Inlines.Add(new System.Windows.Documents.Run(verse == null
                ? "No verse " + gotoDigits + " marker."
                : "Tab   Verse " + VerseNumber(verse) + "   ·   slide " + PartSlides(song,verse)[0])
                { FontSize=14, Foreground=verse==null ? FgDim : Accent });
            gotoBox.Visibility = Visibility.Visible;
        }

        void ClearGoto()
        {
            slideCommand = false;
            gotoDigits = "";
            gotoSong = null;
            gotoSlide = 0;
            gotoStale = false;
            gotoBox.Visibility = Visibility.Collapsed;
        }

        // ============================================================ screen shape (4:3 / 16:9)

        double AspectValue { get { return settings.Aspect == "16:9" ? 16.0 / 9.0 : 4.0 / 3.0; } }

        void SetAspect(string a)
        {
            if (settings.Aspect != a) { settings.Aspect = a; settings.Save(); }
            aspectPicked = true;
            UpdateFirstRun();
            UpdateAspect();
            RestoreFocus();
        }

        void UpdateAspect()
        {
            bool wide = settings.Aspect == "16:9";
            btn43.Background = wide ? BgItem : Selected;
            btn169.Background = wide ? Selected : BgItem;
            // previews take the chosen shape, so what you see is what the projector shows
            double ar = AspectValue;
            SizePreviews();
            FitRightColumn();
            if (display != null && display.Monitor == null && IsLoaded) display.Height = display.Width / ar + 24; // new shape, same place
            if (cover == LogoCover) UpdateCover(); // the logo fits inside the new shape too
            if (song == null) return;
            song.TargetAspect = ar;
            int keep = live;
            string typing = gotoDigits; // a slide number being typed survives the switch
            BuildThumbs();
            if (keep > 0) GoTo(keep,cursor,false);
            if (typing.Length > 0) { gotoDigits = typing; ShowGoto(); }
        }

        void SizePreviews()
        {
            double ar = AspectValue;
            livePreview.Height = Math.Min(Math.Round((LiveWidth - 6) / ar) + 6,Math.Max(85,((FrameworkElement)Content).ActualHeight-340));
            nextPreview.Height = Math.Round((nextPreview.Width - 4) / ar) + 4;
            gotoBox.MaxWidth = LiveWidth - 32; // the go-to box stays inside the Live picture when the column narrows
        }

        /// <summary>A short screen (a small laptop, or Windows scaling at 125% and up): the right column gets narrower, which
        /// makes the Live picture lower, so the Next picture under it is not cut off. On any normal screen it stays 400.</summary>
        void FitRightColumn()
        {
            var root = Content as FrameworkElement;
            if (root == null || rightCol == null || root.ActualHeight <= 0 || topBarBorder.ActualHeight <= 0) return;
            double ar = AspectValue;
            nextPreview.Width = root.ActualHeight < 474 ? 75 : root.ActualHeight < 530 ? 104 : root.ActualHeight < 610 ? 128 : 168;
            if(notesPane!=null && notesPane.Visibility==Visibility.Collapsed && root.ActualHeight>650)
                nextPreview.Width=Math.Min(230,Math.Floor((root.ActualHeight-510)*ar));
            nextPreview.Height = Math.Round((nextPreview.Width - 4) / ar) + 4;
            double nextH = nextPreview.Height;
            // everything in the right column that is not the Live picture: margins, the "Live" and "Next" lines, the Next picture
            double bodyHeight = root.ActualHeight - topBarBorder.ActualHeight - statusBar.ActualHeight;
            double room = bodyHeight - (12 + 36 + 14 + 24 + nextH + 6) - 74;
            double want = Math.Min(RightWidth+Pref.OutputSize*85+(Pref.Simple ? 80 : 0), Math.Floor((room - 6) * ar) + 6 + 29);
            if(Pref.PaneWidth>0) want=Pref.PaneWidth;
            want = Math.Min(want, root.ActualWidth - (leftPanel.Visibility==Visibility.Visible ? 230 : 0) - 284); // a narrow window: the middle keeps room for one whole slide picture
            want = Math.Max(root.ActualHeight < 440 ? 248 : 270, want);
            if (Math.Abs(want - rightWidth) < 0.5) { SizePreviews();return; }
            rightWidth = want;
            rightCol.Width = new GridLength(want);
            SizePreviews();
        }

        // ============================================================ projector

        static ScreenInfo[] Screens() { return ScreenInfo.All(); }

        ScreenInfo MyScreen() { return ScreenInfo.Of(this); }

        /// <summary>The monitor the projector output should use, or null for the small preview window.</summary>
        bool Pinned { get { return settings.ProjectorSig.StartsWith("device:") || settings.ProjectorSig.StartsWith("port:"); } }

        ScreenInfo ProjectorScreen()
        {
            var screens = Screens();
            if (settings.Projector == "window") return null;
            if (Pinned && settings.Projector!="") return Displays.Resolve(screens,settings.ProjectorSig);
            var chosen = screens.FirstOrDefault(s => s.DeviceName == settings.Projector);
            if (chosen != null) return chosen;
            // automatic, like PowerPoint: a screen that isn't the one this window is on (prefer non-main)
            string mine = MyScreen().DeviceName;
            return screens.FirstOrDefault(s => !s.Primary && s.DeviceName != mine) ?? screens.FirstOrDefault(s => s.DeviceName != mine);
        }

        // Output permission is session-only. Choosing a screen is separate from sending slides.
        void ToggleOutput()
        {
            if (Settings.Practice) return;
            if (outputEnabled)
            {
                if(OutputLocked && (TestMode || MessageBox.Show(this,"Stop locked output and reveal the desktop?","Stop output",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)) return;
                outputEnabled=false;
                StopPattern();
                if (display!=null) display.Close();
                UpdateProjectorButton();
                UpdateLiveInfo();
                UpdateStatus();
                return;
            }
            CheckTopology();
            if(mirrored==true && (TestMode || MessageBox.Show(this,MirrorWarning+"\n\nStart output anyway?","Duplicate displays",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)) return;
            if (settings.Projector=="")
            {
                SetStatus("Select a display first, then click Start output.");
                if (!TestMode) ShowProjectorMenu();
                return;
            }
            if (settings.Projector!="window")
            {
                var screens=Screens();
                var target=Pinned ? Displays.Resolve(screens,settings.ProjectorSig) :
                    screens.FirstOrDefault(x=>x.DeviceName==settings.Projector);
                if (target==null || screens.Length<2)
                {
                    ShowError("Display unavailable. Choose a connected extended display or a local window.");
                    return;
                }
            }
            outputEnabled=true;
            ApplyProjector(true);
        }

        void ApplyProjector(bool userAction)
        {
            if (Settings.Practice) { projectorBtn.Content="Practice"; outputSwitch.Visibility=Visibility.Collapsed; return; }
            if (!outputEnabled)
            {
                UpdateProjectorButton();
                UpdateLiveInfo();
                UpdateStatus();
                return;
            }
            StopPattern();
            if (display == null)
            {
                display = new DisplayWindow();
                display.Closed += (s, e) =>
                {
                    StopPattern();
                    display = null;
                    ReleaseGuest();
                    if (closed) return;
                    displayShut=outputEnabled;
                    outputEnabled=false;
                    if (held!=null)
                    {
                        held=null;
                        // A different song may have been staged during Hold.
                        if (songEntry!=null) NoteSongOpened(songEntry,song);
                    }
                    holdTool.Content="Hold";
                    holdTool.Foreground=Fg;
                    UpdateProjectorButton();
                    UpdateLiveInfo();
                    UpdateStatus();
                    SaveRecovery();
                    if (displayShut) ShowError("Output window closed. Choose Start output when ready.");
                };
            }
            displayShut = false;
            var target = ProjectorScreen();
            if (target != null && target.DeviceName == MyScreen().DeviceName)
            {
                // Never cover the operator: move this window to another screen, or use the preview window.
                var other = Screens().Where(s=>s.DeviceName!=target.DeviceName).OrderByDescending(s=>s.Primary).FirstOrDefault();
                if (other != null) MoveOperatorTo(other); else target = null;
            }
            if(guestActive && (room==null || !GuestReady || (!userAction && (target==null || target.DeviceName!=display.Monitor)))) ProtectGuest();
            display.SetGuest(GuestLayer,guestActive ? sentFrame : null);
            // Set the cover at full opacity before a newly opened or rerouted window is visible.
            display.Fade=false;
            SendCover();
            if (target != null) display.TakeOver(target);
            else display.AsWindow(MyScreen(), Native.ScaleOf(this), AspectValue);
            display.Fade = FadeOn;
            if(room!=null) SyncGuest();
            if(held!=null) display.ShowSlide(held.BuildSlide(heldSlide),heldId);
            else if (song != null && live > 0) display.ShowSlide(song.BuildSlide(live), SlideId(live));
            if (!GuestLayer && (OnAir || Settings.Practice) && held==null && cover==null && song!=null) NoteTodaySlide();
            UpdateProjectorButton();
            UpdateLiveInfo();
            UpdateStatus();
            if (userAction && ScreenInfo.Fake == null) Activate();
            if (IsActive) RestoreFocus();
        }

        bool displayShut;            // the output window was closed by hand
        string lastRealProjector;    // the choice before "small window" (Esc safety exit or the menu), for F5

        static string SigOf(ScreenInfo s) { return s.Bounds.Width + "x" + s.Bounds.Height + "|" + (s.Primary ? "main" : "second"); }

        void MoveOperatorTo(ScreenInfo screen)
        {
            WindowState = WindowState.Normal;
            Native.Place(this, screen.WorkingArea, false);
            if (ScreenInfo.Fake == null) WindowState = WindowState.Maximized; // (made-up test screens have nothing to maximize on)
        }

        void ShowProjectorMenu()
        {
            if (Settings.Practice) { SetStatus("Practice only. Close this window to finish."); return; }
            var menu = new ContextMenu { PlacementTarget = projectorBtn, Placement = PlacementMode.Bottom, FontSize = 15 };
            var screens = Screens();
            var selected=settings.Projector=="" ? null : ProjectorScreen();
            menu.Items.Add(new MenuItem { Header=OutputLocked ? "Output locked" : outputEnabled ? "Switch output now" : "Choose a display · output stays off",IsEnabled=false });
            CheckTopology();
            if(mirrored==true) menu.Items.Add(new MenuItem { Header=MirrorWarning, IsEnabled=false });
            var guard=new MenuItem { Header="Live output lock",IsCheckable=true,IsChecked=Pref.LockOutput };
            guard.Click+=(s,e)=>{ Pref.LockOutput=guard.IsChecked; settings.Save(); UpdateProjectorButton(); };
            menu.Items.Add(guard);
            AddDestinations(menu,screens);
            for (int i = 0; i < screens.Length; i++)
            {
                var sc = screens[i];
                string text = DisplayName(sc,i+1);
                var item = new MenuItem { Header = text, IsEnabled=!OutputLocked, IsCheckable = true, IsChecked = selected!=null && selected.DeviceName==sc.DeviceName };
                item.Click += (s, e) => { RouteTo(Displays.Token(sc)); };
                menu.Items.Add(item);
            }
            menu.Items.Add(MenuSeparator());
            var win = new MenuItem { Header = "Local window", IsEnabled=!OutputLocked, IsCheckable = true, IsChecked = settings.Projector == "window" };
            win.Click += (s, e) => UseLocalWindow();
            menu.Items.Add(win);
            var ident = new MenuItem { Header = "Identify screens", IsEnabled=!OutputLocked };
            ident.Click += (s, e) => IdentifyScreens();
            menu.Items.Add(ident);
            menu.Items.Add(MenuSeparator());
            var fade = new MenuItem { Header = "Fade between slides", IsCheckable = true, IsChecked = FadeOn };
            if (SlowGraphics)
            {
                // a fade drawn without the graphics card can stutter: it stays off on this computer
                fade.Header = "Fade between slides (not available: this computer has no graphics acceleration)";
                fade.IsChecked = false; fade.IsEnabled = false;
            }
            fade.Click += (s, e) => SetFade(settings.Fade == "off");
            menu.Items.Add(fade);
            if (logo != null)
            {
                var showLogo = new MenuItem { Header = "Show the logo (L)", IsCheckable = true, IsChecked = cover == LogoCover };
                showLogo.Click += (s, e) => ToggleCover(LogoCover);
                menu.Items.Add(showLogo);
            }
            else menu.Items.Add(new MenuItem { Header = "Logo: put a picture named logo.png in the songs folder", IsEnabled = false });
            menu.Items.Add(MenuSeparator());
            MenuAction(menu, "Check projector and folder", ShowDiagnostics);
            MenuAction(menu, "Settings and profiles", ShowSettings);
            var keysItem = new MenuItem { Header = "Keys and mouse (F1)" };
            keysItem.Click += (s, e) => ShowHelp();
            menu.Items.Add(keysItem);
            var about = new MenuItem { Header = "About Phos" };
            about.Click += (s, e) => ShowAbout();
            menu.Items.Add(about);
            menu.Closed += (s, e) => RestoreFocus();
            menu.IsOpen = true;
        }

        /// <summary>" (4:3)" for a screen whose shape matches one of the slide shapes.</summary>
        static string ShapeName(int w, int h)
        {
            if (h <= 0) return "";
            double r = (double)w / h;
            if (Math.Abs(r - 4.0 / 3) < 0.03) return ", 4:3";
            if (Math.Abs(r - 16.0 / 9) < 0.03) return ", 16:9";
            if (Math.Abs(r - 1.6) < 0.03) return ", 16:10";
            return "";
        }

        void IdentifyScreens()
        {
            if(BlockRoute() || Settings.Practice) return;
            var screens = Screens();
            double scale = Native.ScaleOf(this);
            if (display != null) display.PauseTop();
            for (int i = 0; i < screens.Length; i++)
            {
                var w = new Window
                {
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, ShowInTaskbar = false, ShowActivated = false,
                    Background = Hex("#E0101010"), WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000,
                    Content = new Viewbox { Margin = new Thickness(20), Child = new TextBlock { Text = (i + 1).ToString(), Foreground = Brushes.White, FontWeight = FontWeights.Bold } }
                };
                var b = screens[i].Bounds;
                int size = (int)(260 * scale);
                var rect = new System.Drawing.Rectangle(b.X + b.Width / 2 - size / 2, b.Y + b.Height / 2 - size / 2, size, size);
                w.Show();
                Native.Place(w, rect, true);
                var win = w;
                Dispatcher.BeginInvoke(new Action(() => Native.Place(win, rect, true)), DispatcherPriority.Background);
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                t.Tick += (s, e) => { t.Stop(); win.Close(); };
                t.Start();
            }
            RestoreFocus();
        }

        void OnDisplaysChanged(object sender, EventArgs e)
        {
            // Projector plugged in / unplugged / resolution changed: follow it (Windows sends several of these).
            Dispatcher.BeginInvoke(new Action(() => { displayTimer.Stop(); displayTimer.Start(); }));
        }

        void UpdateProjectorButton()
        {
            projectorBtn.Foreground=Fg;
            string label="Displays";
            var screens=Screens();
            var selected=display!=null && display.Monitor!=null
                ? screens.FirstOrDefault(s=>s.DeviceName==display.Monitor)
                : settings.Projector=="" || settings.Projector=="window" ? null :
                    Pinned ? Displays.Resolve(screens,settings.ProjectorSig) : screens.FirstOrDefault(s=>s.DeviceName==settings.Projector);
            if (selected!=null)
            {
                label=Destination(selected);
                if (label=="") label="Screen "+(Array.IndexOf(screens,selected)+1);
            }
            else if (settings.Projector=="window" || (settings.Projector=="" && display!=null)) label="Preview window";
            else if (settings.Projector!="") { label="Unavailable"; projectorBtn.Foreground=Warn; }
            if(mirrored==true) { label="Duplicated"; projectorBtn.Foreground=Warn; }
            else if(OutputLocked) label="Locked";
            projectorBtn.Content=IconText(GlyphScreen,label,true);
            projectorBtn.ToolTip=mirrored==true ? MirrorWarning : OutputLocked ? "Unlock in Displays to change output" : "Choose display · "+label;
            System.Windows.Automation.AutomationProperties.SetName(projectorBtn, "Display: "+label);
            outputSwitch.Content=outputEnabled ? "Stop output" : "Start output";
            outputSwitch.Background=outputEnabled ? Live : Mark;
            outputSwitch.Foreground=Brushes.White;
            outputSwitch.ToolTip=outputEnabled ? "Close the output window. The desktop may become visible. Use Black to keep the screen covered." :
                "Show the prepared slide on the selected display.";
            UpdateFirstRun();
        }

        // ============================================================ fade and logo

        /// <summary>Windows draws this program without the graphics card (render tier 0: an old laptop, a remote
        /// desktop, a missing driver). A fade would then be drawn by the processor and could stutter: it stays off.</summary>
        public static bool SlowGraphics
        {
            get { return testTier.HasValue ? testTier.Value == 0 : (RenderCapability.Tier >> 16) == 0 || RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly; }
        }
        static int? testTier;

        bool FadeOn { get { return settings.Fade != "off" && !SlowGraphics; } }

        /// <summary>L shows the logo only when there is one; without a logo file L is an ordinary letter, as it always was.</summary>
        bool LogoKey { get { return logo != null; } }

        void SetFade(bool on)
        {
            settings.Fade = on ? "on" : "off";
            settings.Save();
            if (display != null) display.Fade = FadeOn;
        }

        static readonly string[] LogoExtensions = { ".png", ".jpg", ".jpeg" };

        /// <summary>logo.png / logo.jpg (any capitals) straight in the songs folder, or null.</summary>
        static string FindLogoFile(string folder)
        {
            try
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
                return Directory.GetFiles(folder, "logo.*")
                    .Where(f => string.Equals(Path.GetFileNameWithoutExtension(f), "logo", StringComparison.OrdinalIgnoreCase)
                             && LogoExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .OrderBy(f => Array.IndexOf(LogoExtensions, Path.GetExtension(f).ToLowerInvariant()))
                    .FirstOrDefault();
            }
            catch { return null; }
        }

        /// <summary>Reads the logo picture (on a background thread: the songs folder can be a slow network drive).
        /// Only re-read when the file changed. A picture that cannot be read keeps the logo there was.</summary>
        void ReadLogo(string folder, bool tell, bool immediate = false)
        {
            if (closed) return;
            Action<string, string, BitmapSource, Brush, string> apply = (file, stamp, pic, back, error) =>
            {
                if (closed || folder != settings.SongsFolder) return;
                if (error != null)
                {
                    // a picture still being copied in reads as broken: look again a little later before saying so
                    if (tell && logoRetries < 3 && !TestMode) { logoRetries++; logoTimer.Interval = TimeSpan.FromSeconds(1.5); logoTimer.Stop(); logoTimer.Start(); return; }
                    logoRetries = 0; logoTimer.Interval = TimeSpan.FromMilliseconds(600);
                    logoBad = file + "|" + stamp; // (not tried again until the file changes)
                    Log.Write("Logo " + file + " could not be read: " + error);
                    if (tell) ShowError("The logo picture " + Path.GetFileName(file) + " could not be read. Save it again as a .png or .jpg file.");
                    return;
                }
                bool had = logo != null;
                logoRetries = 0; logoTimer.Interval = TimeSpan.FromMilliseconds(600);
                logoFile = file; logoStamp = stamp;
                if (file == null && cover == LogoCover) return; // gone while it is showing: it stays up until L or the next slide
                logo = pic; logoBack = back ?? Brushes.Black;
                logoBtn.Visibility = logo != null && !Pref.Simple ? Visibility.Visible : Visibility.Collapsed;
                if (cover == LogoCover) UpdateCover(); // a new picture while the logo is showing: the new one goes up
                if (tell && logo != null && !errorTimer.IsEnabled) SetStatus(had ? "The logo was updated from " + Path.GetFileName(file) + "." : "Logo found: " + Path.GetFileName(file) + ". Press L to show it.");
            };
            // (the self-tests read it straight away, so their first key already knows about the logo)
            Action<string, string, BitmapSource, Brush, string> post = (a1, a2, a3, a4, a5) => { if (TestMode || immediate) apply(a1, a2, a3, a4, a5); else Dispatcher.BeginInvoke(apply, a1, a2, a3, a4, a5); };
            string current = logoFile, currentStamp = logoStamp, bad = logoBad;
            WaitCallback work = _ =>
            {
                string file = FindLogoFile(folder);
                string stamp = file == null ? null : FileStamp(file);
                if (file == current && stamp == currentStamp && (file == null || logo != null)) return; // nothing changed
                if (file != null && file + "|" + stamp == bad) return; // the same broken picture as last time
                if (file == null) { post(null, null, null, null, null); return; }
                try
                {
                    Brush back;
                    var pic = LoadLogo(file, out back);
                    post(file, stamp, pic, back, null);
                }
                catch (Exception ex) { post(file, stamp, null, null, ex.Message); }
            };
            if (TestMode || immediate) work(null); else ThreadPool.QueueUserWorkItem(work);
        }

        /// <summary>Decodes the logo (at most 2560 pixels wide: a 24-megapixel photo must not fill the memory), and finds
        /// the colour around it: when the picture's edge is one even colour, the rest of the screen is filled with it,
        /// so a logo on navy fills a 16:9 screen with navy instead of black bars. Otherwise black.</summary>
        public static BitmapSource LoadLogo(string file, out Brush back)
        {
            byte[] bytes = null;
            for (int attempt = 0; ; attempt++)
            {
                // (it may still be being copied in, or open in a picture editor)
                try { bytes = File.ReadAllBytes(file); break; }
                catch (IOException) { if (attempt >= 4) throw; Thread.Sleep(200); }
            }
            BitmapSource pic;
            using (var ms = new MemoryStream(bytes))
            {
                var probe = BitmapFrame.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                int w = probe.PixelWidth, h = probe.PixelHeight;
                ms.Position = 0;
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                if (w >= h && w > 2560) bi.DecodePixelWidth = 2560;
                else if (h > w && h > 2560) bi.DecodePixelHeight = 2560;
                bi.StreamSource = ms;
                bi.EndInit();
                pic = bi;
            }
            pic.Freeze();
            back = EdgeColour(pic);
            return pic;
        }

        static Brush EdgeColour(BitmapSource pic)
        {
            try
            {
                // a small copy is enough to look at the edge
                double s = Math.Min(1.0, 96.0 / Math.Max(pic.PixelWidth, pic.PixelHeight));
                BitmapSource small = s < 1 ? (BitmapSource)new TransformedBitmap(pic, new ScaleTransform(s, s)) : pic;
                var conv = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight;
                if (w < 2 || h < 2) return Brushes.Black;
                var px = new byte[w * h * 4];
                conv.CopyPixels(px, w * 4, 0);
                var edge = new List<int>();
                for (int x = 0; x < w; x++) { edge.Add(x); edge.Add((h - 1) * w + x); }
                for (int y = 1; y < h - 1; y++) { edge.Add(y * w); edge.Add(y * w + w - 1); }
                double r = 0, g = 0, b = 0;
                foreach (int i in edge)
                {
                    if (px[i * 4 + 3] < 250) return Brushes.Black; // see-through edge: black around it
                    b += px[i * 4]; g += px[i * 4 + 1]; r += px[i * 4 + 2];
                }
                r /= edge.Count; g /= edge.Count; b /= edge.Count;
                // one even colour all round? (a photo or a busy edge: black is the safe frame)
                int off = edge.Count(i => Math.Abs(px[i * 4 + 2] - r) + Math.Abs(px[i * 4 + 1] - g) + Math.Abs(px[i * 4] - b) > 30);
                if (off > edge.Count / 50) return Brushes.Black;
                var br = new SolidColorBrush(Color.FromRgb((byte)Math.Round(r), (byte)Math.Round(g), (byte)Math.Round(b)));
                br.Freeze();
                return br;
            }
            catch { return Brushes.Black; }
        }

        void WatchLogo(string folder)
        {
            if (logoWatcher != null) { logoWatcher.Dispose(); logoWatcher = null; }
            try
            {
                logoWatcher = new FileSystemWatcher(folder, "logo.*") { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
                FileSystemEventHandler later = (s, e) => Dispatcher.BeginInvoke(new Action(() => { logoTimer.Stop(); logoTimer.Start(); }));
                logoWatcher.Created += later; logoWatcher.Changed += later; logoWatcher.Deleted += later;
                logoWatcher.Renamed += (s, e) => later(s, e);
                logoWatcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) { Log.Write(ex); logoWatcher = null; }
        }

        bool ProjectorCoversMe()
        {
            return display != null && display.Monitor != null && display.Monitor == MyScreen().DeviceName;
        }

        // ============================================================ keyboard

        // B and W blank the screen, but they are also the first letter of many song names ("Be Thou
        // My Vision", "When I Survey"). So they wait a moment: if another letter follows quickly,
        // it was a name being typed and becomes a search; if not, the screen goes black or white.
        // Clicker "blank" keys (. and ,) and the buttons act at once.
        readonly DispatcherTimer letterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        char pendingLetter;      // 'b' or 'w' waiting to see if a word follows
        char rescueLetter;       // B/W that already blanked the screen, in case it was the start of a slow-typed name
        DateTime rescueUntil;
        Brush rescueCover;       // what the screen was before that B/W
        DateTime lastAdd = DateTime.MinValue;
        bool userMovedSelection; // Up/Down used in the list since the search last changed

        void StartPendingLetter(char ch)
        {
            pendingLetter = ch;
            rescueLetter = (char)0;
            letterTimer.Stop();
            letterTimer.Start();
        }

        void CommitPendingLetter()
        {
            letterTimer.Stop();
            char ch = pendingLetter;
            pendingLetter = (char)0;
            rescueCover = cover;
            if (ch == 'b') ToggleCover(Brushes.Black);
            else if (ch == 'w') ToggleCover(Brushes.White);
            else if (ch == 'l') ToggleCover(LogoCover);
            else if (ch == 'f') EnterFind(null);
            // A slow typist's next letter within 1.5 s undoes the blank and becomes a search ("b", pause, "e thou").
            if (ch == 'b' || ch == 'w' || ch == 'l') { rescueLetter = ch; rescueUntil = Clock.Now.AddSeconds(1.5); }
        }

        /// <summary>True when this key, right now, would move to the next or previous slide (so its auto-repeat is ignored).
        /// Typing and erasing in the search box or the slide-number box, and Up/Down in the song list, still repeat.</summary>
        bool IsSlideStepKey(Key key)
        {
            if (key == Key.PageDown || key == Key.PageUp) return true;
            if (mode == Mode.Show)
                return key == Key.Space || key == Key.Right || key == Key.Left || key == Key.Down || key == Key.Up || (key == Key.Back && gotoDigits.Length == 0);
            return search.Text.Length == 0 && (key == Key.Space || key == Key.Right || key == Key.Left);
        }

        void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = testMods ?? Keyboard.Modifiers;
            if (ExtraKey(key, mods, e.IsRepeat)) { e.Handled = true; return; }
            if (mods == ModifierKeys.Control && key == Key.P)
            {
                if (!e.IsRepeat && overlayKind != "preview") PreviewSong(results.SelectedItem as SongEntry);
                e.Handled = true;
                return;
            }
            if (overlayKind == "preview" && PreviewCommand(key, mods, e.IsRepeat)) { e.Handled = true; return; }
            bool isLetter = key >= Key.A && key <= Key.Z;
            bool modifierOnly = key == Key.LeftShift || key == Key.RightShift || key == Key.CapsLock || key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt;
            if (pendingLetter != 0 && (!isLetter || (mods & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) && !modifierOnly) CommitPendingLetter(); // it was B/W alone
            if (!isLetter && !modifierOnly) rescueLetter = (char)0;
            if (e.IsRepeat && (key == Key.B || key == Key.W || key == Key.F || (key == Key.L && LogoKey) || key == Key.OemPeriod || key == Key.OemComma || key == Key.Decimal)) { e.Handled = true; return; } // a held key toggles once
            if (e.IsRepeat && (key==Key.Tab || IsSlideStepKey(key))) { e.Handled = true; return; } // a held key (a book on the space bar, a long press on the clicker) moves one slide, not a dozen

            if (OverlayKeyDown(key, mods, e)) return; // F1, and Esc while Keys and mouse / About is up (Help.cs)
            if (todayDragging && key == Key.Escape) { TodayDragCancel(); e.Handled = true; return; } // dragging a Today button: put it back

            // Works in every mode: presentation clickers send Page Up / Page Down, and "." to blank.
            if (key == Key.PageDown) { Step(+1); e.Handled = true; return; }
            if (key == Key.PageUp) { Step(-1); e.Handled = true; return; }
            if ((key == Key.F && mods == ModifierKeys.Control) || key == Key.F3) { EnterFind(null); e.Handled = true; return; }
            if (key == Key.F5)
            {
                if (!outputEnabled) { SetStatus("Output off. Use Start output when ready."); e.Handled=true; return; }
                if (settings.Projector=="window" && BlockRoute()) { e.Handled=true; return; }
                // F5 only refreshes an already active output.
                if (settings.Projector == "window" && !string.IsNullOrEmpty(lastRealProjector) && Screens().Length > 1) settings.Projector = lastRealProjector ?? "";
                ApplyProjector(true); e.Handled = true; return;
            }
            // Ctrl+O / Ctrl+S: open or save a Today list (Windows' usual keys for Open and Save)
            if (mods == ModifierKeys.Control && (key == Key.O || key == Key.S))
            {
                if (!e.IsRepeat) { if (key == Key.O) OpenTodayFile(); else SaveTodayFile(); }
                e.Handled = true; return;
            }
            // today's list: Ctrl+Enter adds the song, Ctrl+Right / Ctrl+Left open the next / previous one
            if (mods == ModifierKeys.Control && key == Key.Enter)
            {
                if (e.IsRepeat) { e.Handled = true; return; }
                if (mode == Mode.Find && (!Library.IsBlankQuery(search.Text) || (userMovedSelection && results.SelectedItem != null)))
                {
                    // the highlighted song, exactly the one plain Enter would open
                    var pick = results.SelectedItem as SongEntry;
                    if (pick != null) { if (AddToday(pick)) search.Text = ""; }
                    else ShowError("No song to add. Type its number or name first.");
                }
                else if (mode == Mode.Show && gotoDigits.Length > 0)
                {
                    // a number typed while a song is showing: that song goes on the list, the screen stays put
                    var byNumber = FindByNumber(gotoDigits);
                    if (byNumber != null) { ClearGoto(); AddToday(byNumber); }
                    else ShowError("No song " + gotoDigits + " to add.");
                }
                // nothing typed: the song that is open. Not straight after another add, though: Ctrl+Enter pressed
                // twice by accident must not put the open song on the list as well.
                else if (songEntry != null && !TooSoon(lastAdd)) AddToday(songEntry);
                e.Handled = true; return;
            }
            if (mods == ModifierKeys.Control && (key == Key.Right || key == Key.Left) && (mode == Mode.Show || search.Text.Length == 0))
            {
                if (!e.IsRepeat) StepToday(key == Key.Right ? +1 : -1); // a held key moves one song, not five
                e.Handled = true; return;
            }
            if ((mods & (ModifierKeys.Alt | ModifierKeys.Control | ModifierKeys.Windows)) != 0) return; // leave Alt+F4 etc. alone
            // clicker "blank" keys: . and numpad . = black, "," = white (in Find mode only while the box is empty)
            if ((key == Key.OemPeriod || key == Key.Decimal || key == Key.OemComma) && (mode == Mode.Show || search.Text.Length == 0))
            {
                ClearGoto(); ToggleCover(key == Key.OemComma ? Brushes.White : Brushes.Black); e.Handled = true; return;
            }

            // Safety exit if the projector somehow covers this screen.
            if (key == Key.Escape && gotoDigits.Length == 0 && search.Text.Length == 0 && ProjectorCoversMe())
            {
                settings.Projector = "window"; ApplyProjector(true); e.Handled = true; return;
            }

            if (mode == Mode.Find)
            {
                bool empty = search.Text.Length == 0;
                switch (key)
                {
                    case Key.Enter:
                        // One letter is never a search someone means to open: it is a key hit by mistake ("n" beside the
                        // space bar), and the Enter after it was meant as "next slide". While a song is showing it must
                        // not put some other song on the screen. (Down then Enter still opens the picked song.)
                        if (song != null && !userMovedSelection && search.Text.Trim().Length == 1 && char.IsLetter(search.Text.Trim()[0]))
                        {
                            ShowError("\"" + search.Text.Trim() + "\" is only one letter: nothing was opened. Keep typing the song's name, or press Esc to go back to the slides.");
                            e.Handled = true; break;
                        }
                        if (!Library.IsBlankQuery(search.Text) || (userMovedSelection && results.SelectedItem != null)) LoadSelected();
                        else if (song != null) EnterShow();
                        e.Handled = true; break;
                    case Key.Down: MoveSelection(+1); e.Handled = true; break;
                    case Key.Up: MoveSelection(-1); e.Handled = true; break;
                    case Key.Right: case Key.Left:
                        // Empty search box: a clicker's arrows still move the slides.
                        if (empty && song != null) { Step(key == Key.Right ? +1 : -1); e.Handled = true; }
                        break;
                    case Key.Space:
                        // Empty search box: Space is still "next slide" (and never leaves an invisible space behind).
                        if (empty) { if (song != null) Step(+1); e.Handled = true; }
                        break;
                    case Key.Escape:
                        if (search.Text.Length > 0) search.Text = "";
                        else if (song != null) EnterShow();
                        e.Handled = true; break;
                    case Key.Tab:
                        if (song!=null && Pref.NumberFirst && Regex.IsMatch(search.Text,@"^[0-9]+$")) JumpByVerse(search.Text);
                        else if (song != null) EnterShow();
                        e.Handled = true; break;
                }
                return;
            }

            // Show mode. Shift+letter is never a command: it starts a name search ("Way Maker").
            if (mods == ModifierKeys.Shift && isLetter) return;
            switch (key)
            {
                case Key.Enter:
                    if (e.IsRepeat) { e.Handled = true; break; } // Enter held down a moment too long must not run through the slides
                    if (gotoDigits.Length > 0)
                    {
                        ResolveGoto();
                        if (gotoSlide > 0)
                        {
                            if (cover != null) { cover = null; UpdateCover(); }
                            GoTo(gotoSlide);
                        }
                        else if (gotoSong != null) { var s = gotoSong; ClearGoto(); LoadSong(s); }
                        else gotoStale = true; // leave "No slide N" up; the next digit starts over
                    }
                    else if (slideCommand) ClearGoto();
                    else if (!TooSoon(lastLoad)) Step(+1); // the Enter that opened the song, pressed twice, stays on the title
                    e.Handled = true; break;
                case Key.Back:
                    if (gotoDigits.Length > 0) { gotoStale = false; gotoDigits = gotoDigits.Substring(0, gotoDigits.Length - 1); ShowGoto(); }
                    else if (slideCommand) ClearGoto();
                    else Step(-1);
                    e.Handled = true; break;
                case Key.Escape:
                    ClearGoto();
                    e.Handled = true; break;
                case Key.Space:
                    if (gotoDigits.Length > 0)
                    {
                        ResolveGoto();
                        // a slide in this song: go there; otherwise "10000 Reasons" was the start of a title
                        if (gotoSlide > 0) { int n = gotoSlide; ClearGoto(); if (cover != null) { cover = null; UpdateCover(); } GoTo(n); }
                        else { string typed = gotoDigits + " "; ClearGoto(); EnterFind(typed); }
                    }
                    else Step(+1);
                    e.Handled = true; break;
                case Key.Right: case Key.Down:
                    Step(+1); e.Handled = true; break;
                case Key.Left: case Key.Up:
                    Step(-1); e.Handled = true; break;
                case Key.Home:
                    ClearGoto(); GoTo(NextVisible(0, 1)); e.Handled = true; break;
                case Key.End:
                    ClearGoto();
                    if (song != null) { int last = NextVisible(song.Slides.Count + 1, -1); if (last > 0) GoTo(last,order==null ? -1 : order.Count-1); }
                    e.Handled = true; break;
                case Key.B: case Key.W: case Key.F:
                    // after digits ("12b") it is part of a name: let it be typed
                    if (gotoDigits.Length > 0) break;
                    // B, W and F straight after one another are commands, never a name (no title starts "bf", "bw", "wf"...):
                    // "B then F" = black the screen, then find the next song.
                    if (pendingLetter != 0)
                    {
                        CommitPendingLetter();
                        if (mode != Mode.Show) break; // the first one was F: we are searching now, this letter is typed
                    }
                    rescueLetter = (char)0;
                    StartPendingLetter(key == Key.B ? 'b' : key == Key.W ? 'w' : 'f'); e.Handled = true; break;
                case Key.L:
                    // L = the logo, like B and W, but only when there is a logo: without one it is a plain letter ("Lord I Lift")
                    if (!LogoKey || gotoDigits.Length > 0) break;
                    // straight after B, W or F it is part of a name ("Bless", "Wonderful", "Flood"): typed
                    if (pendingLetter != 0) break;
                    rescueLetter = (char)0;
                    StartPendingLetter('l'); e.Handled = true; break;
                case Key.Tab: case Key.OemQuestion: case Key.Divide:
                    if (key == Key.OemQuestion && mods == ModifierKeys.Shift && gotoDigits.Length == 0) break; // "?": Keys and mouse (OverlayTextInput)
                    if (key==Key.Tab && gotoDigits.Length>0) { JumpByVerse(gotoDigits); e.Handled=true; break; }
                    // Slash carries a pending number into Find.
                    { string typed = gotoDigits; EnterFind(typed.Length > 0 ? typed : null); }
                    e.Handled = true; break;
            }
        }

        void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (IsControlPanel || overlayKind == "preview") { e.Handled = true; return; }
            if (OverlayTextInput(e)) return; // "?" = Keys and mouse; other typing closes it (Help.cs)
            if (mode != Mode.Show || string.IsNullOrEmpty(e.Text)) return;
            char ch = e.Text[0];
            if (ch >= '0' && ch <= '9') { if (Pref.NumberFirst && !slideCommand) EnterFind(ch.ToString()); else TypeGotoDigit(ch.ToString()); e.Handled = true; }
            else if (char.IsLetter(ch))
            {
                // a letter right after B/W: the B/W was the start of a song name, not "blank the screen"
                string start = pendingLetter != 0 ? pendingLetter.ToString() : "";
                // Only when some song really starts that way ("be", "wh"): "B, then amazing" is "black, then find Amazing".
                if (start.Length == 0 && rescueLetter != 0 && Clock.Now < rescueUntil && Library.Find(library, rescueLetter + e.Text).Count > 0)
                {
                    // the B/W already changed the screen, but a name is being typed: put it back as it was
                    letterTimer.Stop(); pendingLetter = (char)0;
                    cover = rescueCover; UpdateCover();
                    start = rescueLetter.ToString();
                }
                rescueLetter = (char)0;
                letterTimer.Stop();
                pendingLetter = (char)0;
                start = gotoDigits + start; // "12b" is song 12b
                ClearGoto();
                EnterFind(start + e.Text);
                e.Handled = true;
            }
        }

        void MoveSelection(int d)
        {
            int n = results.Items.Count;
            if (n == 0) return;
            int i = results.SelectedIndex < 0 ? (d > 0 ? 0 : n - 1) : Math.Max(0, Math.Min(n - 1, results.SelectedIndex + d));
            results.SelectedIndex = i;
            results.ScrollIntoView(results.SelectedItem);
            userMovedSelection = true;
        }

        // ============================================================ test hooks
        ModifierKeys? testMods;

        void TestClick(string what)
        {
            if (what == "theme") { appearance.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); return; }
            if (what == "openPreview") { previewOpen.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); return; }
            if (what == "logo") { logoBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); return; }
            if (what == "black") { blackBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); return; }
            if (what == "about") { ShowAbout(); return; } // as if About Phos was picked in the Projector menu
            if (what == "4:3" || what == "16:9") { SetAspect(what); return; }
            if (what == "clear") // the "Clear list" link at the end of Today's row
            {
                var link = todayClearLink; // (TodayList.cs)
                if (link != null) link.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                return;
            }
            UIElement target = what == "search" ? searchBorder : what == "live" ? livePreview : what == "next" ? nextPreview
                : what == "list" ? (UIElement)results : what == "thumbs" ? (UIElement)thumbScroll : what == "status" ? (UIElement)statusBar : null;
            if (target == null) throw new ArgumentException("unknown click target " + what);
            foreach (var ev in new[] { Mouse.PreviewMouseDownEvent, Mouse.MouseDownEvent, Mouse.PreviewMouseUpEvent, Mouse.MouseUpEvent })
                target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = ev });
        }

        public void TestKeys(string keys)
        {
            // Simulates typing for the automated test: "245{Enter}3{Enter}{Right}{F}"
            foreach (Match m in Regex.Matches(keys, @"\{([\w+:]+)\}|(.)"))
            {
                if (m.Groups[1].Success)
                {
                    string name = m.Groups[1].Value;
                    if (TestOperatorStep(name)) continue;
                    if (TestTodayStep(name)) continue; // {ListOpen:x} {TodayDrag:0:2} ... (TodayList.cs)
                    if (name.StartsWith("Click:")) { TestClick(name.Substring(6)); continue; }
                    if (name == "TestLogo" || name == "NoLogo") { TestUseLogo(name == "TestLogo"); continue; } // whatever the songs folder holds
                    testMods = name.StartsWith("Ctrl+") ? ModifierKeys.Control : name.StartsWith("Shift+") ? ModifierKeys.Shift : (ModifierKeys?)null;
                    if(name.StartsWith("Ctrl+Shift+")) {testMods=ModifierKeys.Control|ModifierKeys.Shift;name=name.Substring(11);}
                    else if (name.StartsWith("Ctrl+")) name = name.Substring(5);
                    else if (name.StartsWith("Shift+")) name = name.Substring(6);
                    var k = (Key)Enum.Parse(typeof(Key), name);
                    var src = PresentationSource.FromVisual(this);
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, k) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    OnPreviewKeyDown(this, args);
                    testMods = null;
                    if (!args.Handled && k == Key.Back && mode == Mode.Find && search.Text.Length > 0) search.Text = search.Text.Substring(0, search.Text.Length - 1);
                }
                else
                {
                    string t = m.Groups[2].Value;
                    // a real keyboard sends the key press first, then the typed character
                    Key k = Key.None;
                    if (char.IsLetter(t[0])) k = (Key)Enum.Parse(typeof(Key), t.ToUpperInvariant());
                    else if (char.IsDigit(t[0])) k = (Key)Enum.Parse(typeof(Key), "D" + t);
                    else if (t == " ") k = Key.Space;
                    else if (t == "?") { k = Key.OemQuestion; testMods = ModifierKeys.Shift; } // Shift and / on a US keyboard
                    if (k != Key.None)
                    {
                        var kd = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), 0, k) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                        OnPreviewKeyDown(this, kd);
                        testMods = null;
                        if (kd.Handled) continue;
                    }
                    var tc = new TextComposition(InputManager.Current, this, t);
                    var args = new TextCompositionEventArgs(Keyboard.PrimaryDevice, tc) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
                    OnPreviewTextInput(this, args);
                    if (!args.Handled && mode == Mode.Find) { search.Text += t; search.CaretIndex = search.Text.Length; }
                }
            }
            Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
        }

        public void TestPause() { if (pendingLetter != 0) CommitPendingLetter(); }

        public string TestState()
        {
            var fe = Keyboard.FocusedElement ?? focusSent;
            return "mode=" + mode + " song=" + (songEntry != null ? songEntry.Number : "-") + " live=" + live + " search='" + search.Text + "' goto='" + gotoDigits + "' cover=" + (cover == null ? "none" : cover == Brushes.Black ? "black" : cover == LogoCover ? "logo" : "white")
                + " focus=" + (fe == search ? "search" : fe == thumbScroll ? "slides" : fe == null ? "none" : fe.GetType().Name)
                + (today.Count > 0 ? " today=" + string.Join(",", today.Select((p, i) => { var e = TodayEntry(i); return e == null ? "?" : e.Number; })) + "@" + todayPos : "") + OverlayState();
        }

        // ---- two-screen self-test (made-up screens far off the real desktop)
        public void TestStart(string projector, ScreenInfo startOn, bool active=true)
        {
            outputEnabled=active && !Settings.Practice;
            settings.Projector = projector;
            WindowState = WindowState.Normal;
            Native.Place(this, startOn.WorkingArea, false);
            StartProjector();
            Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
        }

        public void TestStartRemembered(string projector, string sig, ScreenInfo startOn) { settings.ProjectorSig = sig; TestStart(projector, startOn); }
        public static string TestSig(ScreenInfo s) { return SigOf(s); }
        public string TestLiveInfo() { return liveInfo.Text; }
        public void TestToggleOutput() { ToggleOutput(); }
        public void TestCloseDisplay() { if (display != null) display.Close(); Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle); }
        public void TestKnockDisplay(System.Drawing.Rectangle r) { if (display != null) Native.Place(display, r, true); }
        public void TestChoose(string projector) { settings.Projector = projector; ApplyProjector(true); Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle); }
        public void TestDisplaysChanged() { ApplyProjector(false); Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle); }
        public void TestMoveTo(ScreenInfo s) { Native.Place(this, s.WorkingArea, false); }
        public string TestOperatorScreen() { return MyScreen().DeviceName; }
        public string TestDisplayMonitor() { return display == null ? "none" : display.Monitor ?? "window"; }
        public System.Drawing.Rectangle TestDisplayRect() { return display == null ? System.Drawing.Rectangle.Empty : Native.RectOf(display); }
        public int TestDisplayExStyle() { return display == null ? 0 : Native.ExStyleOf(display); }
        public bool TestDisplayHasSlide() { return display != null && display.HasSlide; }
        public bool TestDisplayCovered() { return display != null && display.Covered; }
        public string TestDisplayState() { return display == null ? "none" : display.TestState(); }
        /// <summary>What the projector should be showing right now, in the projector's own words.</summary>
        public string TestExpectedDisplay() { return "slide=" + (song != null && live > 0 ? SlideId(live) : "-") + " cover=" + (cover == null ? "none" : cover == Brushes.Black ? "black" : cover == LogoCover ? "logo" : "white"); }
        public static void TestSetTier(int? tier) { testTier = tier; }
        public bool TestFadeOn { get { return FadeOn; } }
        public bool TestDisplayFade { get { return display != null && display.Fade; } }
        public int TestFadesStarted { get { return display == null ? 0 : display.FadesStarted; } }
        public void TestSetFade(bool on) { SetFade(on); }
        public bool TestHasLogo { get { return logo != null; } }
        public bool TestLogoButtonShown { get { return logoBtn.Visibility == Visibility.Visible; } }
        public string TestLogoBack { get { return logoBack.ToString(); } }
        public Settings TestSettings { get { return settings; } }
        /// <summary>{TestLogo}: a plain logo as if logo.png were in the songs folder; {NoLogo}: as if there were none.</summary>
        void TestUseLogo(bool on)
        {
            if (cover == LogoCover) { cover = null; }
            if (on)
            {
                var rtb = new RenderTargetBitmap(64, 48, 96, 96, PixelFormats.Pbgra32);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen()) dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1C, 0x2A, 0x3A)), null, new Rect(0, 0, 64, 48));
                rtb.Render(dv); rtb.Freeze();
                logo = rtb; logoBack = Brushes.Black; logoFile = "(test)"; logoStamp = "(test)";
            }
            else { logo = null; logoFile = null; logoStamp = null; }
            logoBtn.Visibility = logo != null ? Visibility.Visible : Visibility.Collapsed;
            UpdateCover();
        }

        public void TestRereadLogo() { ReadLogo(settings.SongsFolder, true); Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle); }
        public void TestSetAspect(string a) { SetAspect(a); Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle); }
        /// <summary>Saves a picture of what the projector window shows (for looking at, in the tests).</summary>
        public void TestSaveDisplay(string png, int w, int h)
        {
            if (display == null) return;
            var el = (FrameworkElement)display.Content; // (laid out in screen units: w and h are only used before it has a size)
            Tools.SaveElement(el, el.ActualWidth > 0 ? (int)el.ActualWidth : w, el.ActualHeight > 0 ? (int)el.ActualHeight : h, png);
        }
        public string TestProjectorLabel()
        {
            var sp = projectorBtn.Content as StackPanel;
            return sp == null ? "" : string.Join("", sp.Children.OfType<TextBlock>().Where(x => x.FontFamily != IconFont).Select(x => x.Text));
        }
    }

    // ---------------------------------------------------------------- test helpers

    static class Tools
    {
        public static int RenderSlides(string pptx, string outDir, string aspect)
        {
            Directory.CreateDirectory(outDir);
            var p = new Presentation(pptx);
            if (aspect == "4:3") p.TargetAspect = 4.0 / 3.0; else if (aspect == "16:9") p.TargetAspect = 16.0 / 9.0;
            Console.WriteLine(Path.GetFileName(pptx) + ": " + p.Slides.Count + " slides, " + p.Width + "x" + p.Height + " pt");
            foreach (var sec in p.Sections) Console.WriteLine("  section " + sec.Name + " -> " + string.Join(",", sec.Slides));
            foreach (var s in p.Slides)
            try
            {
                var el = p.BuildSlide(s.Number);
                double scale = 1280 / p.FrameWidth;
                var vb = new Viewbox { Child = el, Width = 1280, Height = Math.Round(p.FrameHeight * scale) };
                SavePng(vb, (int)vb.Width, (int)vb.Height, Path.Combine(outDir, Path.GetFileNameWithoutExtension(pptx) + "-" + s.Number + ".png"), null);
            }
            catch (Exception ex) { Console.WriteLine("  slide " + s.Number + " FAILED: " + ex); return 1; }
            return 0;
        }

        public static int NotesTest()
        {
            var cases = new[]
            {
                "Verse 1 - 2\nChorus - 3\nVerse 2 - 4\nBridge - 5",
                "V1: 2\nC: 3\nV2: 4\nC: 3\nTag: 5",
                "Pre-Chorus - 3\nChorus = 4, 7\nEnding slide 8",
                "V1 - 2, C - 3, V2 - 4",
                "V1: 2 | C: 3 | B: 5",
                "2 - Verse 1\n3 - Chorus\nSlide 4: Verse 2",
                "Chorus 3\nBridge 5\nVerse 1 2",
                "Verse 1",
                "Key: G\nTempo: 72\nCCLI # 12345\nVerse 1 - 2",
                "Tag - 7-8\nVerse 3: slides 4 and 5",
                "Verse 1 – 2\nChorus — 3",
                "Verse 1-2\nChorus-3",
                "Verse 1 - 1000000000000\nChorus - 3",
                "Verse 1 - ２\nChorus - 3",
                "a" + string.Concat(Enumerable.Repeat(" - 1", 6000)),
                "Chorus" + new string(' ', 2000) + "- 1 z\nVerse 1 - 2",
            };
            foreach (var c in cases)
            {
                var notes = new List<string> { c };
                for (int i = 0; i < 9; i++) notes.Add("");
                var secs = Presentation.ParseSections(notes);
                var shown = c.Replace("\n", " / "); if (shown.Length > 48) shown = shown.Substring(0, 45) + "...";
                var sw = System.Diagnostics.Stopwatch.StartNew();
                secs = Presentation.ParseSections(notes);
                shown = "[" + sw.ElapsedMilliseconds + "ms] " + shown;
                Console.WriteLine(shown.PadRight(48) + " => " + string.Join("; ", secs.Select(s => s.Name + "=" + string.Join(",", s.Slides))));
            }
            return 0;
        }

        /// <summary>Checks which screen the songs go to, with made-up screens placed far off the real desktop.</summary>
        public static int ScreensTest(string folder)
        {
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown; // several windows are opened and closed in turn
            int fails = 0, n = 0;
            Action<string, bool, string> check = (name, ok, detail) => { n++; if (!ok) fails++; Console.WriteLine((ok ? "ok    " : "FAIL  ") + name + (ok ? "" : "   -> " + detail)); };
            const int X = 9000, Y = 9000;
            Func<string, int, int, int, int, bool, ScreenInfo> scr = (name, x, y, w, h, primary) => new ScreenInfo
            {
                DeviceName = name, Primary = primary,
                Bounds = new System.Drawing.Rectangle(X + x, Y + y, w, h), WorkingArea = new System.Drawing.Rectangle(X + x, Y + y, w, h - 48)
            };
            var laptop = scr("LAPTOP", 0, 0, 1920, 1080, true);
            var proj43 = scr("PROJ", 1920, 0, 1024, 768, false);
            var projLeft = scr("PROJ", -1280, 100, 1280, 720, false);
            var tv = scr("TV", 0, -1080, 1920, 1080, false); // (no bigger than the real desktop: Windows caps window size at that)
            const int NOACTIVATE = 0x08000000, TOPMOST = 0x8;

            Func<OperatorWindow> open = () =>
            {
                var w = new OperatorWindow { TestMode = true, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000 };
                Native.Disable(w); // never takes the keyboard from the person using this PC
                w.Show();
                w.UseFolder(folder);
                return w;
            };
            Action<OperatorWindow, string, ScreenInfo, string> full = (w, name, s, op) =>
            {
                check(name + ": songs go to " + s.DeviceName, w.TestDisplayMonitor() == s.DeviceName, "display is on " + w.TestDisplayMonitor());
                check(name + ": fills that screen exactly", w.TestDisplayRect() == s.Bounds, w.TestDisplayRect() + " vs " + s.Bounds);
                check(name + ": operator stays on " + op, w.TestOperatorScreen() == op, "operator on " + w.TestOperatorScreen());
                check(name + ": projector window on top and never takes the keyboard", (w.TestDisplayExStyle() & (NOACTIVATE | TOPMOST)) == (NOACTIVATE | TOPMOST), "ex style " + w.TestDisplayExStyle().ToString("X"));
            };
            Action<OperatorWindow, string, ScreenInfo> preview = (w, name, s) =>
            {
                var r = w.TestDisplayRect();
                check(name + ": small preview window, not full screen", w.TestDisplayMonitor() == "window", "display is " + w.TestDisplayMonitor());
                check(name + ": preview sits on the operator screen", s.Bounds.Contains(r), r + " not inside " + s.Bounds);
            };

            // 1. laptop only
            ScreenInfo.Fake = new List<ScreenInfo> { laptop };
            var a = open(); a.TestStart("", laptop);
            preview(a, "one screen", laptop);
            check("one screen: button says Preview window", a.TestProjectorLabel() == "Preview window", a.TestProjectorLabel());
            a.TestKeys("229{Enter}3{Enter}");
            check("one screen: slide shown in preview", a.TestDisplayHasSlide(), "empty");
            // 2. projector plugged in during the service
            ScreenInfo.Fake = new List<ScreenInfo> { laptop, proj43 };
            a.TestDisplaysChanged();
            full(a, "projector plugged in", proj43, "LAPTOP");
            check("projector plugged in: the slide is still up", a.TestDisplayHasSlide() && a.TestState().Contains("live=3"), a.TestState());
            check("projector plugged in: button says Screen 2", a.TestProjectorLabel() == "Screen 2", a.TestProjectorLabel());
            string original = a.TestExpectedDisplay();
            a.TestKeys("{Click:theme}");
            check("dark mode keeps the original output", a.TestSettings.Dark && a.TestDisplayState().StartsWith(original + " "), a.TestDisplayState());
            a.TestKeys("{Click:theme}");
            check("light mode keeps the original output", !a.TestSettings.Dark && a.TestDisplayState().StartsWith(original + " "), a.TestDisplayState());
            a.TestKeys("{F}245{Ctrl+P}{Next}{Right}{Enter}");
            check("private preview: clicker, arrow and Enter leave the projector on the original song",
                a.TestState().Contains("private=3") && a.TestDisplayState().StartsWith(original + " "), a.TestState() + " " + a.TestDisplayState());
            a.TestKeys("{Escape}{Escape}{Escape}");
            check("private preview: Esc returns to live controls on the original slide",
                a.TestState().Contains("mode=Show") && a.TestState().Contains("live=3") && a.TestDisplayState().StartsWith(original + " "), a.TestState());
            // 3. black screen survives a resolution change
            a.TestKeys("b"); a.TestPause();
            a.TestKeys("{Click:theme}");
            check("changing theme keeps the blackout", a.TestDisplayCovered() && a.TestSettings.Dark, a.TestDisplayState());
            a.TestKeys("{Click:theme}");
            var projHd = scr("PROJ", 1920, 0, 1280, 720, false);
            ScreenInfo.Fake = new List<ScreenInfo> { laptop, projHd };
            a.TestDisplaysChanged();
            full(a, "projector changes resolution", projHd, "LAPTOP");
            check("projector changes resolution: still black", a.TestDisplayCovered(), "cover lost");
            a.TestKeys("b"); a.TestPause();
            // 4. cable pulled, then back
            ScreenInfo.Fake = new List<ScreenInfo> { laptop };
            a.TestDisplaysChanged();
            preview(a, "cable pulled", laptop);
            check("cable pulled: song and slide kept", a.TestState().Contains("song=229 live=3"), a.TestState());
            a.TestKeys("{Right}");
            ScreenInfo.Fake = new List<ScreenInfo> { laptop, proj43 };
            a.TestDisplaysChanged();
            full(a, "cable back", proj43, "LAPTOP");
            check("cable back: shows the slide we moved to", a.TestDisplayHasSlide() && a.TestState().Contains("live=4"), a.TestState());
            a.Close();

            // 5. program started with the mouse (and so the window) on the projector
            ScreenInfo.Fake = new List<ScreenInfo> { laptop, proj43 };
            var b = open(); b.TestStart("", proj43);
            full(b, "started on the projector screen", proj43, "LAPTOP");
            // 6. picking a screen by hand, including the one the operator is on
            b.TestChoose("PROJ");
            full(b, "picked the projector by hand", proj43, "LAPTOP");
            b.TestChoose("LAPTOP");
            full(b, "picked the operator's own screen", laptop, "PROJ");
            b.TestChoose("");
            check("back to automatic: songs leave the operator's screen", b.TestDisplayMonitor() != b.TestOperatorScreen() && b.TestDisplayMonitor() != "window", b.TestDisplayMonitor() + " / " + b.TestOperatorScreen());
            b.TestChoose("window");
            preview(b, "preview window chosen with two screens", ScreenInfo.Fake.First(s => s.DeviceName == b.TestOperatorScreen()));
            b.Close();

            // 7. remembered screen is not connected today
            ScreenInfo.Fake = new List<ScreenInfo> { laptop };
            var c = open(); c.TestStart("PROJ", laptop);
            preview(c, "remembered projector missing", laptop);
            ScreenInfo.Fake = new List<ScreenInfo> { laptop, proj43 };
            c.TestDisplaysChanged();
            full(c, "remembered projector appears", proj43, "LAPTOP");
            c.Close();

            // 8. projector to the LEFT of the laptop (negative side), wide
            ScreenInfo.Fake = new List<ScreenInfo> { laptop, projLeft };
            var d = open(); d.TestStart("", laptop);
            full(d, "projector on the left", projLeft, "LAPTOP");
            d.Close();

            // 9. three screens: laptop, projector, and a TV above
            ScreenInfo.Fake = new List<ScreenInfo> { laptop, proj43, tv };
            var e3 = open(); e3.TestStart("", laptop);
            full(e3, "three screens, automatic", proj43, "LAPTOP");
            e3.TestChoose("TV");
            full(e3, "three screens, TV picked", tv, "LAPTOP");
            ScreenInfo.Fake = new List<ScreenInfo> { laptop, proj43 };
            e3.TestDisplaysChanged();
            full(e3, "TV unplugged: falls back to the projector", proj43, "LAPTOP");
            e3.Close();

            // 10. the projector is Windows' main screen and the laptop is second
            var projMain = scr("PROJ", 0, 0, 1024, 768, true);
            var laptop2 = scr("LAPTOP", 1024, 0, 1920, 1080, false);
            ScreenInfo.Fake = new List<ScreenInfo> { projMain, laptop2 };
            var g = open(); g.TestStart("", laptop2);
            check("projector is the main screen: songs do not land on the operator", g.TestDisplayMonitor() != g.TestOperatorScreen() && g.TestDisplayMonitor() != "window", g.TestDisplayMonitor() + " / " + g.TestOperatorScreen());
            check("projector is the main screen: display fills its screen", ScreenInfo.Fake.Any(s => s.DeviceName == g.TestDisplayMonitor() && s.Bounds == g.TestDisplayRect()), g.TestDisplayRect().ToString());
            g.Close();

            // 11. Windows renumbered the screens: the remembered name now belongs to the laptop
            var d1 = scr("DISPLAY2", 0, 0, 1920, 1080, true);
            var d2 = scr("DISPLAY3", 1920, 0, 1024, 768, false);
            ScreenInfo.Fake = new List<ScreenInfo> { d1, d2 };
            var hw = open(); hw.TestStartRemembered("DISPLAY2", "1024x768|second", d1);
            full(hw, "remembered name now belongs to the laptop", d2, "DISPLAY2");
            hw.Close();
            ScreenInfo.Fake = new List<ScreenInfo> { laptop, proj43, tv };
            hw = open(); hw.TestStartRemembered("TV", OperatorWindow.TestSig(tv), laptop);
            full(hw, "remembered TV still looks the same: kept", tv, "LAPTOP");
            hw.Close();
            hw = open(); hw.TestStartRemembered("TV", "", laptop);
            full(hw, "remembered TV from an older settings file: kept", tv, "LAPTOP");
            hw.Close();

            // 12. the small window closed with its X: says so, F5 brings it back
            ScreenInfo.Fake = new List<ScreenInfo> { laptop };
            var k = open(); k.TestStart("", laptop);
            k.TestKeys("101{Enter}{Right}");
            k.TestCloseDisplay();
            check("small window closed: no destination selected", k.TestProjectorLabel() == "Displays", k.TestProjectorLabel());
            check("small window closed: Live says it is not being shown", k.TestLiveInfo().StartsWith("Not being shown"), k.TestLiveInfo());
            k.TestKeys("{Right}");
            check("small window closed: still says so after the next slide", k.TestLiveInfo().StartsWith("Not being shown"), k.TestLiveInfo());
            k.TestKeys("{F5}");
            check("F5 cannot restart a stopped output", k.TestDisplayMonitor()=="none", k.TestDisplayMonitor());
            k.TestChoose("window"); k.TestToggleOutput();
            preview(k, "explicit restart", laptop);
            check("explicit restart: the slide is back", k.TestDisplayHasSlide() && k.TestLiveInfo().Contains("slide 3"), k.TestLiveInfo());
            k.Close();

            // 13. operator window dragged onto the projector's screen: Esc gets out, F5 puts the songs back
            ScreenInfo.Fake = new List<ScreenInfo> { laptop, proj43 };
            var m = open(); m.TestStart("PROJ", laptop);
            m.TestMoveTo(proj43);
            m.TestKeys("{Escape}");
            check("operator dragged onto the projector, Esc: small window", m.TestDisplayMonitor() == "window", m.TestDisplayMonitor());
            m.TestMoveTo(laptop);
            m.TestKeys("{F5}");
            full(m, "dragged back, F5", proj43, "LAPTOP");
            // 14. small window picked from the menu with a projector connected: F5 goes back to the projector
            m.TestChoose("window");
            m.TestKeys("{F5}");
            full(m, "small window picked, then F5", proj43, "LAPTOP");
            // 15. something moved the full-screen window: it puts itself back within a few seconds
            m.TestKnockDisplay(new System.Drawing.Rectangle(proj43.Bounds.X + 100, proj43.Bounds.Y + 50, 600, 400));
            var frame = new DispatcherFrame();
            var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            wait.Tick += (s2, e2) => { wait.Stop(); frame.Continue = false; };
            wait.Start();
            Dispatcher.PushFrame(frame);
            full(m, "full-screen window knocked out of place", proj43, "LAPTOP");
            m.Close();

            LogoAndFadeTests(folder, check, laptop, proj43);

            ScreenInfo.Fake = null;
            Console.WriteLine("screens: " + (n - fails) + "/" + n + " passed");
            return fails == 0 ? 0 : 1;
        }

        /// <summary>Waits until the projector has finished fading (at most 3 s: a busy PC starts an animation late).</summary>
        static void Settle(OperatorWindow w) { for (int i = 0; i < 60 && !w.TestDisplayState().EndsWith("settled"); i++) Wait(50); }

        static void Wait(int ms)
        {
            var frame = new DispatcherFrame();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms)) };
            t.Tick += (s, e) => { t.Stop(); frame.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(frame);
        }

        /// <summary>A plain test logo: white words on navy (the same look as tools\MakeLogo.ps1 makes for the sample songs).</summary>
        public static void MakeTestLogo(string png, int w, int h, string text)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1C, 0x2A, 0x3A)), null, new Rect(0, 0, w, h));
                var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), h / 8.0, Brushes.White, 1.0);
                dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(png)) enc.Save(fs);
        }

        public static void SaveElement(FrameworkElement el, int w, int h, string png) { SavePng(el, w, h, png, Brushes.Black); }

        static void LogoAndFadeTests(string folder, Action<string, bool, string> check, ScreenInfo laptop, ScreenInfo proj43)
        {
            Func<string, OperatorWindow> open = f =>
            {
                var w = new OperatorWindow { TestMode = true, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000 };
                Native.Disable(w);
                w.Show();
                w.UseFolder(f);
                w.TestStart("", laptop);
                return w;
            };
            ScreenInfo.Fake = new List<ScreenInfo> { laptop, proj43 };
            OperatorWindow.TestSetTier(2); // (the hidden test desktop may have no graphics card: test the fade as a normal PC has it)

            // two copies of the songs (top level): one without a logo, one with logo.png
            Func<string> copy = () =>
            {
                string d = Path.Combine(Path.GetTempPath(), "phos-" + Path.GetRandomFileName());
                Directory.CreateDirectory(d);
                foreach (var f in Directory.GetFiles(folder)) if (Library.IsSongFile(Path.GetFileName(f))) File.Copy(f, Path.Combine(d, Path.GetFileName(f)));
                return d;
            };
            string plain = copy(), dir = copy();

            // 16. no logo file: no Logo button, L is a plain letter as before
            var a = open(plain);
            check("no logo: no Logo button", !a.TestHasLogo && !a.TestLogoButtonShown, "logo found in " + plain);
            a.TestKeys("229{Enter}l");
            check("no logo: L in Show mode starts a search", a.TestState().Contains("mode=Find") && a.TestState().Contains("search='l'") && a.TestState().Contains("cover=none"), a.TestState());
            a.TestKeys("{Escape}{Escape}"); a.TestKeys("{Click:logo}");
            check("no logo: the (hidden) Logo button does nothing", a.TestState().Contains("cover=none") && !a.TestDisplayCovered(), a.TestState());
            a.Close();

            string logoPng = Path.Combine(dir, "Logo.PNG"); // (any capitals)
            MakeTestLogo(logoPng, 1024, 768, "Sample Church");
            var b = open(dir);
            check("logo: found, Logo button shown", b.TestHasLogo && b.TestLogoButtonShown, "no logo");
            check("logo: screen around it is the logo's own edge colour", b.TestLogoBack == "#FF1C2A3A", b.TestLogoBack);
            b.TestKeys("229{Enter}l"); b.TestPause();
            check("logo: L in Show mode shows the logo", b.TestState().Contains("cover=logo") && b.TestDisplayState().Contains("cover=logo"), b.TestState() + " / " + b.TestDisplayState());
            b.TestKeys("l"); b.TestPause();
            check("logo: L again brings the slide back", b.TestState().Contains("cover=none") && b.TestDisplayState().Contains("cover=none"), b.TestState() + " / " + b.TestDisplayState());
            b.TestKeys("lift");
            check("logo: \"lift\" typed quickly is a search", b.TestState().Contains("search='lift'") && b.TestState().Contains("cover=none"), b.TestState());
            b.TestKeys("{Escape}{Escape}l"); b.TestPause(); b.TestKeys("ift");
            check("logo: L, pause, \"ift\": the logo goes away again and it is a search", b.TestState().Contains("search='lift'") && b.TestState().Contains("cover=none") && !b.TestDisplayCovered(), b.TestState());
            b.TestKeys("{Escape}{Escape}bl");
            check("logo: \"bl\" (Blessed) is a search, not black then logo", b.TestState().Contains("search='bl'") && b.TestState().Contains("cover=none"), b.TestState());
            b.TestKeys("{Escape}{Escape}f"); b.TestPause(); b.TestKeys("l");
            check("logo: L in Find mode is typed", b.TestState().Contains("mode=Find") && b.TestState().Contains("search='l'") && b.TestState().Contains("cover=none"), b.TestState());
            b.TestKeys("{Escape}{Escape}l"); b.TestPause(); b.TestKeys("b"); b.TestPause();
            check("logo: B over the logo turns the screen black", b.TestState().Contains("cover=black") && b.TestDisplayState().Contains("cover=black"), b.TestState() + " / " + b.TestDisplayState());
            b.TestKeys("l"); b.TestPause();
            check("logo: L over black shows the logo", b.TestState().Contains("cover=logo") && b.TestDisplayState().Contains("cover=logo"), b.TestState());
            b.TestKeys("101{Enter}");
            check("logo: stays up when the next song is opened", b.TestState().Contains("song=101") && b.TestState().Contains("cover=logo") && b.TestDisplayCovered(), b.TestState());
            b.TestKeys("{Right}");
            check("logo: the next slide key brings the slide back (like B)", b.TestState().Contains("cover=none") && b.TestState().Contains("live=1") && !b.TestDisplayCovered(), b.TestState());
            b.TestKeys("{Click:logo}{Click:logo}");
            check("logo: double-click on the Logo button still shows the logo", b.TestState().Contains("cover=logo"), b.TestState());
            b.TestKeys("{OemPeriod}"); b.TestKeys("{OemPeriod}");
            check("logo: clicker blank key over the logo, twice: the slide", b.TestState().Contains("cover=none"), b.TestState());
            b.TestKeys("{Escape}");
            check("logo: Esc does not change the screen", b.TestState().Contains("cover=none") && b.TestState().Contains("mode=Show"), b.TestState());
            // logo file changed / taken away while the program runs
            b.TestKeys("l"); b.TestPause();
            File.Delete(logoPng);
            b.TestRereadLogo();
            check("logo: file taken away while showing: it stays up", b.TestState().Contains("cover=logo") && b.TestDisplayCovered(), b.TestState());
            b.TestKeys("l"); b.TestPause();
            check("logo: then L: slide back, Logo button gone", b.TestState().Contains("cover=none") && !b.TestLogoButtonShown && !b.TestHasLogo, b.TestState());
            b.TestKeys("l");
            check("logo: with it gone, L is a plain letter again", b.TestState().Contains("search='l'"), b.TestState());
            b.TestKeys("{Escape}{Escape}");
            File.WriteAllText(Path.Combine(dir, "logo.jpg"), "not a picture");
            b.TestRereadLogo();
            check("logo: a broken picture is not shown", !b.TestHasLogo && !b.TestLogoButtonShown, "logo shown");
            File.Delete(Path.Combine(dir, "logo.jpg"));
            MakeTestLogo(Path.Combine(dir, "logo.png"), 1920, 1080, "Welcome");
            b.TestRereadLogo();
            check("logo: a new logo.png is picked up", b.TestHasLogo && b.TestLogoButtonShown, "not picked up");

            // 17. fade: on by default, off on a PC without graphics acceleration
            check("fade: on by default", b.TestFadeOn && b.TestDisplayFade, "fade off");
            b.TestKeys("229{Enter}");
            int fades = b.TestFadesStarted;
            b.TestKeys("{Right}");
            check("fade: the new slide is up at once, fading in", b.TestDisplayState().StartsWith(b.TestExpectedDisplay() + " ") && (b.TestDisplayState().Contains("fading") || b.TestFadesStarted == fades + 1), b.TestDisplayState() + " fades=" + (b.TestFadesStarted - fades));
            Settle(b);
            check("fade: settles on it", b.TestDisplayState().StartsWith(b.TestExpectedDisplay() + " ") && b.TestDisplayState().EndsWith("settled"), b.TestDisplayState());
            var keys = new[] { "{Right}", "{Right}", "{Left}", "b", "{Right}", "{End}", "l", "{Home}", "{Right}", "{OemPeriod}", "{Right}", "{Right}", "3{Enter}", "{Left}", "l", "w", "{Right}", "101{Enter}", "{Right}", "{Right}" };
            foreach (int gap in new[] { 0, 10, 50 })
            {
                b.TestKeys("229{Enter}"); Wait(300);
                for (int i = 0; i < keys.Length; i++) { b.TestKeys(keys[i]); if (gap > 0) Wait(gap); }
                b.TestPause();
                string want = b.TestExpectedDisplay(), now = b.TestDisplayState();
                check("fade: 20 keys " + gap + " ms apart: projector is on the operator's slide at once", now.StartsWith(want + " "), want + " vs " + now);
                Settle(b);
                now = b.TestDisplayState();
                check("fade: 20 keys " + gap + " ms apart: settled on it", now.StartsWith(want + " ") && now.EndsWith("settled") && now.Contains("layers=1"), want + " vs " + now);
            }
            // a burst that ends covered, and one that ends on the logo
            foreach (var end in new[] { "b", "l" })
            {
                for (int i = 0; i < 20; i++) b.TestKeys(i % 2 == 0 ? "{Right}" : "{Left}");
                b.TestKeys(end); b.TestPause();
                Settle(b);
                string want = b.TestExpectedDisplay(), now = b.TestDisplayState();
                check("fade: burst ending with " + end.ToUpperInvariant() + ": covered, settled", now.StartsWith(want + " ") && now.EndsWith("settled") && !want.Contains("cover=none"), want + " vs " + now);
                b.TestKeys(end); b.TestPause();
            }
            Settle(b);
            b.TestSetFade(false);
            check("fade: turned off in the menu", !b.TestFadeOn && !b.TestDisplayFade && b.TestSettings.Fade == "off", b.TestSettings.Fade);
            b.TestKeys("{Right}");
            check("fade off: new slide fully up at once", b.TestDisplayState().StartsWith(b.TestExpectedDisplay() + " ") && b.TestDisplayState().EndsWith("settled"), b.TestDisplayState());
            b.TestSetFade(true);
            b.Close();
            OperatorWindow.TestSetTier(0);
            var c = open(dir);
            check("fade: off by itself without graphics acceleration", !c.TestFadeOn && !c.TestDisplayFade, "fade on");
            c.TestKeys("229{Enter}{Right}");
            check("no acceleration: slide fully up at once", c.TestDisplayState().EndsWith("settled"), c.TestDisplayState());
            c.Close();
            OperatorWindow.TestSetTier(null);

            // Never overwrite the operator's settings, even if a test is interrupted.
            string sp = Path.Combine(dir, "Phos.settings.txt");
            Settings.TestSettingsPath = sp;
            Settings.NoSave = false;
            try
            {
                var st = new Settings { SongsFolder = folder, Aspect = "16:9", Fade = "off" };
                st.Save();
                check("settings: fade off is remembered", Settings.Load().Fade == "off", Settings.Load().Fade);
                st.Dark = true;
                st.Fade = "on"; st.Save();
                check("dark mode survives restart", Settings.Load().Dark, Settings.Where);
                check("settings: fade on is remembered", Settings.Load().Fade == "on", Settings.Load().Fade);
                File.WriteAllLines(sp, new[] { "SongsFolder=" + folder, "Fade=maybe" });
                check("settings: an odd value means the default (on)", Settings.Load().Fade == "", Settings.Load().Fade);
                File.WriteAllLines(sp, new[] { "SongsFolder=" + folder, "Aspect=4:3" });
                check("settings without a theme open in light mode", !Settings.Load().Dark, Settings.Where);
                check("settings: an older settings file (no Fade line): default", Settings.Load().Fade == "", Settings.Load().Fade);
            }
            finally
            {
                Settings.NoSave = true;
                Settings.TestSettingsPath = null;
            }

            try { Directory.Delete(dir, true); } catch { }
            try { Directory.Delete(plain, true); } catch { }
        }

        public static int Screenshot(Application app, string folder, string script, string outPng)
        {
            // The test window must never take the keyboard from whoever is using this PC: the first Focus() made
            // it the foreground window, so their typing landed in the hidden search box (and changed the results).
            // A disabled window cannot be activated; "focus=" in the state line then shows where focus was sent.
            var w = new OperatorWindow { TestMode = true, Left = -4000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
            Native.Disable(w);
            string sz = Environment.GetEnvironmentVariable("PHOS_SHOT_SIZE"); // screenshots at another window size: "1024x640"
            if (!string.IsNullOrEmpty(sz)) { w.Width = double.Parse(sz.Split('x')[0]); w.Height = double.Parse(sz.Split('x')[1]); }
            w.Show();
            w.UseFolder(folder == "--no-folder" ? "" : folder); // --no-folder: as on a new computer (Getting started)
            // script is keystrokes, e.g. "245{Enter}" or "101{Enter}4{Enter}"
            foreach (var step in script.Split(new[] { "||" }, StringSplitOptions.None))
            {
                w.TestKeys(step);
                w.TestPause(); // "||" between steps = the person pauses
                Console.WriteLine(step.PadRight(24) + " -> " + w.TestState() + (w.TestFirstRun() == "hidden" ? "" : " firstrun=" + w.TestFirstRun()));
            }
            w.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
            var content = (FrameworkElement)w.Content;
            SavePng(content, (int)content.ActualWidth, (int)content.ActualHeight, outPng, (Brush)w.Background);
            w.Close();
            return 0;
        }

        static void SavePng(FrameworkElement el, int w, int h, string path, Brush bg)
        {
            el.Measure(new Size(w, h));
            el.Arrange(new Rect(0, 0, w, h));
            el.UpdateLayout();
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            if (bg != null)
            {
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen()) dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
                rtb.Render(dv);
            }
            rtb.Render(el);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(path)) enc.Save(fs);
        }
    }
}
