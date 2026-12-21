using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Linq;

namespace Phos
{
    public partial class OperatorWindow
    {
        readonly Button updateBadge=new Button { Visibility=Visibility.Collapsed };
        string channel="Stable", updateStatus="", previous="", latest="", lastCheck="Never";
        bool autoCheck=true, prefetch, updating, staged, notesOpen, serviceHold, confirmingRestart;
        DateTime postpone;
        Update offer;
        string UpdatePrefs { get { return Path.Combine(Update.Data,"updates.xml"); } }
        bool Managed { get { return Update.Root!=null && Update.Key!=null && !Settings.NoSave && !TestMode; } }
        bool UpdateIdle { get { return !closed && !serviceHold && !outputEnabled && !GuestLayer && room==null &&
            !patternActive && mirrored==false && !Settings.Practice && !Settings.unreadable && !sessionEnding; } }

        void StartUpdates() {
            if(!Managed) return;
            try {
                var sequence=File.ReadAllLines(Path.Combine(Update.Root,"active.txt"));
                previous=sequence.FirstOrDefault()==VersionText ? sequence.Skip(1).FirstOrDefault() ?? "" : sequence[0];
                if(File.Exists(UpdatePrefs)) {
                    var p=XElement.Load(UpdatePrefs);
                    channel=(string)p.Attribute("channel");
                    Update.Require(Update.Channels.Contains(channel));
                    autoCheck=(bool)p.Attribute("auto");
                    prefetch=(bool)p.Attribute("download");
                    lastCheck=(string)p.Attribute("last");
                    postpone=(DateTime)p.Attribute("later");
                    latest=(string)p.Attribute("latest");
                }
            } catch { channel="Stable"; autoCheck=prefetch=false; updateStatus="Review update preferences before checking."; }
            Dispatcher.BeginInvoke(new Action(()=>{
                if(closed || Settings.unreadable) return;
                string id=Environment.GetEnvironmentVariable("PHOS_HEALTH");
                if(id!=null) {
                    try {
                        using(var ready=EventWaitHandle.OpenExisting("PhosReady-"+id)) ready.Set();
                        updateStatus="Phos "+VersionText+" opened successfully.";
                        if(UpdateIdle) SetStatus(updateStatus);
                    } catch { return; }
                }
                var timer=new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
                timer.Tick+=(s,e)=>{
                    if(closed) { timer.Stop(); return; }
                    updateBadge.Visibility=offer!=null && UpdateIdle && song==null && overlayKind==null &&
                        DateTime.UtcNow>=postpone ? Visibility.Visible : Visibility.Collapsed;
                };
                timer.Start();
                if(id==null && autoCheck && UpdateIdle) CheckUpdates(false);
            }),DispatcherPriority.ApplicationIdle);
        }
        void SaveUpdates() {
            if(!Managed) return;
            try {
                Update.Atomic(UpdatePrefs,new XElement("updates",new XAttribute("channel",channel),
                    new XAttribute("auto",autoCheck),new XAttribute("download",prefetch),new XAttribute("last",lastCheck),
                    new XAttribute("later",postpone),new XAttribute("latest",latest)).ToString());
            } catch { updateStatus="Could not save update preferences. Check folder permissions."; }
        }
        void CheckUpdates(bool install) {
            if(updating || confirmingRestart || !Managed) return;
            CheckTopology();
            if(!UpdateIdle) { ShowUpdates(); return; }
            updating=true;
            string selected=channel;
            bool download=install || prefetch;
            updateStatus=install?"Preparing update…":"Checking for updates…";
            if(overlayKind=="updates") ShowUpdates();
            ThreadPool.QueueUserWorkItem(_=>{
                Update found=null;
                bool ready=false;
                string message="Could not reach or verify the update service. You can keep using Phos.";
                try {
                    string cache=Directory.CreateDirectory(Path.Combine(Update.Root,"Cache")).FullName;
                    string manifest=Path.Combine(cache,selected+".xml");
                    string feed=manifest+".part";
                    bool local=selected=="Development";
                    string source=Path.Combine(Update.Root,"Development");
                    if(local) File.Copy(Path.Combine(source,"development.xml"),feed,true);
                    else Update.Fetch(Update.Feed(selected),feed,65536);
                    var item=Update.Read(feed,selected,VersionText);
                    Update.Atomic(manifest,File.ReadAllText(feed));
                    File.Delete(feed);
                    found=item;
                    message=item.VersionName==VersionText?"You’re up to date.":"An update is available.";
                    if(item.VersionName!=VersionText && download) {
                        message="Download or verification failed. Check disk space and try again.";
                        string file=Path.Combine(cache,item.Asset);
                        if(File.Exists(file)) {
                            try { item.Verify(file,null); ready=true; } catch { File.Delete(file); }
                        }
                        if(!ready) {
                            if(local) File.Copy(Path.Combine(source,item.Asset),file+".part",true);
                            else Update.Fetch(item.Url,file+".part",item.Length);
                            item.Verify(file+".part",null);
                            File.Move(file+".part",file);
                            ready=true;
                        }
                        message="Verified and ready to install.";
                    }
                } catch(Exception) { }
                Dispatcher.BeginInvoke(new Action(()=>{
                    if(closed) return;
                    updating=false; staged=ready; updateStatus=message;
                    offer=found!=null && found.VersionName!=VersionText ? found : null;
                    if(found!=null) {
                        latest=found.VersionName;
                        lastCheck=DateTime.Now.ToString("g");
                        SaveUpdates();
                    }
                    if(offer!=null) {
                        updateBadge.Content="Update available  "+offer.VersionName;
                        updateBadge.ToolTip=VersionText+" → "+offer.VersionName+"   "+offer.Date.ToShortDateString()+"\n"+offer.Notes.Split('\n')[0];
                    }
                    if(overlayKind=="updates") {
                        ShowUpdates();
                        if(install && ready && UpdateIdle && IsActive) ChangeVersion(selected);
                    }
                }));
            });
        }
        void ChangeVersion(string action) {
            if(confirmingRestart || closed) return;
            CheckTopology();
            if(!Managed || updating || !UpdateIdle) { ShowUpdates(); return; }
            if(Process.GetProcessesByName("PhosPresenter").Length!=0) {
                updateStatus="Close Presenter before restarting Phos."; ShowUpdates(); return;
            }
            if(action!="restore" && (action!=channel || offer==null || !staged)) return;
            confirmingRestart=true;
            try {
                if(MessageBox.Show(this,"Close Phos and open version "+(action=="restore"?previous:offer.VersionName)+" now?",
                    "Software Updates",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
            } finally { confirmingRestart=false; }
            CheckTopology();
            if(!UpdateIdle || overlayKind!="updates" || (action!="restore" && action!=channel) ||
                Process.GetProcessesByName("PhosPresenter").Length!=0) return;
            try {
                Process.Start(Path.Combine(Update.Root,"Phos.exe"),"--change "+Process.GetCurrentProcess().Id+" "+action);
                Close();
            } catch { updateStatus="Could not start the launcher."; ShowUpdates(); }
        }
        void ShowUpdates() {
            var p=new StackPanel { Margin=new Thickness(0,0,14,20) };
            GroupLabel(p,"Phos "+VersionText+"   ·   "+channel);
            p.Children.Add(CopyLine("Latest available  "+(String.IsNullOrEmpty(latest)?"Unknown":latest)+"     Last checked  "+lastCheck));
            if(!Managed) {
                p.Children.Add(CopyLine("Updates require a configured installation opened from Phos.exe in normal mode."));
            } else {
                p.Children.Add(CopyLine(updateStatus));
                if(!UpdateIdle) p.Children.Add(CopyLine("Updates paused. End output and Connect, turn off service mode and check that screens are extended."));
                var actions=new WrapPanel();
                actions.IsEnabled=!updating && UpdateIdle;
                actions.Children.Add(PlanAction("Check for Updates",()=>CheckUpdates(false)));
                if(offer==null && channel!="Development") actions.Children.Add(PlanAction("View Release Notes",()=>{
                    try { Process.Start("https://github.com/"+Update.Repo+"/releases"); } catch { ShowError("Could not open release notes."); }
                }));
                if(offer!=null) {
                    p.Children.Add(CopyLine(offer.Date.ToShortDateString()+"   "+(notesOpen?offer.Notes:offer.Notes.Split('\n')[0])));
                    actions.Children.Add(PlanAction("Update Now",()=>{ if(staged) ChangeVersion(channel); else CheckUpdates(true); }));
                    actions.Children.Add(PlanAction("Remind Me Later",()=>{ postpone=DateTime.UtcNow.AddDays(1); SaveUpdates(); CloseOverlay(); }));
                    actions.Children.Add(PlanAction(notesOpen?"Hide release notes":"What’s New",()=>{ notesOpen=!notesOpen; ShowUpdates(); }));
                }
                p.Children.Add(actions);
                GroupLabel(p,"Preferences for this installation");
                var prefs=new WrapPanel { IsEnabled=!updating };
                prefs.Children.Add(Choice("Automatic checks",autoCheck,()=>{ autoCheck=!autoCheck; SaveUpdates(); ShowUpdates(); }));
                prefs.Children.Add(Choice("Background downloads",prefetch,()=>{ prefetch=!prefetch; SaveUpdates(); ShowUpdates(); }));
                p.Children.Add(prefs);
                p.Children.Add(Choice("Pause updates for this session",serviceHold,()=>{ serviceHold=!serviceHold; ShowUpdates(); }));
                GroupLabel(p,"Release channel");
                var channels=new WrapPanel { IsEnabled=!updating };
                foreach(string c in Update.Channels) channels.Children.Add(Choice(c,channel==c,()=>{
                    if(c==channel) return;
                    channel=c; offer=null; latest=updateStatus=""; lastCheck="Never"; staged=false; postpone=DateTime.MinValue;
                    SaveUpdates(); ShowUpdates();
                }));
                p.Children.Add(channels);
                p.Children.Add(CopyLine("Use Stable for worship. Beta is for testers. Development reads signed files from the local Development folder."));
                GroupLabel(p,"Previous version   "+(previous==""?"None":previous));
                if(previous!="") {
                    var restore=PlanAction("Restore Previous Version",()=>ChangeVersion("restore"));
                    restore.IsEnabled=!updating && UpdateIdle; p.Children.Add(restore);
                }
            }
            p.Children.Add(PlanAction("Back to Settings",ShowSettings));
            OpenPanel("updates","Software Updates",p);
        }
    }
}
