using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Phos.Presenter
{
    internal sealed class Feed
    {
        internal volatile byte[] Latest;
        internal volatile bool Lost, Stopped;

        internal void Start(CaptureSource source)
        {
            Task.Factory.StartNew(delegate {
                try
                {
                    using (source)
                    {
                        Stopwatch clock = Stopwatch.StartNew();
                        while (!Stopped)
                        {
                            long start = clock.ElapsedMilliseconds;
                            byte[] frame = source.NextJpeg();
                            if (frame != null)
                            {
                                if (frame.Length == 0 || frame.Length > 4194304) throw new InvalidDataException();
                                Latest = frame;
                            }
                            else if (Latest == null && start > 12000) throw new TimeoutException();
                            Thread.Sleep(Math.Max(1, 34 - (int)(clock.ElapsedMilliseconds - start)));
                        }
                    }
                }
                catch { Lost = true; }
            }, TaskCreationOptions.LongRunning);
        }
    }

    internal sealed class Session
    {
        internal volatile bool Confirmed, Stop;
        volatile bool approved;
        int outstanding;
        readonly Action<string> report;
        static readonly UTF8Encoding Utf = new UTF8Encoding(false, true);
        static readonly byte[] Empty = new byte[0];

        internal Session(Action<string> status) { report = status; }

        internal static bool Valid(string code, string name)
        {
            if (code.Length != 6 || name.Trim().Length == 0 || name.Length > 48) return false;
            foreach (char c in code) if (c < '0' || c > '9') return false;
            foreach (char c in name) if (char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) return false;
            try { Utf.GetByteCount(name); return true; }
            catch (EncoderFallbackException) { return false; }
        }

        static void Send(Stream stream, char type, byte[] data)
        {
            int n = data.Length;
            stream.Write(new byte[] { (byte)type, (byte)n, (byte)(n >> 8), (byte)(n >> 16), (byte)(n >> 24) }, 0, 5);
            if (n > 0) stream.Write(data, 0, n);
        }

        string Read(Stream stream)
        {
            bool waiting = false, acknowledged = false;
            var reader = new BinaryReader(stream);
            while (true)
            {
                char type = (char)reader.ReadByte();
                int size = reader.ReadInt32();
                if (size < 0 || size > 4194304 || (size != 0 && type != 'S' && type != 'X'))
                    throw new InvalidDataException();
                byte[] data = reader.ReadBytes(size);
                if (data.Length != size) throw new EndOfStreamException();
                if (type == 'X') return approved ? "Session ended by Phos." : "Request declined or expired. Ask for a new code.";
                if (type == 'W' && !waiting)
                {
                    waiting = true;
                    report("Waiting for operator approval…");
                }
                else if (type == 'A' && waiting && !approved)
                {
                    report("Approved · Sharing with Phos");
                    approved = true;
                }
                else if (type == 'K' && approved)
                {
                    if (Interlocked.Decrement(ref outstanding) < 0) throw new InvalidDataException();
                    if (!acknowledged) { report("First frame acknowledged"); acknowledged = true; }
                }
                else if (type == 'S' && approved)
                {
                    string state = Utf.GetString(data);
                    if (state != "PREVIEW" && state != "LIVE" && state != "HELD" && state != "BLACK")
                        throw new InvalidDataException();
                    report(state);
                }
                else throw new InvalidDataException();
            }
        }

        internal string Run(IPEndPoint endpoint, string pin, string name, Feed feed, bool synthetic, AudioFeed audio = null)
        {
            try
            {
                IPAddress local = Lan.Local(endpoint.Address);
                if (local == null || (synthetic && (!endpoint.Address.Equals(IPAddress.Loopback) || audio != null)) || !Valid(pin, name))
                    return "Check the room address, name and six-digit code.";
                using (var tcp = new TcpClient(new IPEndPoint(local, 0)))
                {
                    tcp.NoDelay = true;
                    tcp.SendTimeout = 3500;
                    tcp.ReceiveTimeout = 7000;
                    var connect = tcp.BeginConnect(endpoint.Address, endpoint.Port, null, null);
                    using (var handle = connect.AsyncWaitHandle)
                        if (!handle.WaitOne(6000)) return "Room unavailable. Check the address and Wi-Fi.";
                    tcp.EndConnect(connect);
                    // The user authenticates this connection by comparing its certificate before any application write.
                    using (var ssl = new SslStream(tcp.GetStream(), false, (s, cert, chain, errors) => cert != null))
                    {
                        ssl.AuthenticateAsClient(endpoint.Address.ToString(), null, SslProtocols.Tls12, false);
                        ssl.ReadTimeout = Timeout.Infinite;
                        string hex;
                        using (var hash = SHA256.Create())
                            hex = BitConverter.ToString(hash.ComputeHash(ssl.RemoteCertificate.GetRawCertData()), 0, 6).Replace("-", "");
                        report("Verify " + hex.Insert(8, "-").Insert(4, "-"));
                        Stopwatch timer = Stopwatch.StartNew();
                        while (!synthetic && !Confirmed)
                        {
                            if (Stop || feed.Lost || feed.Stopped) return "Stopped.";
                            if (timer.ElapsedMilliseconds >= 59000) return "Verification expired. Request again.";
                            Thread.Sleep(25);
                        }
                        if (Stop || feed.Lost || feed.Stopped || !local.Equals(Lan.Local(endpoint.Address))) return "Stopped.";
                        report("Fingerprint confirmed · Request sent");
                        Send(ssl, 'P', Utf.GetBytes(pin + "\n" + name));
                        Task<string> reader = Task.Run(() => Read(ssl));
                        reader.ContinueWith(t => { var observed = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                        timer.Restart();
                        long checkedAt = 0, written = 0, video = -100;
                        byte[] last = null;
                        bool audioStarted = false, audioFailed = false;
                        while (!reader.IsCompleted)
                        {
                            long now = timer.ElapsedMilliseconds;
                            bool check = now - checkedAt >= 1000;
                            if (check) checkedAt = now;
                            if (Stop || feed.Lost || feed.Stopped || (!approved && now > 120000) ||
                                (check && !local.Equals(Lan.Local(endpoint.Address))))
                            {
                                Send(ssl, 'X', Empty);
                                return feed.Lost ? "Slideshow unavailable. Choose a window again." :
                                    Stop ? "Stopped." : "Network changed or request expired. Reconnect.";
                            }
                            if (approved)
                            {
                                if (audio != null)
                                {
                                    if (!audioStarted) { audio.Start(); audioStarted = true; }
                                    if (audio.Failed && !audioFailed)
                                    {
                                        audioFailed = true;
                                        report("Audio unavailable");
                                    }
                                    byte[] pcm = audio.Take();
                                    if (pcm != null) Send(ssl, 'B', pcm);
                                }
                                byte[] next = feed.Latest;
                                if (next != null && next != last && now - video >= 34 && Volatile.Read(ref outstanding) < 2)
                                {
                                    Interlocked.Increment(ref outstanding);
                                    Send(ssl, 'J', next);
                                    if (last == null) report("First JPEG sent");
                                    last = next;
                                    written = video = now;
                                }
                                else if (now - written >= 950)
                                {
                                    Send(ssl, 'H', Empty);
                                    written = now;
                                }
                            }
                            Thread.Sleep(5);
                        }
                        return reader.GetAwaiter().GetResult();
                    }
                }
            }
            catch (Exception) { return "Connection failed or lost. Check Phos and your private network."; }
            finally { if (audio != null) audio.Stopped = true; }
        }
    }
}
