using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;

namespace Phos
{
    public partial class OperatorWindow
    {
        bool TestOperatorStep(string name)
        {
            if (!TestMode) return false;
            switch (name)
            {
                case "ProfileSimple": Pref.Simple = !Pref.Simple; ApplyOperator(); return true;
                case "ProfileNumbers": Pref.NumberFirst = true; ApplyOperator(); return true;
                case "ProfileVerses": Pref.SelectVerses = true; ApplyOperator(); return true;
                case "ProfileLarge": Pref.Size = 1; ApplyOperator(); return true;
                case "ProfileSmall": Pref.Size = -1; ApplyOperator(); return true;
                case "Info": SongInformation(songEntry); return true;
                case "Check": ShowDiagnostics(); return true;
                case "Pattern": StartPattern(); return true;
                case "ExampleProfile":
                    settings.Activate(Pref.Copy("Operator 2"));
                    Pref.SelectVerses = Pref.NumberFirst = Pref.Recovery = true;
                    ApplyOperator();
                    return true;
                default: return false;
            }
        }

        static IEnumerable<Button> PanelButtons(Panel root)
        {
            foreach (UIElement child in root.Children)
            {
                if (child is Button) yield return (Button)child;
                if (child is Panel) foreach (var b in PanelButtons((Panel)child)) yield return b;
            }
        }

        void PressPanel(string label)
        {
            var button = PanelButtons((Panel)overlayBody.Content).First(b => (string)b.Content == label);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        public static int OperatorTest(string folder, bool stress)
        {
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "phos-" + System.IO.Path.GetRandomFileName());
            Directory.CreateDirectory(dir);
            int count = 0;
            Action<bool,string> check = (pass, label) =>
            {
                if (!pass) throw new InvalidOperationException(label);
                count++;
                Console.WriteLine("ok    " + label);
            };
            try
            {
                Settings.TestSettingsPath = System.IO.Path.Combine(dir, "settings.txt");
                Settings.NoSave = false;
                File.WriteAllLines(Settings.TestSettingsPath,new[]{"Direct=","Sony="});
                check(Settings.Load().Destinations.Count==0,"Empty legacy slots do not create output names");
                File.WriteAllLines(Settings.TestSettingsPath,new[]{"Direct=device:previous","Sony="});
                check(Settings.Load().Destinations.Values.SequenceEqual(new[]{"device:previous"}),"Only assigned legacy screens migrate");
                var st = new Settings { SongsFolder = folder, Aspect = "16:9", Today = "shared" };
                st.Destinations["Main"]="device:projector";
                st.Destinations["Feed & capture"]="device:sony";
                st.Projector="DISPLAY3";
                st.ProjectorSig=st.Destinations["Feed & capture"];
                st.Catalog.Add(new XElement("Song",new XAttribute("file","Hymnal/245.pptx"),new XAttribute("map","Verse 1: 2\nVerse 2: 3")));
                var profile = st.Active.Copy("A & B");
                profile.PaneWidth=450;profile.Favorite="1,3,2,3";profile.Forward="F9";profile.OutputLeft=true;
                profile.Simple = profile.Dark = profile.Recovery = profile.NumberFirst = profile.Diagnostics = profile.SelectVerses = profile.PowerPoint = true;
                profile.Fade = "off"; profile.Size = -1;
                st.Activate(profile);
                st.Save();
                var saved = Settings.Load();
                check(saved.Profiles.Count == 2 && saved.Active.Serialize().ToString() == profile.Serialize().ToString(), "Named profile round trip");
                check(saved.DestinationData()==st.DestinationData() && saved.ProjectorSig==saved.Destinations["Feed & capture"] && XNode.DeepEquals(st.Catalog,saved.Catalog),"Destinations and multiline verse map survive restart");
                saved.Activate(saved.Profiles[1]);
                saved.Save();
                var switched = Settings.Load();
                check(!switched.Dark && !switched.Active.NumberFirst && switched.Today == "shared" && switched.Aspect == "16:9" && switched.SongsFolder == folder, "Shared setup and independent preferences");
                Settings.NoSave = true;
                Settings.TestSettingsPath = null;
                var bounds = new System.Drawing.Rectangle(-22000,0,1366,768);
                var screen = new ScreenInfo { DeviceName="LAPTOP", Primary=true, Bounds=bounds, WorkingArea=bounds };
                var other = new System.Drawing.Rectangle(-20000,0,1024,768);
                ScreenInfo.Fake = new List<ScreenInfo> { screen, new ScreenInfo { DeviceName="PROJECTOR", Bounds=other, WorkingArea=other } };
                Func<OperatorWindow> open = () =>
                {
                    var window = new OperatorWindow { TestMode=true, ShowInTaskbar=false, ShowActivated=false, Left=-22000 };
                    Native.Disable(window);
                    window.Show();
                    window.UseFolder(folder);
                    window.TestStart("",screen);
                    return window;
                };
                var stage=new OperatorWindow {TestMode=true,ShowInTaskbar=false,ShowActivated=false,Left=-22000};
                Native.Disable(stage);
                stage.Show();
                stage.UseFolder(folder);
                stage.TestStart("",screen,false);
                stage.CheckOutputLifecycle(check,stress);
                stage.Close();
                var rehearsal=open();
                rehearsal.RehearseChanges(check);
                rehearsal.Close();
                Settings.TestSettingsPath=System.IO.Path.Combine(dir,"practice.txt");
                Settings.Practice=true;
                try
                {
                    var practice=open();
                    practice.TestKeys("101{Ctrl+Enter}101{Enter}{Right}{F5}");
                    practice.TestToggleOutput();
                    check(practice.todayMark.Count==1 && practice.todayMark[0]==1 && !File.Exists(Settings.TestSettingsPath),"Practice tracks service progress only in memory");
                    check(practice.display==null && practice.live==2 && practice.useTracker==null,"Practice isolates projector and usage");
                    practice.Close();
                }
                finally { Settings.Practice=false; Settings.TestSettingsPath=null; }
                var w = open();
                w.TestKeys("{F4}");
                w.PressPanel("Software Updates");
                check(w.overlayKind=="updates" && !w.Managed,"Update panel opens offline without network activity");
                w.TestKeys("{Escape}");
                var oldMirror=w.mirrored;
                var oldEnabled=w.outputEnabled;
                w.mirrored=false;
                w.outputEnabled=true;
                check(!w.UpdateIdle,"Audience output blocks maintenance");
                w.outputEnabled=false;
                w.mirrored=true;
                check(!w.UpdateIdle,"Mirroring blocks maintenance");
                w.mirrored=false;
                w.serviceHold=true;
                check(!w.UpdateIdle,"Service mode blocks maintenance");
                w.serviceHold=false;
                w.guestSlate=true;
                check(!w.UpdateIdle,"Protected guest output blocks maintenance");
                w.guestSlate=false;
                w.mirrored=oldMirror;
                w.outputEnabled=oldEnabled;
                w.TestKeys("{Check}{Pattern}");
                check(w.patternActive && w.patternLayer != null && w.song == null, "Pattern on empty output");
                w.TestKeys("{Escape}");
                check(!w.patternActive && w.overlayKind == null, "Escape clears pattern");
                w.TestKeys("{ExampleProfile}{F4}");
                w.PressPanel("Simple");
                check(w.Pref.Simple && w.todayTool.Visibility == Visibility.Collapsed, "Simple view");
                w.PressPanel("Default");
                check(!w.Pref.Simple && !w.Pref.NumberFirst, "Profile switch from settings");
                w.PressPanel("Operator 2");
                w.TestKeys("{Escape}101{Enter}{Ctrl+G}3{Enter}");
                check(w.live == 3 && w.songEntry.Number == "101", "Explicit slide command");
                w.TestKeys("4{Enter}");
                check(w.songEntry.ShownNumber == "4" && w.live == 1, "Low number opens a song");
                w.TestKeys("{Ctrl+Back}");
                check(w.songEntry.Number == "101" && w.live == 3 && w.TestDisplayState().StartsWith(w.TestExpectedDisplay()+" "), "Previous song and exact slide restored");
                w.TestKeys("{Home}{F6}");
                w.PressPanel("Play  Verse 1");
                w.PressPanel("Apply selection");
                check(w.live == 1 && w.omitted.Contains(2), "Selecting verses leaves live slide untouched");
                w.TestKeys("{Right}");
                check(w.live == 3, "Advance skips unchecked verse");
                w.TestKeys("{Left}");
                check(w.live == 1, "Back skips unchecked verse");
                w.TestKeys("{Ctrl+G}2{Enter}");
                check(w.live == 2, "Explicit jump overrides skip");
                w.TestKeys("{Info}");
                check(w.overlayKind == "info", "Song information");
                w.TestKeys("{Escape}{Pattern}");
                check(!w.patternActive, "Pattern blocked during song");
                w.testRecoveryFile = System.IO.Path.Combine(dir,"recovery.xml");
                w.TestKeys("{OemPeriod}");
                var session = XElement.Load(w.RecoveryPath);
                w.testRecoveryFile = null;
                w.Close();
                var second = open();
                second.Pref.SelectVerses = true;
                check(second.Recover(session,false) && second.TestDisplayCovered() && second.live == 2 && second.omitted.Contains(2), "Interrupted blackout, song, slide and skips restored");
                second.testRecoveryFile = System.IO.Path.Combine(dir,"recovery.xml");
                second.Close();
                check(!File.Exists(second.RecoveryPath), "Clean exit clears checkpoint");
                var library = Enumerable.Range(1,5000).Select(i=>new SongEntry { Number=i.ToString(), Title="Hymn "+i, Search=Library.Normalize(i+" Hymn "+i) }).ToList();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (int i=0;i<100;i++)
                {
                    string q = (4950+i%50).ToString();
                    if (Library.Find(library,q).First().Number != q) throw new Exception("Wrong library match");
                }
                check(true, "100 numeric searches across 5000 synthetic entries in "+clock.ElapsedMilliseconds+" ms");
                if (stress)
                {
                    var t = open();
                    clock.Restart();
                    for (int i=0; i<500; i++)
                    {
                        var song = t.library[i%t.library.Count];
                        t.LoadSong(song);
                        t.TestKeys("{Right}{Right}{Left}");
                        if (t.songEntry != song || !t.TestDisplayState().StartsWith(t.TestExpectedDisplay()+" ")) throw new Exception("Output mismatch on "+song);
                        if (i%50==49) Console.WriteLine((i+1)+" opens   "+clock.ElapsedMilliseconds+" ms   "+(GC.GetTotalMemory(false)/1048576)+" MB managed");
                    }
                    t.Close();
                    check(true,"500 consecutive song opens and rapid slide changes");
                }
                Console.WriteLine("operator: " + count + " passed");
                return 0;
            }
            catch (Exception ex) { Console.WriteLine("FAIL "+ex); return 1; }
            finally
            {
                Settings.NoSave = true;
                Settings.TestSettingsPath = null;
                try { Directory.Delete(dir,true); } catch { }
            }
        }
    }
}
