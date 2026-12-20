using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;

namespace Phos
{
    internal sealed class RoomAdapter
    {
        internal IPAddress Address, Mask;
        internal string Name;
        internal bool LocalTest { get { return Address.Equals(IPAddress.Loopback); } }
        internal static RoomAdapter Test()
        {
            return new RoomAdapter { Address=IPAddress.Loopback, Mask=IPAddress.Parse("255.0.0.0"), Name="This computer" };
        }
        static bool Private(IPAddress address)
        {
            byte[] b=address.GetAddressBytes();
            return b.Length==4 && (b[0]==10 || b[0]==172 && b[1]>=16 && b[1]<=31 || b[0]==192 && b[1]==168);
        }
        internal bool Accepts(IPAddress address)
        {
            if(LocalTest) return address.Equals(IPAddress.Loopback);
            if(!Private(address)) return false;
            byte[] a=Address.GetAddressBytes(), b=address.GetAddressBytes(), m=Mask.GetAddressBytes();
            for(int i=0;i<4;i++) if((a[i]&m[i])!=(b[i]&m[i])) return false;
            return true;
        }

        // Fail closed if Windows network classification cannot be read.
        internal static List<RoomAdapter> Available()
        {
            var result=new List<RoomAdapter>();
            try
            {
                var ids=new HashSet<int>();
                using(var query=new System.Management.ManagementObjectSearcher(@"root\StandardCimv2",
                    "SELECT InterfaceIndex,NetworkCategory FROM MSFT_NetConnectionProfile"))
                using(var profiles=query.Get())
                    foreach(System.Management.ManagementObject p in profiles)
                    {
                        int category=Convert.ToInt32(p["NetworkCategory"]);
                        if(category==1 || category==2) ids.Add(Convert.ToInt32(p["InterfaceIndex"]));
                    }
                foreach(var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if(nic.OperationalStatus!=OperationalStatus.Up || !nic.Supports(NetworkInterfaceComponent.IPv4)) continue;
                    if(nic.NetworkInterfaceType!=NetworkInterfaceType.Ethernet && nic.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211) continue;
                    if(!ids.Contains(nic.GetIPProperties().GetIPv4Properties().Index)) continue;
                    foreach(var ip in nic.GetIPProperties().UnicastAddresses)
                        if(Private(ip.Address) && ip.IPv4Mask!=null && ip.IPv4Mask.GetAddressBytes()[0]==255)
                            result.Add(new RoomAdapter { Name=nic.Name, Address=ip.Address, Mask=ip.IPv4Mask });
                }
            }
            catch(Exception e) { Log.Write(e); }
            result.Add(Test());
            return result;
        }
    }

    // One invitation and at most one authenticated guest. The WPF thread
    // samples the latest immutable frame. It never waits for socket I/O.
    internal sealed class ConnectRoom : IDisposable
    {
        internal readonly RoomAdapter Adapter;
        internal readonly int Port;
        internal readonly string Code;
        internal volatile string Fingerprint="", Guest="", Reason="", State="Starting";
        internal volatile bool Discovery;
        internal volatile BitmapSource Frame;
        internal volatile int Frames;
        internal volatile string Status="PREVIEW";
        internal volatile bool Accepted;
        volatile bool closed;
        volatile TcpListener listener;
        volatile TcpClient peer;
        volatile SslStream authorized;
        readonly object writer=new object();
        Timer networkTimer;
        int checking;
        volatile UdpClient discovery;
        readonly Stopwatch lifetime=new Stopwatch();
        readonly object gate=new object();
        internal int Remaining { get { return Math.Max(0,120-(int)lifetime.Elapsed.TotalSeconds); } }
        internal ConnectRoom(RoomAdapter adapter,int port=48765)
        {
            Adapter=adapter; Port=port;
            using(var rng=RandomNumberGenerator.Create())
            {
                var b=new byte[4];
                uint n;
                do { rng.GetBytes(b); n=BitConverter.ToUInt32(b,0); } while(n>=4294000000U);
                Code=(n%1000000).ToString("D6");
            }
        }

        internal void Start()
        {
            if(!Adapter.LocalTest)
            {
                networkTimer=new Timer(CheckNetwork,null,5000,5000);
                NetworkChange.NetworkAddressChanged+=AddressChanged;
                NetworkChange.NetworkAvailabilityChanged+=AvailabilityChanged;
            }
            new Thread(Run) { IsBackground=true,Name="Phos Connect" }.Start();
        }
        void CheckNetwork(object unused)
        {
            if(closed || Interlocked.Exchange(ref checking,1)!=0) return;
            try
            {
                if(!RoomAdapter.Available().Any(a=>a.Address.Equals(Adapter.Address) && a.Mask.Equals(Adapter.Mask)))
                    End("Private network unavailable. Start a new invitation.");
            }
            finally { Interlocked.Exchange(ref checking,0); }
        }
        void AddressChanged(object o,EventArgs e){ End("Network changed. Start a new invitation."); }
        void AvailabilityChanged(object o,NetworkAvailabilityEventArgs e){ AddressChanged(o,e); }
        internal void Approve()
        {
            if(State=="Request" && Remaining>0) Accepted=true;
        }
        internal void End(string reason)
        {
            lock(gate)
            {
                if(closed) return;
                closed=true; Reason=reason; State="Ended"; Frame=null;
            }
            if(networkTimer!=null) networkTimer.Dispose();
            Sound.Dispose();
            if(!Adapter.LocalTest)
            {
                NetworkChange.NetworkAddressChanged-=AddressChanged;
                NetworkChange.NetworkAvailabilityChanged-=AvailabilityChanged;
            }
            try { if(listener!=null) listener.Stop(); } catch {}
            try { if(discovery!=null) discovery.Close(); } catch {}
            var client=peer;
            var stream=authorized;
            if(stream!=null && client!=null)
            {
                ThreadPool.QueueUserWorkItem(unused=>{
                    try { Send(stream,'X',"Session ended."); } catch {}
                    try { client.Close(); } catch {}
                });
            }
            else try { if(client!=null) client.Close(); } catch {}
        }
        public void Dispose(){ End("Session closed."); }
        void Phase(string phase)
        {
            lock(gate)
            {
                if(closed) throw new OperationCanceledException();
                State=phase;
            }
        }
        void Discover()
        {
            try
            {
                using(var udp=new UdpClient(AddressFamily.InterNetwork))
                {
                    udp.ExclusiveAddressUse=true;
                    udp.Client.Bind(new IPEndPoint(Adapter.Address,48766));
                    discovery=udp;
                    Discovery=true;
                    var answer=Encoding.ASCII.GetBytes("PHOS_ROOM_1 "+Port);
                    while(!closed && State=="Waiting")
                    {
                        var endpoint=new IPEndPoint(IPAddress.Any,0);
                        var data=udp.Receive(ref endpoint);
                        if(!closed && State=="Waiting" && Adapter.Accepts(endpoint.Address) &&
                            data.Length==15 && Encoding.ASCII.GetString(data)=="PHOS_DISCOVER_1")
                        {
                            udp.Send(answer,answer.Length,endpoint);
                            Thread.Sleep(50);
                        }
                    }
                }
            }
            catch(SocketException) {}
            catch(ObjectDisposedException) {}
            finally { Discovery=false; }
        }

        static X509Certificate2 NewIdentity()
        {
            using(var key=new RSACng(2048))
            {
                var request=new CertificateRequest("CN=Phos LAN",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                var now=DateTimeOffset.UtcNow;
                using(var cert=request.CreateSelfSigned(now.AddMinutes(-5),now.AddHours(12)))
                    return new X509Certificate2(cert.Export(X509ContentType.Pfx));
            }
        }
        void Run()
        {
            try
            {
                using(var cert=NewIdentity())
                using(var hash=SHA256.Create())
                {
                    string hex=BitConverter.ToString(hash.ComputeHash(cert.RawData),0,6).Replace("-","");
                    Fingerprint=hex.Insert(8,"-").Insert(4,"-");
                    listener=new TcpListener(Adapter.Address,Port);
                    listener.ExclusiveAddressUse=true;
                    listener.Start(2);
                    lifetime.Start();
                    Phase("Waiting");
                    if(!Adapter.LocalTest) new Thread(Discover){ IsBackground=true }.Start();
                    int attempts=0;
                    while(!closed && Remaining>0)
                    {
                        if(!listener.Pending()){ Thread.Sleep(60); continue; }
                        using(var client=listener.AcceptTcpClient())
                        {
                            peer=client;
                            if(closed || !Adapter.Accepts(((IPEndPoint)client.Client.RemoteEndPoint).Address)) continue;
                            client.NoDelay=true;
                            client.ReceiveTimeout=10000;
                            client.SendTimeout=2500;
                            try
                            {
                                using(var tls=new SslStream(client.GetStream(),false))
                                {
                                    tls.AuthenticateAsServer(cert,false,SslProtocols.Tls12,false);
                                    client.ReceiveTimeout=60000;
                                    string name=ReadPair(tls);
                                    if(closed || Remaining==0) break;
                                    if(name==null) { Send(tls,'X',"Pairing failed."); throw new InvalidDataException(); }
                                    authorized=tls;
                                    Guest=name;
                                    Phase("Request");
                                    listener.Stop();
                                    if(discovery!=null) discovery.Close();
                                    Send(tls,'W',"");
                                    while(!closed && !Accepted && Remaining>0) Thread.Sleep(40);
                                    if(closed || !Accepted || Remaining==0)
                                    {
                                        Send(tls,'X',"Invitation ended.");
                                        break;
                                    }
                                    client.ReceiveTimeout=5000;
                                    LastPacket=Environment.TickCount;
                                    Phase("Connected");
                                    Send(tls,'A',"");
                                    Receive(tls);
                                    break;
                                }
                            }
                            catch(Exception)
                            {
                                if(closed || Guest!="") break;
                                if(++attempts>=5) { End("Too many failed requests. Create a new invitation."); return; }
                                Thread.Sleep(350);
                            }
                        }
                    }
                }
            }
            catch(Exception e)
            {
                if(!closed) { Log.Write(e); End("Could not open Connect. Check the network and port, then try again."); }
            }
            finally
            {
                End(Accepted ? "Presenter disconnected." : "Invitation expired. Create a new code.");
                try { if(listener!=null) listener.Stop(); } catch {}
            }
        }

        static byte[] Read(Stream s,int count)
        {
            var data=new byte[count];
            int position=0;
            while(position<count)
            {
                int n=s.Read(data,position,count-position);
                if(n<=0) throw new EndOfStreamException();
                position+=n;
            }
            return data;
        }
        void Send(Stream s,char type,string text)
        {
            byte[] payload=Encoding.UTF8.GetBytes(text);
            byte[] msg=new byte[5+payload.Length];
            msg[0]=(byte)type;
            Buffer.BlockCopy(BitConverter.GetBytes(payload.Length),0,msg,1,4);
            Buffer.BlockCopy(payload,0,msg,5,payload.Length);
            lock(writer)
            {
                if(closed && type!='X') return;
                s.Write(msg,0,msg.Length);
            }
        }
        string ReadPair(Stream stream)
        {
            byte[] header=Read(stream,5);
            int size=BitConverter.ToInt32(header,1);
            if(header[0]!='P' || size<8 || size>200) return null;
            string payload=new UTF8Encoding(false,true).GetString(Read(stream,size));
            if(!payload.StartsWith(Code+"\n",StringComparison.Ordinal)) return null;
            string name=payload.Substring(7).Trim();
            if(name.Length==0 || name.Length>48 || name.Any(c=>char.IsControl(c) || char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)) return null;
            return name;
        }
        internal volatile bool HasAudio;
        internal readonly ConnectSound Sound=new ConnectSound();
        internal volatile int LastPacket;
        internal void Watch()
        {
            if(lifetime.Elapsed.TotalHours>=8) End("Session duration reached. Start a new invitation.");
            else if(State=="Connected" && unchecked(Environment.TickCount-LastPacket)>5000)
                End("Connection lost. Output protected.");
            else if((State=="Waiting" || State=="Request") && Remaining==0)
                End("Invitation expired. Create a new code.");
        }
        internal static BitmapSource Decode(byte[] bytes)
        {
            if(bytes.Length<4 || bytes[0]!=255 || bytes[1]!=216) throw new InvalidDataException();
            using(var mem=new MemoryStream(bytes,false))
            {
                var decoder=new JpegBitmapDecoder(mem,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnDemand);
                var raw=decoder.Frames[0];
                int w=raw.PixelWidth,h=raw.PixelHeight;
                if(w<1 || h<1 || w>1920 || h>1920 || w*h>2073600) throw new InvalidDataException();
                // Detach the frame from the network buffer before posting to WPF.
                var frame=new WriteableBitmap(raw);
                frame.Freeze();
                return frame;
            }
        }
        void Receive(SslStream stream)
        {
            string reported=null;
            while(!closed)
            {
                string current=Status;
                if(reported!=current) { Send(stream,'S',current); reported=current; }
                byte[] header=Read(stream,5);
                int length=BitConverter.ToInt32(header,1);
                char type=(char)header[0];
                if(type=='X') return;
                if(type=='J' && length>=4 && length<=4194304)
                {
                    var frame=Decode(Read(stream,length));
                    if(closed) return;
                    Frame=frame;
                    Frames++;
                    Send(stream,'K',"");
                }
                else if(type=='B' && length>0 && length<=19200 && length%4==0)
                {
                    var packet=Read(stream,length);
                    HasAudio=true;
                    if(!closed) Sound.Push(packet);
                }
                else if(type!='H' || length!=0) throw new InvalidDataException();
                LastPacket=Environment.TickCount;
            }
        }
    }
}