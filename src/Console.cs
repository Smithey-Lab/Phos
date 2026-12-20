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
        ColumnDefinition libraryColumn;
        FrameworkElement mainOutput, songWorkspace, notesPane;
        readonly System.Windows.Controls.Primitives.Thumb divider=new System.Windows.Controls.Primitives.Thumb();
        bool deferWorkspace;
        void AddDivider(Grid grid)
        {
            divider.Width=6;
            divider.Background=Line;
            divider.Opacity=0.35;
            divider.Cursor=Cursors.SizeWE;
            divider.ToolTip="Drag to resize the output pane";
            divider.DragDelta+=(s,e)=>{
                double delta=divider.HorizontalAlignment==HorizontalAlignment.Left ? -e.HorizontalChange : e.HorizontalChange;
                Pref.PaneWidth=(int)Math.Max(250,Math.Min(1100,rightWidth+delta));
                FitRightColumn();
            };
            divider.DragCompleted+=(s,e)=>settings.Save();
            grid.Children.Add(divider);
        }
        Button findTool=new Button(), manageTool=new Button(), holdTool=new Button();
        TextBlock liveCaption, nextCue;
        bool tiny;
        void Workspace()
        {
            if(deferWorkspace || libraryColumn==null || mainOutput==null) return;
            bool show=song==null || mode==Mode.Find || (Pref.KeepLibrary && !Pref.Simple);
            libraryColumn.MinWidth=show ? 230 : 0;
            libraryColumn.Width=show ? new GridLength(36,GridUnitType.Star) : new GridLength(0);
            leftPanel.Visibility=show ? Visibility.Visible : Visibility.Collapsed;
            findTool.Foreground=mode==Mode.Find ? Accent : Fg;
            Grid.SetColumn(mainOutput,Pref.OutputLeft && !show ? 1 : 2);
            Grid.SetColumn(songWorkspace,Pref.OutputLeft && !show ? 2 : 1);
            var grid=(Grid)mainOutput.Parent;
            if(grid!=null)
            {
                int wanted=Pref.OutputLeft && !show ? 1 : 2;
                if(grid.ColumnDefinitions.IndexOf(rightCol)!=wanted)
                {
                    grid.ColumnDefinitions.Remove(rightCol);
                    grid.ColumnDefinitions.Insert(wanted,rightCol);
                }
                Grid.SetColumn(divider,wanted);
                divider.HorizontalAlignment=wanted==1 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                Grid.SetColumn(overlay,wanted==1 ? 2 : 0);
                Grid.SetColumnSpan(overlay,wanted==1 ? 1 : 2);
            }
            notesPane.Visibility=Pref.HideNotes || Pref.Simple ? Visibility.Collapsed : Visibility.Visible;
            shapeArea.Visibility=Pref.Simple || tiny ? Visibility.Collapsed : Visibility.Visible;
            if(song!=null) FitRightColumn();
        }

        void UpdateCue(int nx)
        {
            if(nextCue==null || song==null) return;
            string next=nx>0 ? song.FirstLine(nx) : "";
            string label=nx>0 ? PartName(song.Slides[nx-1].Label) : "";
            if(label=="") label="Slide "+nx;
            string prefix=order!=null && cursor>=0 ? (cursor+1)+" / "+order.Count+"    " : "";
            nextCue.Text=prefix+(nx==0 ? "End of song" : "Next   "+label+(next=="" ? "" : "     "+next));
            nextCue.ToolTip=nextCue.Text;
            nextCue.Foreground=nx==0 ? Warn : Fg;
            nextCue.Visibility=Visibility.Visible;
        }

        static string Occurrence(Presentation p, SlideRef slide)
        {
            var sec=p.Sections.FirstOrDefault(s=>s.Slides.Contains(slide.Number));
            if(sec==null) return "";
            var starts=sec.Slides.Where((n,i)=>i==0 || sec.Slides[i-1]+1!=n).ToList();
            return starts.Count>1 ? " "+starts.Count(n=>n<=slide.Number)+"/"+starts.Count : "";
        }

        void BuildSimpleList()
        {
            var stack=new StackPanel { Margin=new Thickness(0,0,10,0) };
            thumbScroll.Content=stack;
            foreach(var s in song.Slides)
            {
                var row=new DockPanel { Margin=new Thickness(8,7,8,7) };
                var title=PartName(s.Label)+Occurrence(song,s);
                var line=song.FirstLine(s.Number);
                row.Children.Add(new TextBlock { Text=s.Number.ToString(),Width=36,Foreground=Accent,FontWeight=FontWeights.SemiBold });
                row.Children.Add(new TextBlock { Text=title=="" ? (s.Number==1 ? "Title" : "Slide") : title, Width=116,TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold });
                row.Children.Add(new TextBlock { Text=s.Hidden ? "Hidden" : omitted.Contains(s.Number) ? "Skipped" : line, Foreground=FgDim,TextTrimming=TextTrimming.CharacterEllipsis });
                var cell=new Border { Child=row, BorderThickness=new Thickness(4,0,0,0), Background=BgPanel,Margin=new Thickness(0,1,0,1),Cursor=Cursors.Hand };
                cell.MouseLeftButtonUp+=(sender,e)=>{ if(cover!=null){cover=null;UpdateCover();} GoTo(s.Number); EnterShow(); };
                stack.Children.Add(cell);
                thumbFrames.Add(cell);
            }
            int token=thumbToken;
            Dispatcher.BeginInvoke(new Action(()=>{ if(!closed && token==thumbToken) HighlightLive(); }),DispatcherPriority.Loaded);
        }

        class PointInSong
        {
            public SongEntry entry;
            public int slide,index;
            public List<int> seq;
            public HashSet<int> skips;
            public Brush cover;
        }
        PointInSong undo;
        bool restoring;
        void RememberStep()
        {
            if(restoring || songEntry==null || live<1) return;
            undo=new PointInSong { entry=songEntry,slide=live,index=cursor,seq=CopyOrder(order),skips=new HashSet<int>(omitted),cover=cover };
        }
        void UndoStep()
        {
            if(undo==null) { SetStatus("No earlier slide to restore."); return; }
            var target=undo;
            restoring=true;
            try
            {
                if(target.entry.Path!=songEntry.Path) LoadAt(target.entry,target.slide,target.skips,null,target.seq,target.index);
                else
                {
                    omitted=Pref.SelectVerses ? target.skips : new HashSet<int>();
                    SetOrder(target.seq,target.index,target.slide);
                    GoTo(target.slide,target.index,false);
                    UpdateRoute();
                }
                if(songEntry.Path==target.entry.Path && live==target.slide)
                {
                    cover=target.cover;
                    UpdateCover();
                    undo=null;
                    EnterShow();
                }
            }
            finally { restoring=false; }
        }

        Presentation held;
        int heldSlide;
        string heldId;
        void ToggleHold()
        {
            if(GuestLayer) { HoldGuest(); return; }
            if(song==null || display==null || Settings.Practice) return;
            if(held==null)
            {
                display.SettleSlides();
                held=song; heldSlide=live; heldId=SlideId(live);
            }
            else
            {
                display.ShowSlide(song.BuildSlide(live),SlideId(live));
                held=null;
                NoteSongOpened(songEntry,song);
                if (OnAir && cover==null) NoteTodaySlide();
                SaveRecovery();
            }
            holdTool.Content=held==null ? "Hold" : "Release";
            holdTool.Foreground=held==null ? Fg : Warn;
            UpdateLiveInfo();
            UpdateStatus();
        }

        bool ConsoleKey(Key key,ModifierKeys mods,bool repeat)
        {
            if(mods==ModifierKeys.None && key==Key.F8)
            {
                if(!repeat) ShowManage();
                return true;
            }
            if(mods==ModifierKeys.Control && key==Key.Z && mode==Mode.Show)
            {
                if(!repeat) UndoStep();
                return true;
            }
            if(mods==ModifierKeys.Control && key==Key.H && song!=null)
            {
                if(!repeat) ToggleHold();
                return true;
            }
            if(mods!=ModifierKeys.None) return false;
            string name=key.ToString();
            if(key==Key.None || name=="System") return false;
            if(name!=Pref.Forward && name!=Pref.Backward && name!=Pref.Blank) return false;
            if(!repeat)
            {
                if(name==Pref.Blank) ToggleCover(Brushes.Black);
                else Step(name==Pref.Forward ? 1 : -1);
            }
            return true;
        }

        string AskText(string title, string prompt, string value, bool multi)
        {
            if(TestMode) return null;
            var dialog=new Window { Owner=this,Title=title,Width=495,SizeToContent=SizeToContent.Height,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize,
                Background=BgPanel,Foreground=Fg,FontFamily=UiFont,FontSize=15 };
            var panel=new StackPanel { Margin=new Thickness(18) };
            panel.Children.Add(CopyLine(prompt));
            var field=new TextBox { Text=value,AcceptsReturn=multi,MaxLength=multi ? 8000 : 128, Height=multi ? 195 : 36,
                VerticalScrollBarVisibility=multi ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
                Background=BgItem,Foreground=Fg,CaretBrush=Fg,BorderBrush=ButtonLine,Padding=new Thickness(6) };
            panel.Children.Add(field);
            var row=new WrapPanel { Margin=new Thickness(0,14,0,0) };
            var save=PlanAction("Apply",()=>dialog.DialogResult=true);
            save.IsDefault=!multi;
            row.Children.Add(save);
            var cancel=PlanAction("Cancel",()=>dialog.DialogResult=false);
            cancel.IsCancel=true;
            row.Children.Add(cancel);
            panel.Children.Add(row);
            dialog.Content=panel;
            dialog.Loaded+=(s,e)=>{field.Focus();field.SelectAll();};
            return dialog.ShowDialog()==true ? field.Text.Trim() : null;
        }

        void BindKey(string action,Action<string> set)
        {
            if(TestMode) return;
            var dialog=new Window { Owner=this,Title=action,Width=415,Height=155,ShowInTaskbar=false,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=BgPanel,Foreground=Fg };
            var label=CopyLine("Press the clicker button for "+action+". Escape cancels. Backspace clears the binding.");
            label.Margin=new Thickness(18);
            dialog.Content=label;
            dialog.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape){dialog.Close();return;}
                if(e.Key==Key.System) return;
                e.Handled=true;
                string v=e.Key==Key.Back ? "" : e.Key.ToString();
                if(Keyboard.Modifiers!=ModifierKeys.None || Regex.IsMatch(v,@"^(D\d|NumPad\d|Enter|Return|Tab|F[1-8]|None|ImeProcessed|System|OemPeriod|Decimal)$"))
                {label.Text="Reserved key. Choose a different button or press Escape.";return;}
                SavePreference(()=>{
                    if(Pref.Forward==v) Pref.Forward="";
                    if(Pref.Backward==v) Pref.Backward="";
                    if(Pref.Blank==v) Pref.Blank="";
                    set(v);
                });
                dialog.Close();
            };
            dialog.ShowDialog();
        }
    }
}
