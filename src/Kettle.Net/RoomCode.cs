using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Kettle.Net
{
    /// <summary>
    /// Short room codes for direct (LAN / port-forwarded) play: the host's IPv4 address and port packed into
    /// Crockford base-32 (no I, L, O, U; those are read as 1, 1, 0, V when typed). 192.168.x.y on the default
    /// port is 6 characters, any IPv4 on the default port 7, anything else 10. A plain "a.b.c.d[:port]" also
    /// decodes, for typing an address directly.
    /// </summary>
    public static class RoomCode
    {
        public const int DefaultPort = 7777;
        const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

        public static string Encode(IPAddress address, int port)
        {
            var b = address.MapToIPv4().GetAddressBytes();
            ulong ip = ((ulong)b[0] << 24) | ((ulong)b[1] << 16) | ((ulong)b[2] << 8) | b[3];
            ulong value; int minChars;
            if (port == DefaultPort && b[0] == 192 && b[1] == 168) { value = ((ip & 0xFFFF) << 2) | 0; minChars = 6; }
            else if (port == DefaultPort) { value = (ip << 2) | 1; minChars = 7; }
            else { value = (((ip << 16) | (uint)(port & 0xFFFF)) << 2) | 2; minChars = 10; }
            var chars = new char[13];
            int n = 0;
            do { chars[n++] = Alphabet[(int)(value & 31)]; value >>= 5; } while (value != 0);
            while (n < minChars) chars[n++] = '0';
            Array.Reverse(chars, 0, n);
            return new string(chars, 0, n);
        }

        public static bool TryDecode(string code, out string address, out int port)
        {
            address = null; port = DefaultPort;
            if (string.IsNullOrWhiteSpace(code)) return false;
            code = code.Trim().Replace(" ", "").Replace("-", "");
            if (code.Contains('.'))
            {
                string host = code; int colon = code.LastIndexOf(':');
                if (colon > 0) { host = code.Substring(0, colon); if (!int.TryParse(code.Substring(colon + 1), out port)) return false; }
                if (!IPAddress.TryParse(host, out var ipa)) return false;
                address = ipa.ToString();
                return true;
            }
            ulong value = 0;
            foreach (char raw in code.ToUpperInvariant())
            {
                char c = raw switch { 'O' => '0', 'I' => '1', 'L' => '1', 'U' => 'V', _ => raw };
                int d = Alphabet.IndexOf(c);
                if (d < 0) return false;
                if (value >> 59 != 0) return false;
                value = (value << 5) | (uint)d;
            }
            int kind = (int)(value & 3);
            value >>= 2;
            uint ip;
            switch (kind)
            {
                case 0: ip = 0xC0A80000u | (uint)(value & 0xFFFF); if (value >> 16 != 0) return false; break;
                case 1: if (value >> 32 != 0) return false; ip = (uint)value; break;
                case 2: if (value >> 48 != 0) return false; port = (int)(value & 0xFFFF); ip = (uint)(value >> 16); break;
                default: return false;
            }
            address = $"{ip >> 24}.{(ip >> 16) & 255}.{(ip >> 8) & 255}.{ip & 255}";
            return true;
        }

        /// <summary>The address other machines on the LAN reach this one at (private IPv4 with a gateway preferred), or loopback.</summary>
        public static IPAddress LocalLanAddress()
        {
            IPAddress best = null; int bestScore = -1;
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var props = ni.GetIPProperties();
                    bool gateway = false;
                    foreach (var g in props.GatewayAddresses) if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) gateway = true;
                    foreach (var ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        var b = ua.Address.GetAddressBytes();
                        if (b[0] == 169 && b[1] == 254) continue;   // link-local
                        bool priv = b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168);
                        int score = (gateway ? 4 : 0) + (priv ? 2 : 0) + (b[0] == 192 ? 1 : 0);
                        if (score > bestScore) { bestScore = score; best = ua.Address; }
                    }
                }
            }
            catch (Exception e) { Log.Warn("[net] could not list network interfaces: " + e.Message); }
            return best ?? IPAddress.Loopback;
        }
    }
}
