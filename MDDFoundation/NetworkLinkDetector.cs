using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace MDDFoundation
{
    public enum NetworkLinkKind
    {
        Unknown,
        Lan,
        Remote
    }

    /// <summary>How this machine reaches a network share's host.</summary>
    public sealed class NetworkLinkInfo
    {
        public NetworkLinkKind Kind { get; set; }
        public string Host { get; set; }
        public IPAddress Address { get; set; }
        public string InterfaceName { get; set; }
        public bool OnLink { get; set; }
        public bool VpnInterface { get; set; }
        public long? RoundTripMs { get; set; }
        public string Reason { get; set; }
        public DateTime DetectedAt { get; set; }

        public string KindText =>
            Kind == NetworkLinkKind.Lan ? "LAN"
            : Kind == NetworkLinkKind.Remote ? "remote/VPN"
            : "unknown";

        public string Describe() =>
            $"{KindText} - {Host}" +
            (Address != null ? $" ({Address})" : "") +
            (string.IsNullOrWhiteSpace(InterfaceName) ? "" : $" via {InterfaceName}") +
            (RoundTripMs.HasValue ? $", ping {RoundTripMs.Value} ms" : ", no ping reply") +
            $", on-link={OnLink}, vpn-adapter={VpnInterface}; {Reason}";
    }

    /// <summary>
    /// Decides whether a UNC share's host is on the local network or reached remotely (VPN or
    /// routed). LAN means the route does not use a VPN/tunnel adapter and either the host is on a
    /// local subnet with a LAN-fast (or absent) ping, or a routed host answers LAN-fast.
    /// Originally VideoPlayer's NasLinkDetector; callers decide how to cache or act on the answer.
    /// </summary>
    public static class NetworkLinkDetector
    {
        public const int LanRoundTripLimitMs = 5;
        public const int CloseRoundTripLimitMs = 2;

        private static readonly string[] VpnAdapterHints =
        {
            "vpn", "wireguard", "wintun", "openvpn", "tap-windows", "anyconnect", "cisco",
            "fortinet", "forticlient", "globalprotect", "pangp", "tailscale", "zerotier",
            "sstp", "l2tp", "ikev2", "pptp", "nordlynx", "proton"
        };

        [DllImport("iphlpapi.dll")]
        private static extern int GetBestInterface(uint destAddr, out uint bestIfIndex);

        /// <summary>Never throws; failures are reported as <see cref="NetworkLinkKind.Unknown"/> with a reason.</summary>
        public static NetworkLinkInfo Detect(string uncPath)
        {
            var info = new NetworkLinkInfo { Kind = NetworkLinkKind.Unknown, DetectedAt = DateTime.Now };
            try
            {
                info.Host = GetHost(uncPath);
                if (string.IsNullOrWhiteSpace(info.Host))
                {
                    info.Reason = $"'{uncPath}' is not a UNC path";
                    return info;
                }

                info.Address = Dns.GetHostAddresses(info.Host)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (info.Address == null)
                {
                    info.Reason = "no IPv4 address";
                    return info;
                }

                var nic = FindRouteInterface(info.Address);
                if (nic != null)
                {
                    info.InterfaceName = nic.Name;
                    info.VpnInterface = IsVpnAdapter(nic);
                    info.OnLink = IsOnLink(nic, info.Address);
                }

                info.RoundTripMs = MeasureRoundTrip(info.Address);

                if (info.VpnInterface)
                {
                    info.Kind = NetworkLinkKind.Remote;
                    info.Reason = "route uses a VPN/tunnel adapter";
                }
                else if (info.OnLink && (!info.RoundTripMs.HasValue || info.RoundTripMs.Value <= LanRoundTripLimitMs))
                {
                    info.Kind = NetworkLinkKind.Lan;
                    info.Reason = "host is on the local subnet";
                }
                else if (info.RoundTripMs.HasValue && info.RoundTripMs.Value <= CloseRoundTripLimitMs)
                {
                    info.Kind = NetworkLinkKind.Lan;
                    info.Reason = "routed, but round trip is LAN-fast";
                }
                else
                {
                    info.Kind = NetworkLinkKind.Remote;
                    info.Reason = nic == null ? "no route interface found" : "host is not on a local subnet";
                }
            }
            catch (Exception ex)
            {
                info.Kind = NetworkLinkKind.Unknown;
                info.Reason = "detection failed: " + ex.Message;
            }
            return info;
        }

        public static string GetHost(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.StartsWith(@"\\", StringComparison.Ordinal))
                return null;
            var rest = path.Substring(2);
            int slash = rest.IndexOf('\\');
            return slash < 0 ? rest : rest.Substring(0, slash);
        }

        private static NetworkInterface FindRouteInterface(IPAddress address)
        {
            uint destination = BitConverter.ToUInt32(address.GetAddressBytes(), 0);
            if (GetBestInterface(destination, out uint index) != 0)
                return null;

            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (!nic.Supports(NetworkInterfaceComponent.IPv4)) continue;
                    var v4 = nic.GetIPProperties().GetIPv4Properties();
                    if (v4 != null && v4.Index == index) return nic;
                }
                catch (NetworkInformationException)
                {
                }
            }
            return null;
        }

        private static bool IsVpnAdapter(NetworkInterface nic)
        {
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Ppp ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
            {
                return true;
            }

            string text = ((nic.Name ?? "") + " " + (nic.Description ?? "")).ToLowerInvariant();
            return VpnAdapterHints.Any(text.Contains);
        }

        private static bool IsOnLink(NetworkInterface nic, IPAddress target)
        {
            var targetBytes = target.GetAddressBytes();
            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask == null)
                    continue;
                var mask = unicast.IPv4Mask.GetAddressBytes();
                if (mask.All(b => b == 0)) continue;
                var local = unicast.Address.GetAddressBytes();
                bool same = true;
                for (int i = 0; i < 4; i++)
                {
                    if ((local[i] & mask[i]) != (targetBytes[i] & mask[i]))
                    {
                        same = false;
                        break;
                    }
                }
                if (same) return true;
            }
            return false;
        }

        private static long? MeasureRoundTrip(IPAddress address)
        {
            long? best = null;
            using (var ping = new Ping())
            {
                for (int i = 0; i < 3; i++)
                {
                    try
                    {
                        var reply = ping.Send(address, 1000);
                        if (reply != null && reply.Status == IPStatus.Success &&
                            (!best.HasValue || reply.RoundtripTime < best.Value))
                        {
                            best = reply.RoundtripTime;
                        }
                    }
                    catch (PingException)
                    {
                    }
                }
            }
            return best;
        }
    }
}
