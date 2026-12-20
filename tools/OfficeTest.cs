using System;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows.Forms;


namespace Phos.Presenter
{
    // Only the two-color slideshow created by this test can be selected.
    internal static class OfficeTest
    {
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern int GetWindowText(IntPtr hwnd,System.Text.StringBuilder text,int max);
        delegate bool Callback(IntPtr handle,IntPtr parameter);
        [DllImport("user32.dll")]
        static extern bool EnumWindows(Callback cb,IntPtr param);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern int GetClassName(IntPtr hwnd,System.Text.StringBuilder text,int max);
        static void Pump(int ms)
        {
            var timer=Stopwatch.StartNew();
            while(timer.ElapsedMilliseconds<ms) { Application.DoEvents(); Thread.Sleep(10); }
        }
        [STAThread]
        static int Main(string[] args)
        {
            if(Array.Exists(Process.GetProcessesByName("POWERPNT"),p=>p.MainWindowHandle!=IntPtr.Zero)) { Console.WriteLine("PowerPoint is busy."); return 2; }
            dynamic app=null, deck=null, show=null;
            var feed=new Feed();
            var session=new Session(s=>{ if(s.StartsWith("Verify ")) verification=s; else Console.WriteLine(s); if(s=="LIVE") live=true; });
            try
            {
                app=Activator.CreateInstance(Type.GetTypeFromProgID("PowerPoint.Application"));
                Console.WriteLine("PowerPoint "+app.Version);
                if(app.Presentations.Count!=0) throw new InvalidOperationException("PowerPoint is busy.");
                deck=app.Presentations.Add(0);
                for(int i=1;i<=2;i++)
                {
                    dynamic slide=deck.Slides.Add(i,12);
                    slide.FollowMasterBackground=0;
                    slide.Background.Fill.Solid();
                    slide.Background.Fill.ForeColor.RGB=i==1 ? 0x2222CC : 0xCC2222;
                    dynamic label=slide.Shapes.AddTextbox(1,40,40,540,80);
                    label.TextFrame.TextRange.Text="Phos Connect  /  Test "+i;
                    label.TextFrame.TextRange.Font.Size=32;
                }
                deck.Saved=-1;
                var settings=deck.SlideShowSettings;
                settings.ShowType=2;
                settings.ShowPresenterView=0;
                show=settings.Run();

                Pump(650);
                string deckName=(string)deck.Name;
                IntPtr hwnd=IntPtr.Zero;
                EnumWindows((h,unused)=>{
                    int owner;
                    GetWindowThreadProcessId(h,out owner);
                    if(!IsWindowVisible(h) || Process.GetProcessById(owner).ProcessName!="POWERPNT") return true;
                    var t=new System.Text.StringBuilder(512);
                    GetWindowText(h,t,512);
                    bool match=t.ToString().IndexOf(deckName,StringComparison.OrdinalIgnoreCase)>=0;
                    GetClassName(h,t,512);
                    Console.WriteLine("PowerPoint class "+t+" / test title "+match);
                    if(match && (t.ToString()=="screenClass" || t.ToString()=="podiumClass" || t.ToString()=="PPTFrameClass")) hwnd=h;
                    return true;
                },IntPtr.Zero);
                var caption=new System.Text.StringBuilder(512);
                GetWindowText(hwnd,caption,512);
                if(hwnd==IntPtr.Zero || caption.ToString().IndexOf((string)deck.Name,StringComparison.OrdinalIgnoreCase)<0)
                    throw new Exception("Test slideshow could not be verified by title.");
                int pid;
                GetWindowThreadProcessId(hwnd,out pid);
                if(hwnd==IntPtr.Zero || pid==0 || Process.GetProcessById(pid).ProcessName!="POWERPNT" ||
                    app.Presentations.Count!=1 || app.SlideShowWindows.Count!=1)
                    throw new Exception("Could not isolate test slideshow.");
                Console.WriteLine("Verified test window: "+caption.ToString().Replace(" ","_"));
                var source=CaptureSource.FromSlideShow(hwnd);
                feed.Start(source);
                var endpoint=new IPEndPoint(IPAddress.Loopback,49714);
                var worker=Task.Run(()=>session.Run(endpoint,args[0],"PowerPoint test",feed,false));
                // This test is restricted to the local test port, with the
                // expected fingerprint passed directly by the test receiver.
                string fingerprint=args[1];
                for(int i=0;i<160 && !session.Confirmed;i++)
                {
                    if(verification=="Verify "+fingerprint) session.Confirmed=true;
                    Pump(50);
                }
                if(!session.Confirmed) throw new Exception("Fingerprint mismatch");
                for(int i=0;i<200 && !live;i++) Pump(50);
                if(!live) throw new Exception("No live confirmation");
                Pump(1300);
                show.View.Next();
                Console.WriteLine("Moved to slide "+show.View.CurrentShowPosition);
                Pump(2100);
                show.View.Exit();
                show=null;
                Pump(300);
                var after=new System.Text.StringBuilder(512);
                GetWindowText(hwnd,after,512);
                Console.WriteLine("After exit visible="+IsWindowVisible(hwnd)+" title changed="+(after.ToString()!=caption.ToString())+" shows="+app.SlideShowWindows.Count);
                for(int i=0;!worker.IsCompleted && i<100;i++) Pump(50);
                if(!worker.IsCompleted || !feed.Lost) throw new Exception("Show close not detected. Lost="+feed.Lost+" session ended="+worker.IsCompleted);
                Console.WriteLine("Source closed. "+worker.Result);
                return 0;
            }
            catch(Exception e){Console.WriteLine(e);return 1;}
            finally
            {
                session.Stop=true;
                feed.Stopped=true;
                try { if(show!=null) show.View.Exit(); } catch {}
                try { if(deck!=null) { deck.Saved=-1; deck.Close(); } } catch {}
                try { if(deck!=null && app.Presentations.Count==0) app.Quit(); } catch {}
            }
        }
        static volatile string verification;
        static volatile bool live;
    }
}
