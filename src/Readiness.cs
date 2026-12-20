using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Path = System.IO.Path;

namespace Phos
{
    public partial class OperatorWindow
    {
        bool startupDone, patternActive, recoveryError;
        readonly DispatcherTimer patternTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        UIElement patternLayer;
        DisplayWindow patternDisplay;

        string testRecoveryFile;
        string RecoveryPath { get { return testRecoveryFile ?? Settings.NextToSettings("Phos.recovery.xml"); } }
        string lastRecovery;
        XElement RecoveryData()
        {
            return new XElement("Session", new XAttribute("file", songEntry.Path), new XAttribute("slide", live),
                new XAttribute("cover", cover == null ? "none" : cover == LogoCover ? "logo" : cover == Brushes.White ? "white" : "black"),
                new XAttribute("order",order==null ? "" : string.Join(",",order)),new XAttribute("cursor",cursor),new XAttribute("skip", string.Join(",", omitted)), new XAttribute("stamp", loadedStamp ?? ""));
        }

        void SaveRecovery()
        {
            if (((Settings.NoSave || TestMode) && testRecoveryFile == null) || held!=null || !Pref.Recovery || songEntry == null || live < 1 || closed) return;
            try
            {
                string data = RecoveryData().ToString(SaveOptions.DisableFormatting);
                if (data == lastRecovery) return;
                string file = RecoveryPath, tmp = file + ".tmp";
                File.WriteAllText(tmp, data);
                if (File.Exists(file))
                {
                    try { File.Replace(tmp, file, null); }
                    catch (IOException) { File.Copy(tmp, file, true); File.Delete(tmp); }
                }
                else File.Move(tmp, file);
                lastRecovery = data;
                recoveryError = false;
            }
            catch (Exception ex)
            {
                if (!recoveryError) { Log.Write(ex); ShowError("Phos can't save recovery information. Check the program folder."); }
                recoveryError = true;
            }
        }

        void ClearRecovery()
        {
            if ((Settings.NoSave || TestMode) && testRecoveryFile == null) return;
            try { File.Delete(RecoveryPath); lastRecovery = null; }
            catch (Exception ex) { Log.Write(ex); }
        }

        bool Recover(XElement data, bool ask)
        {
            string file = (string)data.Attribute("file");
            var entry = library.FirstOrDefault(x => string.Equals(x.Path, file, StringComparison.OrdinalIgnoreCase));
            int position;
            if (entry == null || !int.TryParse((string)data.Attribute("slide"), out position) || position < 1)
            { ShowError("The interrupted song is unavailable. Choose a song from this folder."); return false; }
            string kind = (string)data.Attribute("cover");
            var skips = new HashSet<int>();
            foreach (string value in ((string)data.Attribute("skip") ?? "").Split(','))
            {
                int n;
                if (int.TryParse(value, out n) && n > 0) skips.Add(n);
            }
            bool changed = (string)data.Attribute("stamp") != FileStamp(file);
            if (!changed && kind == "logo" && logo == null) ReadLogo(settings.SongsFolder, false, true);
            Brush shade = kind == "none" ? null : kind == "white" ? Brushes.White : kind == "logo" && logo != null ? LogoCover : Brushes.Black;
            if (changed) { skips.Clear(); shade = Brushes.Black; }
            string note = !outputEnabled ? "Output stays off. Review the restored slide before starting output." : changed ? "The file has changed. Restore behind a black screen and check the slide." :
                shade == null ? "The slide will be visible on the output." : shade == LogoCover ? "The logo will stay on." :
                shade == Brushes.White ? "The screen will stay white." : "The screen will stay black.";
            if (ask && MessageBox.Show(this, "Restore " + entry + " at slide " + position + "?\n\n" + note,
                "Phos • Interrupted session", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            { ClearRecovery(); return false; }
            string route=(string)data.Attribute("order");
            var seq=changed || string.IsNullOrEmpty(route) ? null : route.Split(',').Take(4096).Select(int.Parse).ToList();
            LoadAt(entry, position, skips, shade,seq,(int?)data.Attribute("cursor") ?? -1);
            return songEntry == entry;
        }

        void StartupTools(bool exists)
        {
            if (startupDone || TestMode || Settings.NoSave || string.IsNullOrEmpty(settings.SongsFolder)) return;
            if (exists) startupDone = true;
            bool offer = exists && Pref.Recovery && song == null;
            if (offer)
            {
                try
                {
                    if (File.Exists(RecoveryPath) && Recover(XElement.Load(RecoveryPath), true)) return;
                }
                catch (Exception ex) { Log.Write(ex); ShowError("Unable to read the last session. Open a song normally."); }
            }
            if (Pref.Diagnostics && song == null && overlayKind == null && search.Text.Length == 0 && !checksShown)
            { checksShown = true; ShowDiagnostics(); }
        }
        bool checksShown;

        void ShowDiagnostics()
        {
            var panel = new StackPanel { Margin = new Thickness(0,0,12,12) };
            var monitor = display == null || display.Monitor == null ? null : Screens().FirstOrDefault(s => s.DeviceName == display.Monitor);
            GroupLabel(panel, "Song folder");
            var folder = CopyLine(folderMissing || library.Count == 0 ? "No songs available. Check the drive or choose the songs folder." :
                library.Count + " songs found in " + settings.SongsFolder);
            if (folderMissing || library.Count == 0) folder.Foreground = Warn;
            panel.Children.Add(folder);
            GroupLabel(panel, "Output display");
            DisplayWarning(panel);
            var output = CopyLine(monitor == null ? (Screens().Length < 2 ? "No extended screen detected. Connect the projector and choose Extend with Windows + P." :
                "Choose a display and click Start output when ready.") :
                monitor.DeviceName + "     " + monitor.Bounds.Width + " × " + monitor.Bounds.Height + ShapeName(monitor.Bounds.Width, monitor.Bounds.Height));
            if (monitor == null) output.Foreground = Warn;
            panel.Children.Add(output);
            GroupLabel(panel, "Slide shape");
            bool mismatch = monitor != null && Math.Abs(monitor.Bounds.Width / (double)monitor.Bounds.Height - AspectValue) > 0.06;
            var shape = CopyLine(settings.Aspect + (monitor == null ? " selected. Connect a projector to check the fit." :
                mismatch ? " differs from the projector. Check for black bars." : " matches the projector."));
            if (mismatch) shape.Foreground = Warn;
            panel.Children.Add(shape);
            var actions = new WrapPanel();
            actions.Children.Add(PlanAction("Check again", ShowDiagnostics));
            actions.Children.Add(PlanAction("Songs folder", () => { CloseOverlay(); ChooseFolder(); }));
            actions.Children.Add(PlanAction("Displays", () => { CloseOverlay(); ShowProjectorMenu(); }));
            if (!GuestLayer && outputEnabled && !OutputLocked && song == null && cover == null) actions.Children.Add(PlanAction("Show test pattern", StartPattern));
            panel.Children.Add(actions);
            panel.Children.Add(CopyLine("Test the picture before opening a song. This check reads the folder listing. Use Check songs folder for individual file problems."));
            if (library.Count > 0) panel.Children.Add(PlanAction("Check songs folder", () => { CloseOverlay(); OpenCheckWindow(); }));
            OpenPanel("checks", "Startup checks", panel);
        }

        static UIElement Pattern(double aspect)
        {
            int h = 720, w = (int)Math.Round(h * aspect);
            var surface = new Canvas { Width = w, Height = h, Background = Brushes.Black };
            Action<FrameworkElement,double,double> place = (item,x,y) => { Canvas.SetLeft(item,x); Canvas.SetTop(item,y); surface.Children.Add(item); };
            for (int i=0;i<=12;i++)
            {
                place(new Border { Background = Brushes.DimGray, Width = 1, Height = h }, i*w/12.0,0);
                place(new Border { Background = Brushes.DimGray, Width = w, Height = 1 }, 0,i*h/12.0);
            }
            place(new Border { Width = w, Height = h, BorderBrush = Brushes.White, BorderThickness = new Thickness(5) },0,0);
            place(new Border { Width = w-60, Height = h-60, BorderBrush = Brushes.Gold, BorderThickness = new Thickness(2) },30,30);
            place(new System.Windows.Shapes.Ellipse { Width = 450, Height = 450, Stroke = Brushes.White, StrokeThickness = 3 },(w-450)/2,135);
            var colors = new Brush[] { Brushes.White, Brushes.Yellow, Brushes.Cyan, Brushes.Lime, Brushes.Magenta, Brushes.Red, Brushes.Blue };
            for (int i=0; i<colors.Length; i++) place(new Border { Width = 72, Height = 48, Background = colors[i] }, w/2-252+i*72,62);
            place(new TextBlock { Text = "Phos   " + (aspect > 1.5 ? "16:9" : "4:3"), FontSize = 56, FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White, Background = Brushes.Black, TextAlignment = TextAlignment.Center, Width = 350 }, w/2-175,303);
            place(new TextBlock { Text = "Focus     0123456789     Aa Bb", FontSize = 22, Foreground = Brushes.White,
                Background = Brushes.Black, TextAlignment = TextAlignment.Center, Width = 340 },w/2-170,395);
            for (int i=0; i<10; i++)
            {
                byte c=(byte)(i*255/9);
                place(new Border { Width=54,Height=40, Background = new SolidColorBrush(Color.FromRgb(c,c,c)) },w/2-270+i*54,610);
            }
            return new Viewbox { Child = surface, Stretch = Stretch.Uniform };
        }

        void StartPattern()
        {
            if (GuestLayer || !outputEnabled || OutputLocked || Settings.Practice || song != null || cover != null || patternActive) return;
            if (display == null) ApplyProjector(true);
            if (display == null) return;
            CloseOverlay();
            var panel = new StackPanel();
            panel.Children.Add(CopyLine("Check for a complete white border, a round circle and sharp words. Press Esc to stop. The pattern clears after 45 seconds."));
            panel.Children.Add(PlanAction("Stop test pattern", StopPattern));
            panel.Children.Add(new Border { Background = Brushes.Black, Height = 260, Child = Pattern(AspectValue) });
            OpenPanel("checks", "Test pattern on output", panel);
            patternDisplay = display;
            patternLayer = new Border { Child = Pattern(AspectValue), Background = Brushes.Black };
            ((Grid)display.Content).Children.Add(patternLayer);
            patternActive = true;
            livePreview.Child = Pattern(AspectValue);
            liveInfo.Text = "Test pattern";
            patternTimer.Tick += EndPattern;
            patternTimer.Start();
        }

        void EndPattern(object sender, EventArgs args) { StopPattern(); }
        void StopPattern()
        {
            if (patternActive) CloseOverlay();
        }
        void RemovePattern()
        {
            patternTimer.Stop();
            patternTimer.Tick -= EndPattern;
            ((Grid)patternDisplay.Content).Children.Remove(patternLayer);
            patternDisplay = null;
            patternLayer = null;
            patternActive = false;
            livePreview.Child = EmptyCaption("Waiting for a song");
            UpdateLiveInfo();
        }
    }
}
