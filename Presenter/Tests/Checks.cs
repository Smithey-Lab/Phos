using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Phos.Presenter
{
    static class Tests
    {
        static void Check(bool pass, string name)
        {
            if (!pass) throw new Exception(name);
            Console.WriteLine("PASS " + name);
        }

        static byte[] Receive(Stream stream, char expected)
        {
            var r = new BinaryReader(stream);
            int kind = r.ReadByte();
            if (kind != expected) throw new Exception("Expected " + expected + ", saw " + (char)kind);
            int length = r.ReadInt32();
            if (length < 0 || length > 4194304) throw new Exception("length");
            byte[] data = r.ReadBytes(length);
            if (data.Length != length) throw new Exception("short read");
            return data;
        }

        static void Send(Stream stream, char kind, string body = "")
        {
            var w = new BinaryWriter(stream);
            w.Write((byte)kind);
            w.Write(body.Length);
            w.Write(Encoding.ASCII.GetBytes(body));
        }

        sealed class SyntheticAudio : AudioFeed
        {
            internal SyntheticAudio() : base(0) {}
            internal volatile bool Started;
            internal override void Start() { Started = true; Push(new byte[3840]); }
        }

        static void Exercise(X509Certificate2 cert, int mode)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var address = (IPEndPoint)listener.LocalEndpoint;
            var feed = new Feed();
            var sound = new SyntheticAudio();
            var ready = new ManualResetEventSlim();
            string fingerprint = "";
            var session = new Session(s => {
                if (s.StartsWith("Verify ")) { fingerprint = s; ready.Set(); }
            });
            Process cli = null;
            Task<string> task = null;
            string log = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Guid.NewGuid() + ".log.txt");
            try
            {
                if (mode == 0)
                {
                    string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PhosPresenter.exe");
                    cli = Process.Start(new ProcessStartInfo(exe, "--synthetic-test " + address + " 001234 \"" + log + "\"") {
                        UseShellExecute = false, CreateNoWindow = true });
                }
                else
                {
                    feed.Start(CaptureSource.Synthetic());
                    task = Task.Run(() => session.Run(address, "001234", "Synthetic Presenter", feed, false, sound));
                }

                var accept = listener.AcceptTcpClientAsync();
                if (!accept.Wait(7000)) throw new TimeoutException();
                using (var client = accept.Result)
                using (var stream = new SslStream(client.GetStream()))
                {
                    stream.ReadTimeout = 6000;
                    stream.AuthenticateAsServer(cert, false, SslProtocols.Tls12, false);
                    if (mode != 0)
                    {
                        using (var sha = SHA256.Create())
                        {
                            string hex = BitConverter.ToString(sha.ComputeHash(cert.RawData), 0, 6).Replace("-", "");
                            Check(ready.Wait(4000) && fingerprint == "Verify " + hex.Insert(8,"-").Insert(4,"-"), "fingerprint");
                        }
                        Thread.Sleep(150);
                        Check(client.Available == 0, "silent before confirmation");
                        session.Confirmed = true;
                    }
                    Check(Encoding.UTF8.GetString(Receive(stream,'P')) == "001234\nSynthetic Presenter", "pairing and leading zeros");
                    Send(stream,'W');
                    Thread.Sleep(250);
                    Check(client.Available == 0 && !sound.Started, "silent before approval");
                    if (mode == 1) Send(stream,'X',"Denied");
                    else if (mode == 3) stream.Write(new byte[] {65,255,255,255,255},0,5);
                    else
                    {
                        Send(stream,'A');
                        Send(stream,'S',"PREVIEW");
                        if (mode == 2) Check(Receive(stream,'B').Length == 3840, "approved PCM");
                        byte[] a = Receive(stream,'J'), b = Receive(stream,'J');
                        using (var img = System.Drawing.Image.FromStream(new MemoryStream(a)))
                            Check(img.Width <= 1920 && img.Height <= 1080 && !a.SequenceEqual(b), "moving JPEG");
                        Check(Receive(stream,'H').Length == 0, "two-frame limit and heartbeat");
                        Send(stream,'K');
                        Send(stream,'S',"LIVE");
                        Check(Receive(stream,'J').Length > 0, "resumes after K");
                        if (mode == 0) Send(stream,'X');
                        else { feed.Lost = true; Check(Receive(stream,'X').Length == 0, "source loss ends session"); }
                    }
                    if (cli != null)
                        Check(cli.WaitForExit(6000) && cli.ExitCode == 0 && File.ReadAllText(log).Contains("LIVE"), "CLI disconnect and status");
                    else Check(task.Wait(5000) && task.Result.Contains(mode == 1 ? "declined" : mode == 2 ? "unavailable" : "failed"), "session termination");
                }
            }
            finally
            {
                session.Stop = feed.Stopped = true;
                listener.Stop();
                if (cli != null) cli.Dispose();
                if (File.Exists(log)) File.Delete(log);
            }
        }

        static void WaitFor(Func<bool> ready)
        {
            var clock = Stopwatch.StartNew();
            while (!ready() && clock.ElapsedMilliseconds < 6000)
            {
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => {}));
                Thread.Sleep(10);
            }
            if (!ready()) throw new TimeoutException("UI did not reach expected state.");
        }

        static void UiSession(Program ui, X509Certificate2 certificate)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var room = (ComboBox)ui.window.FindName("Room");
                room.Text = "Phos · " + listener.LocalEndpoint;
                ((TextBox)ui.window.FindName("Guest")).Text = "Visitor";
                ((PasswordBox)ui.window.FindName("Code")).Password = "000123";
                var button = (Button)ui.window.FindName("Action");
                var match = (CheckBox)ui.window.FindName("Match");
                Action request = () => button.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                var incoming = listener.AcceptTcpClientAsync();
                request();
                WaitFor(() => incoming.IsCompleted);
                using (var client = incoming.Result)
                using (var stream = new SslStream(client.GetStream()))
                {
                    stream.ReadTimeout = 5000;
                    stream.AuthenticateAsServer(certificate, false, SslProtocols.Tls12, false);
                    WaitFor(() => match.Visibility == System.Windows.Visibility.Visible);
                    request();
                    Thread.Sleep(120);
                    Check(!button.IsEnabled && client.Available == 0, "repeat click cannot bypass verification");
                    match.IsChecked = true;
                    Check(button.IsEnabled, "confirmation enables request");
                    request();
                    Check(Encoding.UTF8.GetString(Receive(stream,'P')) == "000123\nVisitor", "WPF pair");
                    Send(stream,'W');
                    Send(stream,'A');
                    Send(stream,'S',"LIVE");
                    Receive(stream,'J');
                    WaitFor(() => ((TextBlock)ui.window.FindName("Status")).Text == "LIVE");
                    ((Button)ui.window.FindName("Stop")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                    var reader = new BinaryReader(stream);
                    for (int i=0; i<4; i++)
                    {
                        char kind = (char)reader.ReadByte();
                        reader.ReadBytes(reader.ReadInt32());
                        if (kind == 'X')
                        {
                            Check(((Image)ui.window.FindName("Preview")).Source == null, "stop closes and clears preview");
                            return;
                        }
                    }
                    throw new Exception("Missing X");
                }
            }
            finally { listener.Stop(); }
        }

        [STAThread]
        static int Main()
        {
            try
            {
                foreach (string invalid in new [] { "example.org", "8.8.8.8", "127.1", "127.0.0.1:0", "::1", "10.1.2.3", "127.0.0.1:65536" })
                    Check(Lan.Parse(invalid, true) == null, "reject " + invalid);
                // Enumerate Windows profiles locally. No packets are sent.
                var local = Lan.Local(IPAddress.Parse("192.168.2.1"));
                Check(local == null || local.AddressFamily == AddressFamily.InterNetwork, "WMI adapter lookup");
                Check(!Session.Valid("12345a", "Guest") && !Session.Valid("012345","\nName"), "bad request");
                var ui = new Program();
                Func<string,string,string,bool> eligible = CaptureSource.SlideShow.Eligible;
                Check(eligible("POWERPNT","PPTFrameClass","PowerPoint Slide Show - [Test]") &&
                    eligible("powerpnt","screenClass",""), "windowed and full screen show signatures");
                Check(eligible("POWERPNT","PPTFrameClass","PowerPoint Slide Show  -  Presentation1 - PowerPoint"),
                    "Office 16 windowed title with double spaces and product suffix");
                Check(!eligible("POWERPNT","PPTFrameClass","Presentation1 - PowerPoint") &&
                    !eligible("POWERPNT","PPTFrameClass","PowerPoint Slide Show - Presenter View - PowerPoint") &&
                    !eligible("POWERPNT","podiumClass","PowerPoint Slide Show - [Test]") &&
                    !eligible("Other","screenClass","PowerPoint Slide Show"), "exclude editing, presenter view and other processes");
                bool rejected = false;
                try { using (CaptureSource.FromSlideShow(IntPtr.Zero)) {} }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected, "reject missing window before capture");
                Check(((ComboBox)ui.window.FindName("Audio")).SelectedIndex == 0, "audio off by default");
                ui.StartPreview(CaptureSource.Synthetic());
                Thread.Sleep(550);
                ui.Preview();
                Check(((Image)ui.window.FindName("Preview")).Source != null, "embedded WPF preview");
                var content = (System.Windows.FrameworkElement)ui.window.Content;
                content.Measure(new System.Windows.Size(902, 680));
                content.Arrange(new System.Windows.Rect(0, 0, 902, 680));
                content.UpdateLayout();
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(902, 680, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var path = File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SyntheticPreview.png"))) encoder.Save(path);
                using (var key = new RSACng(2048))
                {
                    var request = new CertificateRequest("CN=localhost",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                    var now = DateTimeOffset.UtcNow;
                    using (var cert = request.CreateSelfSigned(now.AddMinutes(-1),now.AddHours(1)))
                    using (var copy = new X509Certificate2(cert.Export(X509ContentType.Pfx)))
                    {
                        UiSession(ui,copy);
                        ui.window.Close();
                        for (int i=0;i<4;i++) Exercise(copy,i);
                    }
                }
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
