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
        List<int> order, previousOrder;
        int cursor=-1, previousCursor=-1;
        static List<int> CopyOrder(List<int> src) { return src==null ? null : new List<int>(src); }

        internal static int VerseNumber(Section part)
        {
            var match=Regex.Match(part.Name,@"^\s*(?:verse|stanza|v)\s*([0-9]+)\b",RegexOptions.IgnoreCase);
            int n;
            return match.Success && int.TryParse(match.Groups[1].Value,out n) ? n : 0;
        }

        static List<Section> Verses(Presentation deck)
        {
            return deck.Sections.Where(s=>VerseNumber(s)>0 && s.Slides.Count!=0 && PartSlides(deck,s).Count!=0)
                .OrderBy(VerseNumber).ToList();
        }

        static List<int> Expansion(Presentation deck, string text)
        {
            var parts=Verses(deck);
            var values=Regex.Split(text.Trim(),@"[,\s]+");
            if (values.Length==1 && values[0].Length>1 && parts.All(p=>VerseNumber(p)<10))
                values=text.Trim().Select(c=>c.ToString()).ToArray();
            if(values.Length>64) return null;
            var groups=new List<List<int>>();
            foreach(string value in values)
            {
                int n;
                if(!int.TryParse(value,out n)) return null;
                var part=parts.Where(s=>VerseNumber(s)==n).ToList();
                if(part.Count!=1) return null;
                groups.Add(PartSlides(deck,part[0]));
            }
            // Preserve title, unmarked pages and endings. Reorder only the verse slots.
            var all=parts.SelectMany(s=>PartSlides(deck,s)).Distinct().ToList();
            var starts=new HashSet<int>(parts.Select(s=>PartSlides(deck,s).Min()));
            var result=new List<int>();
            int at=0;
            int last=all.Count==0 ? -1 : all.Max();
            foreach(var slide in deck.Slides.Where(s=>!s.Hidden))
            {
                int n=slide.Number;
                if(starts.Contains(n) && at<groups.Count) result.AddRange(groups[at++]);
                if(!all.Contains(n)) result.Add(n);
                if(n==last) while(at<groups.Count) result.AddRange(groups[at++]);
            }
            return result.Count>0 && result.Count<=4096 ? result : null;
        }

        static void InsertNatural(List<int> seq,int n)
        {
            if(seq.Contains(n)) return;
            int at=seq.FindIndex(v=>v>n);
            seq.Insert(at<0 ? seq.Count : at,n);
        }

        void AddPresets(StackPanel panel,Presentation deck,Action<IEnumerable<Section>> select,Action<List<int>> custom)
        {
            var parts=Verses(deck);
            if(parts.Count<2) { panel.Children.Add(CopyLine("For verse presets, map at least two verses in Song information.")); return; }
            var bar=new WrapPanel();
            Action<string,int> preset=(name,mid)=>{
                if(mid>=parts.Count-1) return;
                bar.Children.Add(PlanAction(name,()=>select(new[]{parts[0],parts[mid],parts.Last()}.Distinct())));
            };
            bar.Children.Add(PlanAction("All verses",()=>select(parts)));
            preset("First and last",0);
            preset("First, second and last",1);
            preset("First, third and last",2);
            Action<string> use=value=>{
                var seq=Expansion(deck,value);
                if(seq==null) { ShowError("Use verse numbers from this song, separated by commas. Check the verse map."); return; }
                custom(seq);
            };
            if(Pref.Favorite!="") bar.Children.Add(PlanAction("Preset "+Pref.Favorite,()=>use(Pref.Favorite)));
            bar.Children.Add(PlanAction("Custom order",()=>{
                var value=AskText("Verse order","Enter verse numbers in singing order. Repeats are allowed, for example 1,3,2,3.","",false);
                if(value!=null) use(value);
            }));
            panel.Children.Add(bar);
        }

        void SetOrder(List<int> seq,int index,int slide)
        {
            order=seq==null || !Pref.SelectVerses ? null : seq.Where(n=>n>0 && n<=song.Slides.Count && !song.Slides[n-1].Hidden).ToList();
            if(order!=null && order.Count==0) order=null;
            cursor=order==null ? -1 : index>=0 && index<order.Count && order[index]==slide ? index : order.IndexOf(slide);
        }

        void RestorePart(Section sec,bool now)
        {
            if(song==null || sec==null) return;
            var group=PartSlides(song,sec);
            if(group.Count==0) return;
            bool missing=group.Any(omitted.Contains);
            if(missing || !now)
            {
                RememberStep();
                omitted.ExceptWith(group);
                if(order!=null || !now)
                {
                    if(order==null) order=song.Slides.Where(s=>!s.Hidden && !omitted.Contains(s.Number)).Select(s=>s.Number).ToList();
                    if(cursor<0) cursor=order.IndexOf(live);
                    if(cursor>=0)
                    {
                        var tail=order.Skip(cursor+1).ToList();
                        int first=tail.IndexOf(group[0]);
                        if(first>=0 && tail.Skip(first).Take(group.Count).SequenceEqual(group)) tail.RemoveRange(first,group.Count);
                        order=order.Take(cursor+1).Concat(group).Concat(tail).ToList();
                    }
                    else foreach(int n in group) InsertNatural(order,n);
                }
                UpdateRoute();
            }
            if(!now) { SetStatus(PartName(sec.Name)+" will play next."); return; }
            if(cover!=null) { cover=null; UpdateCover(); }
            GoTo(group[0],order==null ? -1 : order.FindIndex(Math.Max(0,cursor+1),n=>n==group[0]),!missing);
            EnterShow();
        }

        bool VerseKey(Key key, ModifierKeys mods,bool repeat)
        {
            if(song==null || !Pref.SelectVerses || mode!=Mode.Show || overlayKind!=null ||
                (mods!=ModifierKeys.Control && mods!=(ModifierKeys.Control|ModifierKeys.Shift))) return false;
            int num=(int)key-(int)Key.D0;
            if(num<1 || num>9) num=(int)key-(int)Key.NumPad0;
            if(num<1 || num>9) return false;
            if(!repeat)
            {
                var sec=Verses(song).FirstOrDefault(s=>VerseNumber(s)==num);
                if(sec==null) SetStatus("No marker for verse "+num+". Choose a slide instead.");
                else RestorePart(sec,mods==ModifierKeys.Control);
            }
            return true;
        }
    }
}
