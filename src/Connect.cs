using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Phos
{
    public partial class OperatorWindow
    {
        readonly Button connectTool=new Button();
        readonly DispatcherTimer roomTimer=new DispatcherTimer(DispatcherPriority.Background);
        ConnectRoom room;
        bool guestActive, guestSlate, guestPaused, guestMute=true;
        int guestVolume=75;
        Brush guestCover;
        BitmapSource sentFrame, previewFrame;
        string roomView="", guestNote="";
        Image roomPreview;
        TextBlock roomInfo;
        int sampledAt, previousCount, guestRate;
        bool GuestLayer { get { return guestActive || guestSlate; } }
        bool GuestReady { get { return room!=null && room.State=="Connected" && room.Frame!=null; } }
        void SetupConnect(StackPanel tools)
        {
            if(Settings.Safe || Settings.Practice) return;
            ToolAction(connectTool,new TextBlock {Text="Connect"},ShowConnect);
            connectTool.ToolTip="Phos Connect · Preview a visiting presenter";
            tools.Children.Add(connectTool);
            roomTimer.Interval=TimeSpan.FromMilliseconds(33);
            roomTimer.Tick+=(s,e)=>RoomTick();
        }
        void BeginRoom(RoomAdapter adapter,int port=48765)
        {
            if(Settings.Practice || Settings.Safe || guestActive) return;
            CloseRoom("");
            room=new ConnectRoom(adapter,port);
            guestMute=true;
            previousCount=guestRate=0;
            sampledAt=Environment.TickCount;
            room.Start();
            roomTimer.Start();
            RoomTick();
        }
        void CloseRoom(string reason)
        {
            roomTimer.Stop();
            if(guestActive) ProtectGuest();
            var old=room;
            room=null;
            if(old!=null) old.Dispose();
            previewFrame=null;
            if(roomPreview!=null) roomPreview.Source=null;
            guestNote=reason;
            SyncGuest();
            if(!closed && overlayKind=="connect") ShowConnect();
        }
        void ProtectGuest()
        {
            if(!guestActive) return;
            guestActive=guestPaused=false;
            guestSlate=true;
            sentFrame=null;
            guestCover=cover=Brushes.Black;
            if(display!=null) display.SetGuest(true,null);
            SyncGuest();
            UpdateCover();
            SetStatus("Presenter off screen. Output is black. Use Connect to return to a song.");
        }
        void ReleaseGuest()
        {
            if(!GuestLayer) return;
            guestActive=guestSlate=guestPaused=false;
            sentFrame=null;
            guestCover=null;
            SyncGuest();
        }
        void SyncGuest()
        {
            if(room!=null)
            {
                room.Status=!guestActive || !OnAir ? "PREVIEW" : cover!=null ? "BLACK" : guestPaused ? "HELD" : "LIVE";
                room.Sound.Set(room.Status=="LIVE" && !guestMute && GuestReady ? guestVolume : 0);
            }
            string label=guestSlate ? "Protected" : guestActive ? !OnAir ? "Guest local" : cover!=null ? "Covered" : guestPaused ? "Guest held" : "Guest live" :
                room==null ? "Connect" : room.State=="Request" ? "Request" : GuestReady ? "Guest ready" : "Connect";
            var text=connectTool.Content as TextBlock;
            if(text!=null) text.Text=label;
            connectTool.Foreground=guestActive ? Live : guestSlate || (room!=null && room.State=="Request") ? Warn : Fg;
        }
        void TakeGuest()
        {
            if(!GuestReady || Settings.Practice) return;
            if(held!=null) { ShowError("Release the held song before switching."); return; }
            if(!outputEnabled && settings.Projector=="") { ShowError("Select a display in Displays first."); return; }
            if(!outputEnabled && mirrored==true) { ShowError(MirrorWarning); return; }
            if(guestSlate) guestCover=cover=Brushes.Black;
            StopPattern();
            guestPaused=guestSlate=false;
            guestActive=true;
            guestCover=cover;
            sentFrame=room.Frame;
            if(!outputEnabled) ToggleOutput();
            if(display==null || !outputEnabled) { ReleaseGuest(); return; }
            if(!GuestReady) { ProtectGuest(); return; }
            display.SetGuest(true,sentFrame);
            SyncGuest();
            UpdateLiveInfo();
            UpdateStatus();
            if(overlayKind=="connect") ShowConnect();
        }
        void TakePreparedSong()
        {
            if(!GuestLayer || display==null || song==null || live<1) return;
            // Paint the selected song behind the opaque guest layer before removing it.
            display.Fade=false;
            try { display.ShowSlide(song.BuildSlide(live),SlideId(live)); display.SettleSlides(); }
            catch(Exception e) { Log.Write(e); ShowError("Could not show the song."); return; }
            finally { display.Fade=FadeOn; }
            ReleaseGuest();
            display.SetGuest(false,null);
            NoteSongOpened(songEntry,song);
            UpdateCover();
            UpdateLiveInfo();
            UpdateStatus();
            if(overlayKind=="connect") ShowConnect();
        }
        void HoldGuest()
        {
            if(!guestActive || !GuestReady) return;
            guestPaused=!guestPaused;
            SyncGuest();
            UpdateLiveInfo();
            if(overlayKind=="connect") ShowConnect();
        }
        string RoomView()
        {
            return (room==null ? "Off" : room.State+"|"+GuestReady+"|"+room.HasAudio+"|"+room.Sound.Failed)
                +"|"+guestActive+"|"+guestPaused+"|"+guestSlate+"|"+outputEnabled+"|"+(held!=null)+"|"+(song!=null)+"|"+(cover!=null);
        }
        void RoomTick()
        {
            var current=room;
            if(current==null || closed) return;
            current.Watch();
            if(current.State=="Ended") { CloseRoom(current.Reason); return; }
            BitmapSource frame=current.Frame;
            if(guestActive && !guestPaused && frame!=null && sentFrame!=frame && display!=null)
            {
                display.SetGuest(true,frame);
                sentFrame=frame;
            }
            string view=RoomView();
            if(view!=roomView)
            {
                SyncGuest();
                roomView=view;
                if(overlayKind=="connect") ShowConnect();
            }
            int elapsed=unchecked(Environment.TickCount-sampledAt);
            if(elapsed>=1000)
            {
                int count=current.Frames;
                guestRate=(int)Math.Round((count-previousCount)*1000.0/elapsed);
                sampledAt=Environment.TickCount; previousCount=count;
            }
            if(overlayKind!="connect" || roomInfo==null) return;
            if(roomPreview!=null && previewFrame!=frame) { roomPreview.Source=frame; previewFrame=frame; }
            string info=current.State=="Starting" ? "Starting a private session…" :
                current.State!="Connected" ? "Invitation expires in "+current.Remaining+" s" :
                frame==null ? "Approved · Waiting for the first frame…" :
                frame.PixelWidth+" × "+frame.PixelHeight+"    "+(guestRate==0 ? "Connected" : guestRate+" fps")+"    "+
                (current.Sound.Failed ? "Audio unavailable" : !current.HasAudio ? "Video only" :
                current.Status!="LIVE" || guestMute ? "Muted" : "Volume "+guestVolume+"%");
            if(roomInfo.Text!=info) roomInfo.Text=info;
        }
        void ShowConnect()
        {
            if(Settings.Practice || Settings.Safe) return;
            if(overlayKind=="connect") CloseOverlay();
            var panel=new StackPanel { Margin=new Thickness(0,0,12,12) };
            var session=room;
            var controls=new WrapPanel();
            roomPreview=null; previewFrame=null;
            roomInfo=CopyLine("");
            roomView=RoomView();
            if(guestSlate)
            {
                var notice=CopyLine("Output protected. Return to a song, then clear Black when ready.");
                notice.Foreground=Warn;
                panel.Children.Add(notice);
                if(song!=null) panel.Children.Add(PlanAction("Return to song",TakePreparedSong));
            }
            if(session==null)
            {
                if(guestNote!="") panel.Children.Add(CopyLine(guestNote));
                GroupLabel(panel,"Invite a presenter");
                var bundled=System.IO.Path.Combine(Update.Base,"PhosPresenter.exe");
                if(Update.Root!=null && System.IO.File.Exists(bundled)) {
                    var tools=new WrapPanel();
                    tools.Children.Add(PlanAction("Save Presenter to USB",()=>{
                        var save=new Microsoft.Win32.SaveFileDialog { FileName="PhosPresenter.exe",Filter="Presenter|*.exe" };
                        if(save.ShowDialog(this)==true) {
                            try { System.IO.File.Copy(bundled,save.FileName,false); SetStatus("Presenter saved."); }
                            catch { ShowError("Choose a writable folder and an unused file name."); }
                        }
                    }));
                    string link="https://github.com/"+Update.Repo+"/releases/latest/download/PhosPresenter.exe";
                    tools.Children.Add(PlanAction("Copy Stable download link",()=>{
                        try { Clipboard.SetText(link); SetStatus("Presenter link copied."); } catch { ShowError("Clipboard unavailable."); }
                    }));
                    panel.Children.Add(tools);
                }
                panel.Children.Add(CopyLine("Choose the private network both laptops are using. Open Phos Presenter on the guest laptop. Only approved video can reach your preview."));
                foreach(var adapter in RoomAdapter.Available())
                {
                    var choice=adapter;
                    if(choice.LocalTest)
                    {
                        GroupLabel(panel,"Rehearse on this laptop");
                        panel.Children.Add(CopyLine("This option accepts connections only from this computer. For two laptops, use a trusted private Windows network with Wi-Fi or Ethernet."));
                    }
                    panel.Children.Add(PlanAction(choice.Name+"     "+choice.Address,()=>BeginRoom(choice)));
                }
            }
            else if(session.State=="Starting") panel.Children.Add(roomInfo);
            else if(session.State=="Waiting" || session.State=="Request")
            {
                GroupLabel(panel,session.Adapter.Name+"     "+session.Adapter.Address+":"+session.Port);
                panel.Children.Add(CopyLine("Enter this code in Phos Presenter"));
                panel.Children.Add(new TextBlock {Text=session.Code.Insert(3,"   "),FontSize=38,FontWeight=FontWeights.SemiBold,Foreground=Fg});
                panel.Children.Add(roomInfo);
                GroupLabel(panel,"Verify on both laptops     "+session.Fingerprint);
                panel.Children.Add(CopyLine("Compare all 12 characters before the guest sends the request. Decline if the values differ."));
                if(session.State=="Waiting" && !session.Adapter.LocalTest) panel.Children.Add(CopyLine("If Find rooms is empty, type the address above in Presenter."));
                if(session.State=="Request")
                {
                    GroupLabel(panel,session.Guest+" wants to present");
                    controls.Children.Add(PlanAction("Approve preview",()=>session.Approve()));
                    controls.Children.Add(PlanAction("Decline",()=>CloseRoom("Request declined.")));
                }
                else
                {
                    controls.Children.Add(PlanAction("New code",()=>BeginRoom(session.Adapter,session.Port)));
                    controls.Children.Add(PlanAction("Stop accepting",()=>CloseRoom("Invitation closed.")));
                }
            }
            else
            {
                GroupLabel(panel,session.Guest+"   ·   "+(guestActive ? guestPaused ? "Held" : cover!=null ? "Covered" :
                    OnAir ? "Live" : "Local output" : "Private preview"));
                panel.Children.Add(roomInfo);
                var row=new WrapPanel();
                if(guestActive)
                {
                    if(song!=null) row.Children.Add(PlanAction("Return to song",TakePreparedSong));
                    row.Children.Add(PlanAction(guestPaused ? "Resume" : "Hold",HoldGuest));
                    row.Children.Add(PlanAction(cover==Brushes.Black ? "Clear black" : "Black",()=>ToggleCover(Brushes.Black)));
                }
                else if(GuestReady)
                {
                    var take=PlanAction(outputEnabled ? "Send live" : "Start with presenter",TakeGuest);
                    take.Background=Mark; take.Foreground=Brushes.White;
                    row.Children.Add(take);
                }
                row.Children.Add(PlanAction("Disconnect",()=>CloseRoom("Presenter disconnected.")));
                panel.Children.Add(row);
                if(guestActive && song==null) panel.Children.Add(CopyLine("Use Find to prepare a song. Open Connect again to return to it."));
                if(!outputEnabled) panel.Children.Add(CopyLine("Select a display before starting output. Approval alone keeps the presentation private."));
                if(cover!=null) panel.Children.Add(CopyLine("The screen cover stays in place until you clear it."));
                roomPreview=new Image { Stretch=Stretch.Uniform, Source=session.Frame };
                panel.Children.Add(new Border { Child=roomPreview, Background=Brushes.Black,
                    Height=Math.Max(140,Math.Min(380,ActualHeight-345)),Margin=new Thickness(0,4,0,12) });
                if(session.HasAudio && !session.Sound.Failed)
                {
                    controls.Children.Add(PlanAction(guestMute ? "Enable live audio" : "Mute",()=>{
                        guestMute=!guestMute; SyncGuest(); ShowConnect();
                    }));
                    var slider=new Slider { Minimum=0, Maximum=100, Value=guestVolume, Width=160, ToolTip="Presenter volume", Focusable=false };
                    slider.ValueChanged+=(s,e)=>{ guestVolume=(int)slider.Value; SyncGuest(); };
                    controls.Children.Add(slider);
                }
            }
            panel.Children.Add(controls);
            OpenPanel("connect","Phos Connect",panel);
            if(session!=null && session==room && session.State!="Ended")
            {
                if(session.State=="Connected") roomInfo.Text=GuestReady ? "Receiving video" : "Waiting for the first frame…";
                else if(session.State!="Starting") roomInfo.Text="Invitation expires in "+session.Remaining+" s";
            }
        }
    }
}