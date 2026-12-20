using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Phos.Presenter
{
    internal sealed class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 0) return new Application().Run(new Program().window);
            if ((args.Length != 3 && args.Length != 4) || args[0] != "--synthetic-test") return 2;
            try
            {
                var endpoint = Lan.Parse(args[1], true);
                if (endpoint == null || !Session.Valid(args[2], "Synthetic Presenter")) return 2;
                using (var file = args.Length == 4 ? new StreamWriter(args[3], true) { AutoFlush = true } : null)
                {
                    TextWriter log = TextWriter.Synchronized(file ?? Console.Out);
                    var feed = new Feed();
                    feed.Start(CaptureSource.Synthetic());
                    string result = new Session(log.WriteLine).Run(endpoint, args[2], "Synthetic Presenter", feed, true);
                    feed.Stopped = true;
                    log.WriteLine(result);
                    return result == "Session ended by Phos." ? 0 : 1;
                }
            }
            catch { return 1; }
        }

        internal readonly Window window;
        readonly Button pick, action, stop, find;
        readonly TextBlock status, hint, source, search;
        readonly ComboBox room, audio;
        readonly TextBox guest;
        readonly PasswordBox code;
        readonly CheckBox match;
        readonly Image preview;
        readonly DispatcherTimer timer = new DispatcherTimer();
        Feed feed;
        Session session;
        byte[] shown;
        bool closed;

        T Get<T>(string name) { return (T)window.FindName(name); }

        internal Program()
        {
            using (Stream xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                window = (Window)XamlReader.Load(xaml);
            pick = Get<Button>("Pick");
            action = Get<Button>("Action");
            stop = Get<Button>("Stop");
            find = Get<Button>("Find");
            status = Get<TextBlock>("Status");
            hint = Get<TextBlock>("Hint");
            source = Get<TextBlock>("Source");
            search = Get<TextBlock>("SearchHint");
            room = Get<ComboBox>("Room");
            audio = Get<ComboBox>("Audio");
            audio.SelectionChanged += delegate {
                Get<TextBlock>("AudioStatus").Text = audio.SelectedIndex > 0 ?
                    "Private LAN   ·   PowerPoint audio selected" : "Private LAN   ·   Audio off";
            };
            RefreshAudio();
            window.MaxHeight = Math.Max(window.MinHeight, SystemParameters.WorkArea.Height);
            guest = Get<TextBox>("Guest");
            code = Get<PasswordBox>("Code");
            match = Get<CheckBox>("Match");
            match.Checked += delegate { action.IsEnabled = true; };
            match.Unchecked += delegate { action.IsEnabled = false; };
            preview = Get<Image>("Preview");
            pick.Click += ChooseShow;
            Get<Button>("Other").Click += Choose;
            action.Click += Request;
            find.Click += Search;
            stop.Click += delegate { Reset("Stopped. Nothing is being shared."); };
            window.Closed += delegate { closed = true; Reset(""); timer.Stop(); };
            timer.Interval = TimeSpan.FromMilliseconds(125);
            timer.Tick += delegate { Preview(); };
            timer.Start();
        }

        void RefreshAudio()
        {
            audio.Items.Clear();
            audio.Items.Add(new ComboBoxItem { Content = "Off" });
            audio.SelectedIndex = 0;
            try
            {
                foreach (int pid in PowerPointAudio.Running())
                    audio.Items.Add(new ComboBoxItem { Content = "PowerPoint · PID " + pid, Tag = pid });
            }
            catch { }
            audio.IsEnabled = audio.Items.Count > 1;
            audio.ToolTip = audio.IsEnabled ? "Select a process to include audio." :
                "Start PowerPoint before choosing the slideshow window. Audio requires Windows build 20348 or later.";
        }

        async void Search(object sender, RoutedEventArgs e)
        {
            find.IsEnabled = false;
            search.Text = "Searching your network…";
            try
            {
                string[] rooms = await Task.Run(() => Lan.Discover());
                string before = room.Text;
                room.Items.Clear();
                foreach (string ip in rooms) room.Items.Add(new ComboBoxItem { Content = "Phos · " + ip });
                room.Text = before;
                search.Text = rooms.Length == 0 ? "No rooms found. Enter the IP manually." : "Choose the address shown in Connect.";
                if (rooms.Length > 0 && session == null) room.IsDropDownOpen = true;
            }
            catch { search.Text = "Search unavailable. Enter the IP manually."; }
            finally { find.IsEnabled = true; }
        }

        void Reset(string message)
        {
            if (session != null) session.Stop = true;
            if (feed != null) feed.Stopped = true;
            if (session != null) audio.SelectedIndex = 0;
            session = null;
            feed = null;
            shown = null;
            preview.Source = null;
            Get<TextBlock>("Empty").Visibility = Visibility.Visible;
            source.Text = "No window selected";
            Get<StackPanel>("Details").IsEnabled = Get<StackPanel>("Selection").IsEnabled = true;
            action.IsEnabled = stop.IsEnabled = false;
            match.IsChecked = false;
            match.Visibility = Visibility.Collapsed;
            status.FontSize = 15;
            action.Content = "Request to present";
            status.Foreground = Brushes.Black;
            status.Text = message;
            hint.Text = "";
        }

        void ChooseShow(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu { PlacementTarget = pick,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, MinWidth = pick.ActualWidth };
            foreach (var show in CaptureSource.RunningShows())
            {
                var entry = new MenuItem { Header = new TextBlock { Text = show.ToString(),
                    MaxWidth = 580, TextTrimming = TextTrimming.CharacterEllipsis }, ToolTip = show.ToString() };
                entry.Click += delegate {
                    if (session != null || closed) return;
                    Reset("Checking the slideshow…");
                    try { StartPreview(show.Open()); }
                    catch { Reset("Cannot verify this show. Restore Slide Show in PowerPoint and choose again."); }
                };
                menu.Items.Add(entry);
            }
            if (menu.Items.Count == 0)
                menu.Items.Add(new MenuItem { Header = "Start or restore a PowerPoint slide show first.", IsEnabled = false });
            menu.IsOpen = true;
        }

        async void Choose(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(window, "This option cannot detect when a slideshow ends. A reused window may reveal editing or notes. A screen shares everything visible, including notifications.\n\nOpen the Windows picker anyway?",
                "No slideshow guard", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            Reset("Choose a window or screen carefully.");
            Get<StackPanel>("Selection").IsEnabled = false;
            try
            {
                var capture = await CaptureSource.PickAsync(new WindowInteropHelper(window).Handle);
                if (capture == null) { status.Text = "Selection cancelled."; return; }
                if (closed) { capture.Dispose(); return; }
                StartPreview(capture);
                source.Text = "Unguarded · " + source.Text;
                source.Foreground = Brushes.DarkRed;
            }
            catch { Reset("Capture unavailable. Restore the slideshow and try again on Windows 10 or 11."); }
            finally { Get<StackPanel>("Selection").IsEnabled = true; }
        }

        internal void StartPreview(CaptureSource capture)
        {
            if (audio.SelectedIndex == 0) RefreshAudio();
            source.Text = capture.Name;
            source.Foreground = Brushes.DarkSlateGray;
            feed = new Feed();
            feed.Start(capture);
            stop.IsEnabled = true;
            status.Text = "Opening local preview…";
        }

        internal void Preview()
        {
            if (feed == null) return;
            if (feed.Lost) { Reset("Slideshow unavailable. Choose the window again."); return; }
            byte[] data = feed.Latest;
            if (data == null || data == shown) return;
            try
            {
                using (var stream = new MemoryStream(data))
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.DecodePixelWidth = 720;
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                    preview.Source = image;
                }
                if (shown == null)
                {
                    Get<TextBlock>("Empty").Visibility = Visibility.Collapsed;
                    status.Text = "Local only · Check that notes and other windows are hidden.";
                    action.IsEnabled = true;
                }
                shown = data;
            }
            catch { Reset("Cannot preview this window. Choose another window."); }
        }

        void Update(string message)
        {
            if (message == "Audio unavailable")
            {
                Get<TextBlock>("AudioStatus").Text = "Audio unavailable · Video only";
                return;
            }
            if (message.StartsWith("Verify "))
            {
                hint.Text = "Stop if the fingerprints differ.";
                status.FontSize = 20;
                action.Content = "Send request";
                match.Visibility = Visibility.Visible;
            }
            else if (message == "First JPEG sent" || message == "First frame acknowledged") return;
            else hint.Text = message.Contains("Approved") || message == "LIVE" || message == "HELD" ||
                message == "BLACK" || message == "PREVIEW" ? "Sharing video. Return to PowerPoint to use your clicker." : "";
            status.Text = message;
            status.Foreground = new SolidColorBrush(message == "LIVE" ? Color.FromRgb(193,40,56) : Color.FromRgb(0,107,100));
        }

        async void Request(object sender, RoutedEventArgs e)
        {
            if (session != null)
            {
                if (match.IsChecked != true) return;
                match.Visibility = Visibility.Collapsed;
                status.FontSize = 15;
                action.IsEnabled = false;
                action.Content = "Requested";
                session.Confirmed = true;
                return;
            }
            string address = room.Text.Trim();
            if (address.StartsWith("Phos · ")) address = address.Substring(7);
            string name = guest.Text.Trim(), pin = code.Password;
            try
            {
                var endpoint = Lan.Parse(address, false);
                if (endpoint == null) { status.Text = "Check the room IP and use the same private Windows network as Phos."; return; }
                if (!Session.Valid(pin, name)) { status.Text = "Enter your name and the six-digit code."; return; }
                var current = feed;
                AudioFeed sound = audio.SelectedIndex > 0 ? new AudioFeed((int)((ComboBoxItem)audio.SelectedItem).Tag) : null;
                Session connection = null;
                connection = new Session(message => window.Dispatcher.BeginInvoke(new Action(delegate {
                    if (connection == session) Update(message);
                })));
                session = connection;
                code.Clear();
                Get<StackPanel>("Details").IsEnabled = Get<StackPanel>("Selection").IsEnabled = action.IsEnabled = false;
                status.Text = "Connecting to " + endpoint.Address + "…";
                string result = await Task.Run(() => connection.Run(endpoint, pin, name, current, false, sound));
                if (connection == session) Reset(result);
            }
            catch { Reset("Unable to connect. Check the room address and network."); }
        }
    }
}
