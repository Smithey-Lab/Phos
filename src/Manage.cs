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
        public XElement Catalog=new XElement("Catalog");
        public XElement Portable()
        {
            return new XElement("Phos",new XAttribute("version",2),new XAttribute("aspect",Aspect),
                new XElement("OutputNames",Destinations.Keys.Select(name=>new XElement("Name",name))),
                XElement.Parse(ProfileData()),new XElement(Catalog));
        }
        public void Import(XElement doc)
        {
            int version=(int?)doc.Attribute("version")??0;
            if(doc.Name!="Phos" || (version!=1 && version!=2) || doc.Element("Profiles")==null || doc.Element("Catalog")==null)
                throw new InvalidDataException("Choose a Phos backup.");
            var temp=new Settings();
            var rows=doc.Element("Profiles").Elements("Operator").Select(OperatorProfile.Read).ToList();
            if(rows.Count==0 || rows.Any(p=>p==null) || rows.Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=rows.Count)
                throw new InvalidDataException("Invalid profiles.");
            temp.ReadProfiles(doc.Element("Profiles").ToString());
            var catalog=new XElement("Catalog");
            foreach(var x in doc.Element("Catalog").Elements("Song"))
            {
                var item=new XElement("Song");
                foreach(string key in new[]{"file","map","count","issue"})
                    if(x.Attribute(key)!=null) item.SetAttributeValue(key,(string)x.Attribute(key));
                if(item.Attribute("file")==null) throw new InvalidDataException("Missing song name.");
                catalog.Add(item);
            }
            if(version==2)
            {
                string aspect=(string)doc.Attribute("aspect");
                var names=doc.Element("OutputNames");
                if((aspect!="16:9" && aspect!="4:3") || names==null) throw new InvalidDataException("Invalid display settings.");
                var labels=names.Elements("Name").Select(x=>x.Value.Trim()).ToList();
                if(labels.Any(n=>n.Length==0 || n.Length>40 || n.Any(char.IsControl)) ||
                    labels.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=labels.Count)
                    throw new InvalidDataException("Invalid output names.");
                foreach(string label in labels) if(!Destinations.ContainsKey(label)) Destinations.Add(label,"");
                Aspect=aspect;
            }
            Profiles=temp.Profiles;
            Catalog=catalog;
        }
    }

    public partial class OperatorWindow
    {
        string book="";
        List<SongEntry> CurrentBook()
        {
            return book=="" ? library : library.Where(s=>s.Folder==book).ToList();
        }
        void ChooseBook(string folder)
        {
            book=folder; CloseOverlay(); EnterFind(""); Filter();
            findTool.Content=book=="" ? "Find" : "Find •";
            findTool.ToolTip=book=="" ? "All hymnals" : book;
            SetStatus(book=="" ? "Searching all hymnals" : "Searching "+book);
        }

        XElement Card(SongEntry entry,bool create)
        {
            var x=settings.Catalog.Elements("Song").FirstOrDefault(y=>string.Equals((string)y.Attribute("file"),entry.Tip,StringComparison.OrdinalIgnoreCase));
            if(x==null && create)
            {
                x=new XElement("Song",new XAttribute("file",entry.Tip));
                settings.Catalog.Add(x);
            }
            return x;
        }
        internal static List<Section> MapParts(string value,int count)
        {
            var list=new List<Section>();
            foreach(string line in value.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries))
            {
                if(line.Trim()=="") continue;
                var pair=line.Split(':');
                if(pair.Length!=2 || pair[0].Trim()=="") throw new FormatException();
                var part=new Section { Name=pair[0].Trim() };
                foreach(string range in pair[1].Split(','))
                {
                    var bounds=range.Split('-');
                    int a,b;
                    if(bounds.Length>2 || !int.TryParse(bounds[0],out a) || !int.TryParse(bounds.Last(),out b) || a<1 || b<a || b>count)
                        throw new FormatException();
                    part.Slides.AddRange(Enumerable.Range(a,b-a+1));
                }
                part.Slides=part.Slides.Distinct().OrderBy(n=>n).ToList();
                list.Add(part);
            }
            return list;
        }
        void ApplyMap(SongEntry entry, Presentation deck)
        {
            var item=Card(entry,false);
            if(item==null || item.Attribute("map")==null) return;
            if((string)item.Attribute("count")!=deck.Slides.Count.ToString()) { ShowError("Slide count changed. Check the verse map for "+entry); return; }
            try
            {
                deck.Sections=MapParts((string)item.Attribute("map"),deck.Slides.Count);
                foreach(var sl in deck.Slides) sl.Label=string.Join(" / ",deck.Sections.Where(s=>s.Slides.Contains(sl.Number)).Select(s=>s.Name));
            }
            catch { ShowError("Check the saved verse map in Song information."); }
        }
        void EditMap(SongEntry entry,Presentation deck)
        {
            string text=string.Join(Environment.NewLine,deck.Sections.Select(s=>s.Name+": "+string.Join(",",s.Slides)));
            string value=AskText("Verse map","One line per part, like Verse 1: 2-4 or Chorus: 5,9. Clear all to use PowerPoint notes. The song file stays unchanged.",text,true);
            if(value==null) return;
            try
            {
                MapParts(value,deck.Slides.Count);
                var card=Card(entry,true);
                card.SetAttributeValue("map",value=="" ? null : value);
                card.SetAttributeValue("count",deck.Slides.Count);
                settings.Save();
                if(deck==song)
                {
                    if(value=="") deck.RestoreNotes(); else ApplyMap(entry,deck);
                    BuildSections(); UpdateRoute();
                }
                SongInformation(entry);
            }
            catch(FormatException){ ShowError("Invalid map. Use a part name, colon and valid slide numbers on each line."); }
        }

        void ReportIssue(SongEntry entry)
        {
            var item=Card(entry,false);
            string value=AskText("Song correction","Describe the problem in "+entry+". Clear the text when fixed.",item==null ? "" : (string)item.Attribute("issue") ?? "",true);
            if(value==null) return;
            Card(entry,true).SetAttributeValue("issue",value=="" ? null : value);
            settings.Save();
            SetStatus(value=="" ? "Issue cleared." : "Saved in Manage under Song corrections.");
        }

        void Backup(bool import)
        {
            if(TestMode || Settings.NoSave) return;
            try
            {
                if(!import)
                {
                    var save=new Microsoft.Win32.SaveFileDialog { FileName="Phos-settings.xml",Filter="Phos backup|*.xml" };
                    if(save.ShowDialog(this)==true) settings.Portable().Save(save.FileName);
                    return;
                }
                if(song!=null || outputEnabled) { ShowError("Stop output and restore before choosing a song."); return; }
                var open=new Microsoft.Win32.OpenFileDialog { Filter="Phos backup|*.xml" };
                if(open.ShowDialog(this)!=true) return;
                if(new FileInfo(open.FileName).Length>8000000) throw new InvalidDataException();
                XElement doc;
                using(var reader=System.Xml.XmlReader.Create(open.FileName,new System.Xml.XmlReaderSettings { DtdProcessing=System.Xml.DtdProcessing.Prohibit, XmlResolver=null }))
                    doc=XElement.Load(reader);
                var test=new Settings(); test.Import(doc);
                string extra=(int)doc.Attribute("version")==2 ? " Restore "+test.Aspect+" and add missing output names without assigning screens." : "";
                if(MessageBox.Show(this,"Replace profiles, maps and corrections with "+test.Profiles.Count+" profiles and "+test.Catalog.Elements("Song").Count()+" song records?"+extra+" Keep the local song folder and screen assignments.","Restore",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                settings.Import(doc);settings.Save();UpdateAspect();ApplyOperator();ShowSettings();
            }
            catch(Exception ex){Log.Write(ex);ShowError("Could not transfer the backup. Check the file and folder.");}
        }

        void CalendarHistory()
        {
            var panel=new StackPanel();
            var calendar=new Calendar { HorizontalAlignment=HorizontalAlignment.Left };
            var entries=new StackPanel();
            List<SongUseRecord> history;
            try { history=SongUse.Read(SongUse.FilePath); }
            catch { ShowError("Could not read the song usage report.");return; }
            Action refresh=()=>{
                entries.Children.Clear();
                foreach(var item in history.Where(r=>r.When.Date==calendar.SelectedDate).OrderBy(r=>r.When))
                    entries.Children.Add(CopyLine(item.When.ToString("t")+"     "+item.Number+"   "+item.Title));
                if(entries.Children.Count==0) entries.Children.Add(CopyLine("No songs recorded on this date."));
            };
            calendar.SelectedDatesChanged+=(s,e)=>refresh();
            panel.Children.Add(calendar);
            panel.Children.Add(entries);
            calendar.SelectedDate=DateTime.Today;
            OpenPanel("manage","Song history",panel);
        }

        void CheckService()
        {
            var files=today.ToArray();
            if(files.Length==0){SetStatus("Add songs to Today before checking the service.");return;}
            var panel=new StackPanel();
            var progress=CopyLine("Checking every slide…");
            panel.Children.Add(progress);
            OpenPanel("manage","Check today's songs",panel);
            double aspect=AspectValue;
            var thread=new System.Threading.Thread(()=>{
                int n=0,errors=0;
                foreach(string file in files)
                {
                    if(Dispatcher.HasShutdownStarted) return;
                    string line=System.IO.Path.GetFileName(file);
                    try
                    {
                        var p=new Presentation(file){ TargetAspect=aspect };
                        if(!p.Slides.Any(s=>!s.Hidden)) throw new InvalidDataException("No visible slides");
                        foreach(var s in p.Slides)
                        {
                            if(s.Part==null) throw new InvalidDataException("Missing slide "+s.Number);
                            p.BuildSlide(s.Number);
                        }
                        line+="     "+p.Slides.Count+" slides"+(p.Slides.Any(s=>s.Animated) ? "     Check animations" : "");
                    }
                    catch(Exception ex){errors++;line+="     Check file — "+ex.Message;}
                    n++;
                    if(Dispatcher.HasShutdownStarted) return;
                    int done=n,issues=errors;
                    Dispatcher.BeginInvoke(new Action(()=>{
                        if(closed || overlayBody.Content!=panel) return;
                        panel.Children.Add(CopyLine(line));
                        progress.Text=done+" of "+files.Length+" checked    ·    "+issues+" failed";
                    }));
                }
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.IsBackground=true;
            thread.Start();
        }

        void ShowManage()
        {
            var panel=new StackPanel { Margin=new Thickness(0,0,12,15) };
            var tools=new WrapPanel();
            tools.Children.Add(PlanAction("Settings and profiles",ShowSettings));
            if(!Settings.Practice) tools.Children.Add(PlanAction("Manage outputs",ManageOutputs));
            if(!Settings.Practice && !Settings.Safe) tools.Children.Add(PlanAction("Phos Connect",ShowConnect));
            tools.Children.Add(PlanAction("Display check",ShowDiagnostics));
            tools.Children.Add(PlanAction("Check today's songs",CheckService));
            tools.Children.Add(PlanAction("Library health",OpenCheckWindow));
            if(!Settings.Practice && !Settings.Safe)
            {
                tools.Children.Add(PlanAction("Practice window",()=>{
                    try { System.Diagnostics.Process.Start(System.Reflection.Assembly.GetEntryAssembly().Location,"--practice"); }
                    catch(Exception e){Log.Write(e);ShowError("Could not start practice.");}
                }));
                tools.Children.Add(PlanAction("Song history",CalendarHistory));
                tools.Children.Add(PlanAction("Usage report",OpenSongUseWindow));
                tools.Children.Add(PlanAction("Export backup",()=>Backup(false)));
                tools.Children.Add(PlanAction("Restore backup",()=>Backup(true)));
            }
            panel.Children.Add(tools);
            panel.Children.Add(CopyLine("Practice runs in its own window with output and recording off. Backups include profiles, slide shape, output names, verse maps and corrections. Keep song files separately. Screen assignments stay on this computer."));
            GroupLabel(panel,"Hymnals");
            panel.Children.Add(CopyLine("Limit number and title searches to a folder. Today's list can include songs from any folder."));
            var folders=new WrapPanel();
            folders.Children.Add(Choice("All songs",book=="",()=>ChooseBook("")));
            foreach(string folder in library.Select(s=>s.Folder).Where(x=>!string.IsNullOrEmpty(x)).Distinct().OrderBy(x=>x))
                folders.Children.Add(Choice(folder,book==folder,()=>ChooseBook(folder)));
            panel.Children.Add(folders);
            GroupLabel(panel,"Song corrections");
            foreach(var issue in settings.Catalog.Elements("Song").Where(x=>x.Attribute("issue")!=null))
            {
                string name=(string)issue.Attribute("file");
                var songItem=library.FirstOrDefault(x=>x.Tip==name);
                panel.Children.Add(CopyLine(name+"     "+(string)issue.Attribute("issue")));
                if(songItem!=null) panel.Children.Add(PlanAction("Review",()=>{ReportIssue(songItem);ShowManage();}));
            }
            panel.Children.Add(CopyLine("Right-click a song to report a correction or edit the verse map."));
            OpenPanel("manage","Manage",panel);
        }
    }
}
