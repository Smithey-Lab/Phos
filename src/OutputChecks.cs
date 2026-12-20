using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Windows.Threading;
namespace Phos
{
    public partial class OperatorWindow
    {
        // This fixture starts in the same private state as a new installation.
        void CheckOutputLifecycle(Action<bool,string> check,bool stress)
        {
            var screens=ScreenInfo.Fake;
            var laptop=screens[0];
            var target=screens[1];
            string token=Displays.Token(target);
            Action click=()=>outputSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var records=new List<SongUseRecord>();
            useTracker=new SongUseTracker(()=>DateTime.Now,r=>records.Add(r));

            check(!outputEnabled && display==null && settings.Projector=="" && settings.Destinations.Count==0,"Starts private without any target");
            click();
            check(display==null && !outputEnabled,"No default display on Start without selection");
            TestKeys("003{Ctrl+Enter}003{Enter}2");
            check(gotoText.Inlines.OfType<System.Windows.Documents.Run>().Any(x=>x.Text.Contains("Verse 2") && x.Text.Contains("slide 5")),"Hint names the verse and its actual slide");
            TestKeys("{Tab}");
            check(live==5 && mode==Mode.Show && gotoDigits=="" && display==null,"Number then Tab stays in slides");
            TestKeys("2{Enter}");
            check(live==2 && display==null,"Number then Enter chooses physical slide");
            TestKeys("99{Tab}");
            check(live==2 && mode==Mode.Show && gotoDigits=="","Missing verse leaves slide alone");
            TestKeys("{ProfileNumbers}3{Tab}");
            check(live==8 && mode==Mode.Show,"Verse jump also works with song numbers first");
            TestKeys("{Ctrl+G}2{Enter}");
            check(live==2,"Explicit slide in song-first profile");
            TestKeys("{ProfileVerses}{F6}");
            PressPanel("First and last");
            PressPanel("Apply selection");
            TestKeys("2{Tab}");
            check(live==5 && !omitted.Contains(6) && !omitted.Contains(7) && omitted.Contains(8),"Tab restores all skipped verse slides and its refrain");
            TestKeys("{F5}{Check}{Pattern}{Escape}");
            TestDisplaysChanged();
            check(!outputEnabled && !patternActive && display==null && records.Count==0 && todayMark[0]==0,"F5, diagnostics, and cable events leave preparation private and uncounted");
            check(NameOutput(null,"Room & Hall") && NameOutput(null,"Overflow") && NameOutput(null,"Stream"),"Create arbitrary names before assigning");
            check(!NameOutput(null,"room & hall") && !NameOutput(null," ") && !NameOutput(null,new string('x',41)),"Reject duplicate, blank, and overly long names");
            check(AssignOutput("Stream",target) && !AssignOutput("Overflow",target),"Conflicting display assignments are rejected");
            check(NameOutput("Stream","North room") && settings.Destinations["North room"]==token,"Rename keeps assigned screen");
            check(AssignOutput("North room",null) && AssignOutput("Overflow",target),"Unassign and reuse a screen");
            ManageOutputs();
            check(overlayKind=="outputs" && display==null,"Management is private");
            PressPanel("Select");
            check(display==null && !outputEnabled && settings.ProjectorSig==token,"Selecting an output does not start it");
            screens.Remove(target);
            TestDisplaysChanged();
            click();
            check(!outputEnabled && display==null,"Cannot start a missing destination");
            screens.Add(target);
            TestDisplaysChanged();
            check(!outputEnabled && display==null,"Attaching saved destination does not go live");
            var paths=new DisplaySafety.PathInfo[2];
            paths[1].Source.Low=1;
            check(!DisplaySafety.Cloned(paths,2),"Same source id on distinct adapters is extended");
            paths[1].Source.Low=0;
            check(DisplaySafety.Cloned(paths,2),"Two physical targets on one Windows source are mirrored");
            paths[1].Source.Id=1;
            check(!DisplaySafety.Cloned(paths,2),"Different desktop sources are extended");
            mirrored=true;
            click();
            check(!outputEnabled && display==null,"Mirroring warning cancels start by default");
            mirrored=false;
            TestKeys("{OemPeriod}");
            TestSetFade(true);
            click();
            check(OnAir && TestDisplayCovered() && TestDisplayState().EndsWith(" settled") && records.Count==0 && todayMark[0]==0,"Start under blackout has no partial reveal or usage");
            TestKeys("{OemPeriod}");
            check(OnAir && live==5 && records.Count==1 && todayMark[0]==1,"Unblank counts the prepared slide once");
            Pref.LockOutput=true;
            RouteTo(Displays.Token(laptop));
            UseLocalWindow();
            click();
            check(OnAir && settings.ProjectorSig==token && display.Monitor==target.DeviceName,"Live lock prevents switching or unconfirmed stop");
            TestKeys("{OemPeriod}");
            check(TestDisplayCovered(),"Live lock leaves blackout available");
            TestKeys("{OemPeriod}");
            Pref.LockOutput=false;
            TestKeys("{Ctrl+H}{Right}");
            click();
            check(held==null && display==null && !outputEnabled,"Stop clears hold and releases output");
            TestKeys("{F}101{Enter}{Right}{F5}");
            TestDisplaysChanged();
            check(records.Count==1 && !outputEnabled && display==null,"Preparing the next song while stopped is private");
            var checkpoint=RecoveryData();
            click();
            check(OnAir && TestDisplayState().StartsWith(TestExpectedDisplay()+" ") && records.Count==2,"Start displays the staged slide");
            TestKeys("{Ctrl+H}{F}245{Enter}{Right}");
            click();
            check(records.Count==2 && display==null,"Stopping Hold does not count the staged song");
            click();
            check(records.Count==3 && records.Last().Number=="245","Restart attributes usage to the staged song");
            TestCloseDisplay();
            TestDisplaysChanged();
            check(!outputEnabled && display==null,"Closing the display disarms reconnection");
            TestStart(settings.Projector,laptop,false);
            check(Recover(checkpoint,false) && !outputEnabled && display==null,"Restoring a checkpoint cannot start output");
            TestChoose("window");
            click();
            TestKeys("{F}229{Enter}{Right}");
            check(display!=null && !OnAir && records.Count==3,"Local preview excluded from reports");
            click();
            RouteTo(token);
            if(!stress) return;
            TestSetFade(false);
            int jumps=0;
            foreach(var entry in library.ToList())
            {
                LoadSong(entry);
                if(songEntry!=entry) throw new Exception("Failed private load: "+entry);
                foreach(var sec in Verses(song))
                {
                    string number=VerseNumber(sec).ToString();
                    if(NumberedVerse(number)!=sec) continue;
                    TestKeys("{Ctrl+G}"+number+"{Tab}");
                    if(live!=PartSlides(song,sec)[0] || mode!=Mode.Show || display!=null)
                        throw new Exception("Verse jump mismatch: "+entry+" "+number);
                    jumps++;
                }
            }
            check(jumps>100 && records.Count==3,jumps+" private verse jumps across "+library.Count+" decks, zero extra usage");
            int changes=0;
            for(int i=0;i<50;i++)
            {
                click();
                if(!OnAir || !TestDisplayState().StartsWith(TestExpectedDisplay()+" ")) throw new Exception("Start mismatch "+i);
                TestKeys("{Right}");
                screens.Remove(target);
                TestDisplaysChanged();
                if(OnAir || display==null) throw new Exception("Disconnect mismatch "+i);
                click();
                screens.Add(target);
                TestDisplaysChanged();
                TestKeys("{F5}{Left}");
                if(outputEnabled || display!=null) throw new Exception("Unintended reactivation "+i);
                changes++;
            }
            check(changes==50,"50 start, unplug, stop, reattach cycles");
        }
    }
}
