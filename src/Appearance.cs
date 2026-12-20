using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Phos
{
    public partial class OperatorWindow
    {
        // Only operator controls reference this palette. Presentations and covers use their own brushes.
        static readonly SolidColorBrush BgDark = new SolidColorBrush(), BgPanel = new SolidColorBrush(),
            BgItem = new SolidColorBrush(), BgStatus = new SolidColorBrush(), Selected = new SolidColorBrush(),
            Fg = new SolidColorBrush(), FgDim = new SolidColorBrush(), FgFaint = new SolidColorBrush(),
            Line = new SolidColorBrush(), Accent = new SolidColorBrush(), Live = new SolidColorBrush(),
            Warn = new SolidColorBrush(), WarningBand = new SolidColorBrush(), FocusRing = new SolidColorBrush(),
            ButtonLine = new SolidColorBrush(), Mark = new SolidColorBrush();
        readonly Button appearance = new Button();
        static bool darkMode;

        static void Tone(SolidColorBrush brush, string light, string dark)
        {
            brush.Color = (Color)ColorConverter.ConvertFromString(darkMode ? dark : light);
        }

        static void SetPalette(bool dark)
        {
            darkMode = dark;
            Tone(BgDark,      "#F2F4F5", "#15191D");
            Tone(BgPanel,     "#FFFFFF", "#202529");
            Tone(BgItem,      "#F7F9FA", "#2B3238");
            Tone(BgStatus,    "#E9EDF0", "#181D21");
            Tone(Fg,          "#18232D", "#F3F5F7");
            Tone(FgDim,       "#465667", "#C4CED6");
            Tone(FgFaint,     "#5B6A78", "#A4B2BD");
            Tone(Line,        "#D9DFE3", "#384148");
            Tone(ButtonLine,  "#C8D1D7", "#49545C");
            Tone(Selected,    "#D5ECE9", "#184E4C");
            Tone(Accent,      "#006B64", "#76DBCF");
            Tone(FocusRing,   "#00776F", "#64D5C6");
            Tone(Live,        "#C12838", "#FF646D");
            Tone(Warn,        "#8B4800", "#FFCA73");
            Tone(WarningBand, "#FFF0D3", "#452F16");
            Tone(Mark,        "#00756C", "#00756C");
            var resources = Application.Current.Resources;
            resources["PhosText"] = Fg.Clone();
            resources["PhosMuted"] = FgDim.Clone();
            resources["PhosSurface"] = BgPanel.Clone();
            resources["PhosLine"] = Line.Clone();
            resources["PhosHover"] = BgStatus.Clone();
            resources["PhosSelection"] = Selected.Clone();
            resources["PhosAccent"] = Accent.Clone();
            resources["PhosScroll"] = ButtonLine.Clone();
        }

        void ToggleAppearance()
        {
            settings.Dark = !settings.Dark;
            SetPalette(settings.Dark);
            UpdateAppearanceButton();
            Native.TitleBar(this, darkMode);
            foreach (Window window in OwnedWindows)
                if (window is ToolWindow) Native.TitleBar(window, darkMode);
            settings.Save();
        }

        void UpdateAppearanceButton()
        {
            string target = darkMode ? "Light mode" : "Dark mode";
            appearance.Content = IconText(darkMode ? "\uE706" : "\uE708", target, false);
            appearance.ToolTip = "Switch the operator window to " + target.ToLowerInvariant();
            System.Windows.Automation.AutomationProperties.SetName(appearance, target);
        }

        static UIElement Wordmark()
        {
            var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var book = new System.Windows.Shapes.Path {
                Data = Geometry.Parse("M0,4 Q7,3 14,7 L14,25 Q7,21 0,22 Z M16,7 Q23,3 30,4 L30,22 Q23,21 16,25 Z M3,0 Q10,0 14,4 L14,5 Q9,2 3,2 Z M16,4 Q20,0 27,0 L27,2 Q21,2 16,5 Z"),
                Fill = Accent, Width = 30, Height = 25, VerticalAlignment = VerticalAlignment.Center };
            brand.Children.Add(book);
            brand.Children.Add(new TextBlock { Text = "Phos", FontWeight = FontWeights.SemiBold,
                FontSize = 23, Margin = new Thickness(9, -2, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            return brand;
        }

        static Border Divider()
        {
            return new Border { Width = 1, Height = 24, Background = Line, Margin = new Thickness(13, 0, 13, 0) };
        }

        static void ToolAction(Button b, UIElement label, Action action)
        {
            StyleLink(b, label);
            b.Padding = new Thickness(9, 7, 9, 7);
            b.FontSize = 14;
            b.Foreground = Fg;
            b.Click += (s, e) => action();
        }

        static UIElement Swatch(string name, Brush color)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(new Border { Background = color, BorderBrush = Hex("#84909A"), BorderThickness = new Thickness(1),
                Height = 14, Width = 14, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            p.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            return p;
        }
    }
}
