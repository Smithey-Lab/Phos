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
    public partial class Settings
    {
        public readonly Dictionary<string,string> Destinations=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);

        public string DestinationData()
        {
            return new XElement("Outputs",Destinations.Select(x=>new XElement("Output",
                new XAttribute("name",x.Key),new XAttribute("screen",x.Value)))).ToString(SaveOptions.DisableFormatting);
        }

        public void ReadDestinations(string data)
        {
            try
            {
                foreach(var item in XElement.Parse(data).Elements("Output"))
                {
                    string name=((string)item.Attribute("name") ?? "").Trim();
                    string token=(string)item.Attribute("screen") ?? "";
                    if(name.Length>0 && name.Length<=40 && !name.Any(char.IsControl)) Destinations[name]=token;
                }
            }
            catch(Exception ex) { Log.Write(ex); }
        }
        public static bool Practice;
    }

    static class Displays
    {
        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
        struct Device
        {
            public int size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string model;
            public int flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string key;
        }
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern bool EnumDisplayDevices(string adapter, uint index, ref Device device, uint flags);
        public static ScreenInfo Describe(ScreenInfo screen)
        {
            var d = new Device { size=Marshal.SizeOf(typeof(Device)) };
            for(uint i=0; EnumDisplayDevices(screen.DeviceName,i,ref d,1); i++)
            {
                if ((d.flags & 1)==0) continue;
                screen.Identity=d.id;
                screen.Model=d.model;
                break;
            }
            return screen;
        }
        public static string Token(ScreenInfo s)
        {
            return string.IsNullOrEmpty(s.Identity) ? "port:"+s.DeviceName+"|"+s.Bounds.Width+"x"+s.Bounds.Height+"|"+s.Primary : "device:"+s.Identity;
        }
        public static ScreenInfo Resolve(IEnumerable<ScreenInfo> screens,string token)
        {
            var matches=screens.Where(s=>string.Equals(Token(s),token,StringComparison.OrdinalIgnoreCase)).ToArray();
            return matches.Length==1 ? matches[0] : null;
        }
    }

    public partial class OperatorWindow
    {
        string Destination(ScreenInfo sc)
        {
            if (sc==null) return "";
            string token=Displays.Token(sc);
            return settings.Destinations.FirstOrDefault(x=>string.Equals(x.Value,token,StringComparison.OrdinalIgnoreCase)).Key ?? "";
        }

        string DisplayName(ScreenInfo s,int n)
        {
            return "Screen "+n+(string.IsNullOrWhiteSpace(s.Model) ? "" : "   "+s.Model)+"   "+s.Bounds.Width+" × "+s.Bounds.Height+
                (s.DeviceName==MyScreen().DeviceName ? "   (operator)" : "");
        }

        bool NameOutput(string oldName,string newName)
        {
            if (newName==null) return false;
            newName=newName.Trim();
            if (newName.Length==0 || newName.Length>40 || newName.Any(char.IsControl) ||
                (settings.Destinations.ContainsKey(newName) && !string.Equals(oldName,newName,StringComparison.OrdinalIgnoreCase)))
            {
                ShowError("Choose a unique output name of 1 to 40 characters.");
                return false;
            }
            string id="";
            if (oldName!=null)
            {
                if (!settings.Destinations.TryGetValue(oldName,out id)) return false;
                settings.Destinations.Remove(oldName);
            }
            settings.Destinations.Add(newName,id);
            SaveOutputs();
            return true;
        }

        void SaveOutputs()
        {
            settings.Save();
            UpdateProjectorButton();
            if (overlayKind=="outputs") ManageOutputs();
        }

        bool AssignOutput(string name, ScreenInfo sc)
        {
            if(!settings.Destinations.ContainsKey(name)) return false;
            string token=sc==null ? "" : Displays.Token(sc);
            if(sc!=null && Displays.Resolve(Screens(),token)==null)
            { ShowError("Display changed. Identify the screens again."); return false; }
            if(sc!=null && Destination(sc)!="" && !string.Equals(Destination(sc),name,StringComparison.OrdinalIgnoreCase))
            { ShowError("Already assigned to "+Destination(sc)+". Unassign it first."); return false; }
            settings.Destinations[name]=token;
            SaveOutputs();
            return true;
        }

        void ManageOutputs()
        {
            var panel=new StackPanel { Margin=new Thickness(0,0,12,12) };
            var screens=Screens();
            panel.Children.Add(CopyLine("Give a display a name, then select it from the display menu. Editing a name or assignment leaves the current picture in place."));
            DisplayWarning(panel);
            var bar=new WrapPanel();
            bar.Children.Add(PlanAction("New output",()=>NameOutput(null,AskText("New output","Enter a name for this output.","",false))));
            if(!OutputLocked) bar.Children.Add(PlanAction("Identify screens",IdentifyScreens));
            bar.Children.Add(PlanAction("Refresh",ManageOutputs));
            panel.Children.Add(bar);
            if(OutputLocked) panel.Children.Add(CopyLine("Live output is locked. Unlock it in Displays to switch screens."));
            foreach(var entry in settings.Destinations.OrderBy(x=>x.Key))
            {
                string name=entry.Key;
                var device=Displays.Resolve(screens,entry.Value);
                GroupLabel(panel,name);
                panel.Children.Add(CopyLine(entry.Value=="" ? "Unassigned" : device==null ? "Unavailable" : DisplayName(device,Array.IndexOf(screens,device)+1)));
                var row=new WrapPanel();
                Button choose=null;
                choose=PlanAction("Assign screen",()=>{
                    var menu=new ContextMenu { PlacementTarget=choose };
                    var current=Screens();
                    for(int i=0;i<current.Length;i++)
                    {
                        var screen=current[i];
                        MenuAction(menu,DisplayName(screen,i+1),()=>AssignOutput(name,screen));
                    }
                    menu.IsOpen=true;
                });
                row.Children.Add(choose);
                if(device!=null && !OutputLocked) row.Children.Add(PlanAction(outputEnabled ? "Switch now" : "Select",()=>{ CloseOverlay(); RouteTo(entry.Value); }));
                if(entry.Value!="") row.Children.Add(PlanAction("Unassign",()=>AssignOutput(name,null)));
                row.Children.Add(PlanAction("Rename",()=>NameOutput(name,AskText("Rename output","Output name",name,false))));
                row.Children.Add(PlanAction("Remove",()=>{
                    if(MessageBox.Show(this,"Remove the output name “"+name+"”? The screen selection stays unchanged.","Phos",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                    { settings.Destinations.Remove(name); SaveOutputs(); }
                }));
                panel.Children.Add(row);
            }
            OpenPanel("outputs","Manage outputs",panel);
        }

        void RouteTo(string id)
        {
            if(Settings.Practice || BlockRoute()) return;
            var s=Displays.Resolve(Screens(),id);
            if (s==null) { ShowError("That output is unavailable. Identify screens and check the cable."); return; }
            settings.Projector=s.DeviceName;
            settings.ProjectorSig=id;
            settings.KeepProjector=lastRealProjector=s.DeviceName;
            settings.Save();
            ApplyProjector(true);
        }

        void AddDestinations(ContextMenu menu, ScreenInfo[] screens)
        {
            foreach(var entry in settings.Destinations.OrderBy(x=>x.Key))
            {
                var id=entry.Value;
                var dest=Displays.Resolve(screens,id);
                var select=new MenuItem {
                    Header=entry.Key.Replace("_","__")+(id=="" ? "   ·   unassigned" : dest==null ? "   ·   unavailable" : "   ·   "+DisplayName(dest,Array.IndexOf(screens,dest)+1)),
                    IsEnabled=!OutputLocked && dest!=null,IsChecked=dest!=null && settings.Projector!="window" && settings.ProjectorSig==id };
                select.Click+=(s,e)=>RouteTo(id);
                menu.Items.Add(select);
            }
            MenuAction(menu,"Manage outputs…",ManageOutputs);
            menu.Items.Add(MenuSeparator());
        }
    }
}
