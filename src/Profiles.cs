using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;

namespace Phos
{
    public class OperatorProfile
    {
        public string Name = "Default", Fade = "";
        public bool Dark, Simple, NumberFirst, SelectVerses, Recovery, Diagnostics, PowerPoint;
        public int Size;
        public string Favorite="",Forward="",Backward="",Blank="";
        public bool KeepLibrary,OutputLeft,HideNotes,Locked,LockOutput;
        public int OutputSize, PaneWidth;
        public OperatorProfile Copy(string name)
        {
            var p = (OperatorProfile)MemberwiseClone();
            p.Name = name;
            return p;
        }

        public XElement Serialize()
        {
            return new XElement("Operator", new XAttribute("name", Name),
                new XAttribute("preset",Favorite),new XAttribute("fwd",Forward),new XAttribute("back",Backward),new XAttribute("blank",Blank),
                new XAttribute("keep",KeepLibrary),new XAttribute("left",OutputLeft),new XAttribute("notes",HideNotes),
                new XAttribute("pane",PaneWidth),new XAttribute("scale",OutputSize),new XAttribute("lock",Locked),new XAttribute("lockOutput",LockOutput), new XAttribute("dark", Dark),
                new XAttribute("fade", Fade), new XAttribute("simple", Simple), new XAttribute("size", Size),
                new XAttribute("numbers", NumberFirst), new XAttribute("verses", SelectVerses),
                new XAttribute("recover", Recovery), new XAttribute("check", Diagnostics), new XAttribute("office", PowerPoint));
        }

        public static OperatorProfile Read(XElement x)
        {
            string name = ((string)x.Attribute("name") ?? "").Trim();
            if (name.Length == 0 || name.Length > 32 || name.Any(char.IsControl)) return null;
            Func<string, bool> flag = k => (string)x.Attribute(k) == "true";
            string size = (string)x.Attribute("size"), fade = (string)x.Attribute("fade");
            return new OperatorProfile { Name = name,
                Favorite=(string)x.Attribute("preset") ?? "",Forward=(string)x.Attribute("fwd") ?? "",Backward=(string)x.Attribute("back") ?? "",
                Blank=(string)x.Attribute("blank") ?? "", KeepLibrary=flag("keep"), OutputLeft=flag("left"), HideNotes=flag("notes"),Locked=flag("lock"),LockOutput=flag("lockOutput"),
                PaneWidth=Math.Max(0,Math.Min(1100,(int?)x.Attribute("pane")??0)),OutputSize=(string)x.Attribute("scale")=="1" ? 1 : (string)x.Attribute("scale")=="-1" ? -1 : 0, Dark = flag("dark"), Fade = fade == "on" || fade == "off" ? fade : "",
                Simple = flag("simple"), Size = size == "-1" ? -1 : size == "1" ? 1 : 0, NumberFirst = flag("numbers"),
                SelectVerses = flag("verses"), Recovery = flag("recover"), Diagnostics = flag("check"), PowerPoint = flag("office") };
        }
    }

    public partial class Settings
    {
        public List<OperatorProfile> Profiles = new List<OperatorProfile> { new OperatorProfile() };
        public OperatorProfile Active { get { return Profiles[0]; } }
        public bool Dark { get { return Active.Dark; } set { Active.Dark = value; } }
        public string Fade { get { return Active.Fade; } set { Active.Fade = value; } }
        public void Activate(OperatorProfile profile)
        {
            Profiles.Remove(profile);
            Profiles.Insert(0, profile);
        }
        string ProfileData()
        {
            return new XElement("Profiles", Profiles.Select(x => x.Serialize())).ToString(SaveOptions.DisableFormatting);
        }
        void ReadProfiles(string data)
        {
            try
            {
                var rows = XElement.Parse(data).Elements("Operator").Select(OperatorProfile.Read).Where(p => p != null)
                    .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
                if (rows.Count > 0) Profiles = rows;
            }
            catch (Exception ex) { Log.Write(ex); }
        }
    }

    public partial class OperatorWindow
    {
        OperatorProfile Pref { get { return settings.Active; } }
        readonly Button settingsTool = new Button(), todayTool = new Button();
        FrameworkElement todayArea, recentArea, shapeArea, whiteArea;
        TextBlock operatorName;
        bool narrowTools;
        void UpdateProfileButton()
        {
            operatorName.Text = Pref.Name;
            operatorName.Visibility = narrowTools ? Visibility.Collapsed : Visibility.Visible;
            settingsTool.ToolTip = "Settings and profiles • " + Pref.Name;
            System.Windows.Automation.AutomationProperties.SetName(settingsTool, "Settings for " + Pref.Name);
        }

        void AddSettings(StackPanel bar)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock { Text = "\uE713", FontFamily = IconFont, FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
            operatorName = new TextBlock { MaxWidth = 94, Margin = new Thickness(7,0,0,0), TextTrimming = TextTrimming.CharacterEllipsis };
            label.Children.Add(operatorName);
            ToolAction(settingsTool, label, ShowSettings);
            bar.Children.Add(settingsTool);
            UpdateProfileButton();
        }

        void ApplyOperator()
        {
            SetPalette(Pref.Dark);
            if(IsLoaded && !Settings.Practice) UpdateProjectorButton();
            UpdateAppearanceButton();
            UpdateProfileButton();
            if (IsLoaded) Native.TitleBar(this, darkMode);
            foreach (Window window in OwnedWindows)
                if (window is ToolWindow) Native.TitleBar(window, darkMode);
            if (display != null) display.Fade = FadeOn;
            var advanced = Pref.Simple ? Visibility.Collapsed : Visibility.Visible;
            todayTool.Visibility = shapeArea.Visibility = whiteArea.Visibility = folderMenuBtn.Visibility = advanced;
            todayArea.Visibility = advanced;
            recentArea.Visibility = Pref.Simple || recentBar.Visibility != Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (Pref.Simple) logoBtn.Visibility = Visibility.Collapsed;
            else if (logo != null) logoBtn.Visibility = Visibility.Visible;
            if (song == null) RefreshPlan();
            if (!Pref.SelectVerses) { omitted.Clear(); order=null;cursor=-1; previousOrder=null; previousSkips=null; }
            Workspace();
            RefreshSongTools();
            if (song != null)
            {
                BuildSections();
                BuildThumbs();
                RefreshNavigation();
            }
            UpdateHint();
            ClearGoto();
        }

        void OpenPanel(string kind, string title, UIElement body)
        {
            CloseOverlay();
            overlayTitle.Text = title;
            overlayKind = kind;
            overlayBody.Content = body;
            overlayScroll.ScrollToTop();
            overlay.Visibility = Visibility.Visible;
        }

        static TextBlock CopyLine(string text)
        {
            return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = FgDim, FontSize = 14,
                Margin = new Thickness(0, 3, 0, 8) };
        }

        static void GroupLabel(Panel panel, string text)
        {
            panel.Children.Add(new TextBlock { Text = text, FontSize = 17, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 12, 0, 6) });
        }

        static Button Choice(string name, bool active, Action action)
        {
            var b = PlanAction(name, action);
            if (active) { b.Foreground = Accent; b.Background = Selected; b.BorderBrush = FocusRing; }
            return b;
        }

        void SavePreference(Action change)
        {
            double offset = overlayScroll.VerticalOffset;
            bool wasRecovery = Pref.Recovery;
            change();
            settings.Save();
            ApplyOperator();
            if (wasRecovery && !Pref.Recovery) ClearRecovery();
            SaveRecovery();
            ShowSettings();
            overlayScroll.ScrollToVerticalOffset(offset);
        }

        void Option(Panel panel, string title, string detail, bool enabled, Action toggle)
        {
            var row = new DockPanel { Margin = new Thickness(0, 8, 0, 2) };
            var b = Choice(enabled ? "On" : "Off", enabled, () => SavePreference(toggle));
            b.Width = 58;
            b.Margin = new Thickness(14, 0, 0, 5);
            b.VerticalAlignment = VerticalAlignment.Center;
            System.Windows.Automation.AutomationProperties.SetName(b, title + (enabled ? " on" : " off"));
            DockPanel.SetDock(b, Dock.Right);
            row.Children.Add(b);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
            text.Children.Add(CopyLine(detail));
            row.Children.Add(text);
            panel.Children.Add(new Border { Child = row, BorderBrush = Line, BorderThickness = new Thickness(0,0,0,1) });
        }

        void ShowSettings()
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 14, 20) };
            var p = Pref;
            var names = new WrapPanel();
            foreach (var profile in settings.Profiles)
            {
                var b = Choice(profile.Name, profile == p, () => SavePreference(() => settings.Activate(profile)));
                b.ToolTip = "Switch to " + profile.Name;
                names.Children.Add(b);
            }
            names.Children.Add(PlanAction("New profile", () => NameProfile(true)));
            names.Children.Add(PlanAction("Rename", () => NameProfile(false)));
            if (settings.Profiles.Count > 1) names.Children.Add(PlanAction("Delete", () =>
            {
                if (MessageBox.Show(this, "Delete the profile “" + p.Name + "” and its preferences?", "Phos",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                    SavePreference(() => settings.Profiles.Remove(p));
            }));
            panel.Children.Add(names);
            panel.Children.Add(CopyLine(Settings.NoSave ? "Temporary session. Changes are not saved." : "Changes save immediately for " + p.Name + ". New profiles start with these settings."));
            var choices = new WrapPanel();
            choices.Children.Add(Choice("Light", !p.Dark, () => SavePreference(() => p.Dark = false)));
            choices.Children.Add(Choice("Dark", p.Dark, () => SavePreference(() => p.Dark = true)));
            choices.Children.Add(Divider());
            choices.Children.Add(Choice("Simple", p.Simple, () => SavePreference(() => p.Simple = true)));
            choices.Children.Add(Choice("Advanced", !p.Simple, () => SavePreference(() => p.Simple = false)));
            panel.Children.Add(choices);
            panel.Children.Add(CopyLine("Simple hides list, recent, white, logo, shape and reporting controls. Keyboard shortcuts still work."));
            GroupLabel(panel, "Slide thumbnails");
            var sizes = new WrapPanel();
            for (int i = -1; i <= 1; i++)
            {
                int size = i;
                sizes.Children.Add(Choice(new[] { "Small", "Automatic", "Large" }[i+1], p.Size == i, () => SavePreference(() => p.Size = size)));
            }
            panel.Children.Add(sizes);
            Option(panel, "Song numbers first", "Digits find songs. Press Ctrl+G before typing a slide number.", p.NumberFirst, () => p.NumberFirst = !p.NumberFirst);
            Option(panel, "Choose verses", "Select verses or slides to skip for the current song.", p.SelectVerses, () => p.SelectVerses = !p.SelectVerses);
            Option(panel, "Offer recovery", "After an interruption, ask before restoring the song, slide and screen cover.", p.Recovery, () => p.Recovery = !p.Recovery);
            Option(panel, "Startup checks", "Review the song folder, projector connection and shape when Phos opens.", p.Diagnostics, () => p.Diagnostics = !p.Diagnostics);
            Option(panel, "PowerPoint fallback", "Add Open in PowerPoint to song menus. Requires desktop PowerPoint.", p.PowerPoint, () => p.PowerPoint = !p.PowerPoint);
            Option(panel, "Fade between slides", SlowGraphics ? "Unavailable on this computer." : "Briefly blend slides on the projector.", p.Fade != "off", () => p.Fade = p.Fade == "off" ? "on" : "off");
            Option(panel,"Presentation lock","Confirm a change of song while presenting.",p.Locked,()=>p.Locked=!p.Locked);
            Option(panel,"Live output lock","Prevent display changes and confirm Stop output. Black stays available.",p.LockOutput,()=>p.LockOutput=!p.LockOutput);
            Option(panel,"Keep library open","Keep search alongside slides in Advanced view.",p.KeepLibrary,()=>p.KeepLibrary=!p.KeepLibrary);
            Option(panel,"Output on left","Swap the preview and slide panes when search closes.",p.OutputLeft,()=>p.OutputLeft=!p.OutputLeft);
            Option(panel,"Hide notes","Give the next slide more room.",p.HideNotes,()=>p.HideNotes=!p.HideNotes);
            panel.Children.Add(CopyLine("Drag the divider beside the output to resize it, or choose a width below."));
            var workspace=new WrapPanel();
            for(int i=-1;i<=1;i++)
            {
                int scale=i;
                workspace.Children.Add(Choice(new[]{"Compact output","Standard output","Large output"}[i+1],scale==p.OutputSize,()=>SavePreference(()=>{p.OutputSize=scale;p.PaneWidth=0;})));
            }
            panel.Children.Add(workspace);
            GroupLabel(panel,"Leader and clicker");
            var keys=new WrapPanel();
            keys.Children.Add(PlanAction("Verse preset  "+p.Favorite,()=>{
                string v=AskText("Favorite order","Enter verse numbers like 1,3,4. Clear to remove the preset.",p.Favorite,false);
                if(v!=null && System.Text.RegularExpressions.Regex.IsMatch(v,@"^[0-9, ]*$")) SavePreference(()=>p.Favorite=v);
            }));
            keys.Children.Add(PlanAction("Forward  "+p.Forward,()=>BindKey("Forward",v=>p.Forward=v)));
            keys.Children.Add(PlanAction("Back  "+p.Backward,()=>BindKey("Back",v=>p.Backward=v)));
            keys.Children.Add(PlanAction("Blank  "+p.Blank,()=>BindKey("Blank",v=>p.Blank=v)));
            panel.Children.Add(keys);
            panel.Children.Add(CopyLine("Custom keys apply during presentation. Page Up and Page Down work without setup."));
            GroupLabel(panel, "Shared on this computer");
            panel.Children.Add(CopyLine("All operators use the same song folder, Today list, usage report, projector and screen shape."));
            var shared = new WrapPanel();
            shared.Children.Add(PlanAction("Songs folder", () => { CloseOverlay(); ChooseFolder(); }));
            shared.Children.Add(PlanAction("Displays", () => { CloseOverlay(); ShowProjectorMenu(); }));
            foreach (var format in new[] { "4:3", "16:9" })
                shared.Children.Add(Choice(format, settings.Aspect == format, () => { SetAspect(format); ShowSettings(); }));
            shared.Children.Add(PlanAction("Manage",ShowManage));
            shared.Children.Add(PlanAction("Run checks", ShowDiagnostics));
            panel.Children.Add(shared);
            panel.Children.Insert(0, PlanAction("Software Updates", ShowUpdates));
            OpenPanel("settings", "Settings and profiles", panel);
        }

        void NameProfile(bool create)
        {
            var dialog = new Window { Title = create ? "New operator profile" : "Rename profile", Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 410, Height = 218, ShowInTaskbar = false,
                ResizeMode = ResizeMode.NoResize, Background = BgPanel, Foreground = Fg, FontFamily = UiFont, FontSize = 15 };
            var panel = new StackPanel { Margin = new Thickness(18) };
            var input = new TextBox { Text = create ? "" : Pref.Name, MaxLength = 32, Padding = new Thickness(6),
                Background = BgItem, Foreground = Fg, CaretBrush = Fg, BorderBrush = ButtonLine };
            var hint = CopyLine("Use a different name for each operator.");
            panel.Children.Add(new TextBlock { Text = "Operator name", Margin = new Thickness(0,0,0,6) });
            panel.Children.Add(input);
            panel.Children.Add(hint);
            var buttons = new WrapPanel();
            var save = PlanAction(create ? "Create" : "Rename", () =>
            {
                string name = input.Text.Trim();
                if (name.Length == 0 || name.Any(char.IsControl) || settings.Profiles.Any(x => (create || x != Pref) && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                { hint.Text = "Enter a unique name."; hint.Foreground = Warn; return; }
                dialog.DialogResult = true;
            });
            save.Focusable = save.IsDefault = true;
            buttons.Children.Add(save);
            var cancel = PlanAction("Cancel", () => dialog.DialogResult = false);
            cancel.Focusable = cancel.IsCancel = true;
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            dialog.Content = panel;
            dialog.Loaded += (s, e) => { Native.TitleBar(dialog, darkMode); input.Focus(); input.SelectAll(); };
            if (dialog.ShowDialog() == true)
                SavePreference(() => { if (create) settings.Activate(Pref.Copy(input.Text.Trim())); else Pref.Name = input.Text.Trim(); });
        }
    }
}
