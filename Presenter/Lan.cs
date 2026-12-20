using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Phos.Presenter
{
    internal static class Lan
    {
        sealed class Adapter
        {
            internal IPAddress Address;
            internal uint Mask;
        }

        static uint Number(IPAddress address)
        {
            return (uint)IPAddress.NetworkToHostOrder(BitConverter.ToInt32(address.GetAddressBytes(), 0));
        }

        static bool Private(IPAddress address)
        {
            byte[] b = address.GetAddressBytes();
            return b.Length == 4 && (b[0] == 10 || b[0] == 172 && b[1] >= 16 && b[1] <= 31 ||
                b[0] == 192 && b[1] == 168);
        }

        static IEnumerable<Adapter> Adapters()
        {
            var trusted = new HashSet<int>();
            using (var query = new ManagementObjectSearcher(@"root\StandardCimv2",
                "SELECT InterfaceIndex,NetworkCategory FROM MSFT_NetConnectionProfile"))
            using (var profiles = query.Get())
            foreach (ManagementObject profile in profiles)
            using (profile)
            {
                int category = Convert.ToInt32(profile["NetworkCategory"]);
                if (category == 1 || category == 2) trusted.Add(Convert.ToInt32(profile["InterfaceIndex"]));
            }
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || !nic.Supports(NetworkInterfaceComponent.IPv4) ||
                    (nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                     nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211)) continue;
                var properties = nic.GetIPProperties();
                if (!trusted.Contains(properties.GetIPv4Properties().Index)) continue;
                foreach (UnicastIPAddressInformation ip in properties.UnicastAddresses)
                {
                    if (!Private(ip.Address) || ip.IPv4Mask == null) continue;
                    uint mask = Number(ip.IPv4Mask);
                    if (mask >= 0xff000000 && mask < 0xfffffffe)
                        yield return new Adapter { Address = ip.Address, Mask = mask };
                }
            }
        }

        internal static IPAddress Local(IPAddress remote)
        {
            if (remote.Equals(IPAddress.Loopback)) return remote;
            if (!Private(remote)) return null;
            uint target = Number(remote), best = 0;
            IPAddress selected = null;
            foreach (Adapter a in Adapters())
            {
                uint host = target & ~a.Mask;
                if (a.Mask > best && host != 0 && host != ~a.Mask &&
                    ((Number(a.Address) ^ target) & a.Mask) == 0)
                {
                    selected = a.Address;
                    best = a.Mask;
                }
            }
            return selected;
        }

        internal static IPEndPoint Parse(string input, bool test)
        {
            string[] parts = input.Trim().Split(':');
            IPAddress ip;
            ushort port = 48765;
            if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out ip) || ip.ToString() != parts[0] ||
                (parts.Length == 2 && (!ushort.TryParse(parts[1], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out port) || port == 0)) ||
                (test && !ip.Equals(IPAddress.Loopback)) || Local(ip) == null) return null;
            return new IPEndPoint(ip, port);
        }

        internal static string[] Discover()
        {
            var found = new SortedSet<string>();
            var clients = new List<UdpClient>();
            var interfaces = new Dictionary<UdpClient, Adapter>();
            byte[] probe = Encoding.ASCII.GetBytes("PHOS_DISCOVER_1");
            try
            {
                foreach (Adapter a in Adapters())
                {
                    try
                    {
                        var udp = new UdpClient(new IPEndPoint(a.Address, 0));
                        clients.Add(udp);
                        interfaces.Add(udp, a);
                        udp.EnableBroadcast = true;
                        udp.Send(probe, probe.Length, new IPEndPoint(IPAddress.Broadcast, 48766));
                    }
                    catch (SocketException) { }
                }
                Stopwatch watch = Stopwatch.StartNew();
                while (clients.Count > 0 && watch.ElapsedMilliseconds < 1800 && found.Count < 32)
                {
                    foreach (UdpClient udp in clients)
                    {
                        try
                        {
                            if (udp.Available == 0) continue;
                            IPEndPoint from = null;
                            byte[] data = udp.Receive(ref from);
                            Adapter nic = interfaces[udp];
                            if (Encoding.ASCII.GetString(data) == "PHOS_ROOM_1 48765" && Private(from.Address) &&
                                ((Number(nic.Address) ^ Number(from.Address)) & nic.Mask) == 0)
                                found.Add(from.Address.ToString());
                        }
                        catch (SocketException) { }
                    }
                    System.Threading.Thread.Sleep(20);
                }
                return new List<string>(found).ToArray();
            }
            finally { foreach (UdpClient udp in clients) udp.Close(); }
        }
    }
}
