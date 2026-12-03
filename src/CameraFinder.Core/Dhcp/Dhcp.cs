using System.Buffers.Binary;
using System.Net;
using System.Text;
using CameraFinder.Core.Net;

namespace CameraFinder.Core.Dhcp;

public enum DhcpType : byte { None = 0, Discover = 1, Offer = 2, Request = 3, Decline = 4, Ack = 5, Nak = 6, Release = 7, Inform = 8 }

/// <summary>One DHCP (BOOTP) message: the fields Camera Finder reads or writes (RFC 2131 / 2132).</summary>
public sealed record DhcpMessage
{
    /// <summary>1 = request (client to server), 2 = reply.</summary>
    public byte Op { get; init; }
    public uint Xid { get; init; }
    public bool Broadcast { get; init; }
    public IPAddress ClientIp { get; init; } = IPAddress.Any;   // ciaddr
    public IPAddress YourIp { get; init; } = IPAddress.Any;     // yiaddr
    public byte[] ClientMac { get; init; } = new byte[6];       // chaddr
    public DhcpType Type { get; init; }
    public IPAddress? RequestedIp { get; init; }                // option 50
    public IPAddress? ServerId { get; init; }                   // option 54
    public string? Hostname { get; init; }                      // option 12
    public string? VendorClass { get; init; }                   // option 60
    public IPAddress? SubnetMask { get; init; }                 // option 1
    public uint LeaseSeconds { get; init; }                     // option 51

    public string Mac => OuiDatabase.FormatMac(ClientMac);
}

/// <summary>Reads and writes DHCP messages, and the Ethernet/IPv4/UDP frames that carry them.</summary>
public static class DhcpCodec
{
    private const uint MagicCookie = 0x63825363;
    public const int ServerPort = 67, ClientPort = 68;

    /// <summary>Parses the UDP payload of a DHCP message, or returns null if it is not one.</summary>
    public static DhcpMessage? Parse(ReadOnlySpan<byte> p)
    {
        if (p.Length < 240 || p[1] != 1 || p[2] != 6) return null; // Ethernet, 6-byte MAC
        if (BinaryPrimitives.ReadUInt32BigEndian(p[236..]) != MagicCookie) return null;
        var msg = new DhcpMessage
        {
            Op = p[0],
            Xid = BinaryPrimitives.ReadUInt32BigEndian(p[4..]),
            Broadcast = (BinaryPrimitives.ReadUInt16BigEndian(p[10..]) & 0x8000) != 0,
            ClientIp = new IPAddress(p.Slice(12, 4)),
            YourIp = new IPAddress(p.Slice(16, 4)),
            ClientMac = p.Slice(28, 6).ToArray(),
        };
        int i = 240;
        while (i < p.Length)
        {
            byte code = p[i++];
            if (code == 0) continue;     // pad
            if (code == 255) break;      // end
            if (i >= p.Length) break;
            int len = p[i++];
            if (i + len > p.Length) break; // cut short (capture length) or lying about its length: keep what was read
            var v = p.Slice(i, len);
            switch (code)
            {
                case 53 when len == 1: msg = msg with { Type = (DhcpType)v[0] }; break;
                case 50 when len == 4: msg = msg with { RequestedIp = new IPAddress(v) }; break;
                case 54 when len == 4: msg = msg with { ServerId = new IPAddress(v) }; break;
                case 1 when len == 4: msg = msg with { SubnetMask = new IPAddress(v) }; break;
                case 51 when len == 4: msg = msg with { LeaseSeconds = BinaryPrimitives.ReadUInt32BigEndian(v) }; break;
                case 12: msg = msg with { Hostname = Text(v) }; break;
                case 60: msg = msg with { VendorClass = Text(v) }; break;
            }
            i += len;
        }
        return msg.Type == DhcpType.None ? null : msg;
    }

    /// <summary>Printable text of an option (device-supplied, so cleaned and length-limited).</summary>
    private static string? Text(ReadOnlySpan<byte> v)
    {
        var s = new string(Encoding.ASCII.GetString(v).Where(c => c >= 0x20 && c < 0x7F).ToArray()).Trim();
        return s.Length == 0 ? null : s.Length > 64 ? s[..64] : s;
    }

    /// <summary>Builds a server reply (OFFER, ACK or NAK) to <paramref name="request"/>.</summary>
    public static byte[] BuildReply(DhcpMessage request, DhcpType type, IPAddress server, IPAddress? yourIp, IPAddress? mask, uint leaseSeconds)
    {
        var p = new byte[300]; // BOOTP minimum size; options fit comfortably
        p[0] = 2; p[1] = 1; p[2] = 6;
        BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(4), request.Xid);
        if (request.Broadcast) BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(10), 0x8000);
        if (type != DhcpType.Nak && yourIp != null) yourIp.GetAddressBytes().CopyTo(p, 16);
        server.GetAddressBytes().CopyTo(p, 20); // siaddr
        request.ClientMac.CopyTo(p, 28);
        BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(236), MagicCookie);
        int i = 240;
        void Opt(byte code, ReadOnlySpan<byte> v) { p[i++] = code; p[i++] = (byte)v.Length; v.CopyTo(p.AsSpan(i)); i += v.Length; }
        Span<byte> u32 = stackalloc byte[4];
        Opt(53, new[] { (byte)type });
        Opt(54, server.GetAddressBytes());
        if (type != DhcpType.Nak)
        {
            BinaryPrimitives.WriteUInt32BigEndian(u32, leaseSeconds); Opt(51, u32);
            BinaryPrimitives.WriteUInt32BigEndian(u32, leaseSeconds / 2); Opt(58, u32);
            BinaryPrimitives.WriteUInt32BigEndian(u32, leaseSeconds / 8 * 7); Opt(59, u32);
            if (mask != null) Opt(1, mask.GetAddressBytes());
            // No router and no DNS: the device only needs to talk to this laptop on the cable.
        }
        p[i] = 255;
        return p;
    }

    // ------------------------------------------------------------------ frames

    /// <summary>A DHCP message seen on the wire, with where it came from.</summary>
    public sealed record Captured(DhcpMessage Message, string SourceMac, IPAddress SourceIp, int SourcePort, int DestinationPort)
    {
        public bool FromClient => SourcePort == ClientPort && DestinationPort == ServerPort;
        public bool FromServer => SourcePort == ServerPort && DestinationPort == ClientPort;
    }

    /// <summary>Finds a DHCP message in a raw Ethernet frame (VLAN tags allowed), or null.</summary>
    public static Captured? FromFrame(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 14 + 20 + 8 + 240) return null;
        int o = 12;
        ushort type = BinaryPrimitives.ReadUInt16BigEndian(frame[o..]);
        o += 2;
        while (type == 0x8100 && frame.Length >= o + 4) { type = BinaryPrimitives.ReadUInt16BigEndian(frame[(o + 2)..]); o += 4; }
        if (type != 0x0800) return null;
        var ip = frame[o..];
        if ((ip[0] >> 4) != 4 || ip[9] != 17) return null; // IPv4, UDP
        int ihl = (ip[0] & 0x0F) * 4;
        if (ihl < 20 || ip.Length < ihl + 8) return null;
        if ((BinaryPrimitives.ReadUInt16BigEndian(ip[6..]) & 0x3FFF) != 0) return null; // fragments: ignore
        var udp = ip[ihl..];
        int sport = BinaryPrimitives.ReadUInt16BigEndian(udp), dport = BinaryPrimitives.ReadUInt16BigEndian(udp[2..]);
        if (!((sport == ClientPort && dport == ServerPort) || (sport == ServerPort && dport == ClientPort))) return null;
        int ulen = BinaryPrimitives.ReadUInt16BigEndian(udp[4..]);
        if (ulen < 8 || ulen > udp.Length) ulen = udp.Length;
        var msg = Parse(udp[8..ulen]);
        return msg == null ? null : new Captured(msg, OuiDatabase.FormatMac(frame[6..12]), new IPAddress(ip.Slice(12, 4)), sport, dport);
    }

    /// <summary>
    /// Wraps a server reply in a broadcast Ethernet/IPv4/UDP frame (the client has no address yet, so replies go to
    /// 255.255.255.255 and FF:FF:FF:FF:FF:FF), from <paramref name="serverIp"/> port 67 to port 68.
    /// </summary>
    public static byte[] BuildFrame(byte[] serverMac, IPAddress serverIp, byte[] dhcp)
    {
        var f = new byte[14 + 20 + 8 + dhcp.Length];
        for (int k = 0; k < 6; k++) f[k] = 0xFF;
        serverMac.CopyTo(f, 6);
        f[12] = 0x08; f[13] = 0x00;
        var ip = f.AsSpan(14, 20);
        ip[0] = 0x45;
        BinaryPrimitives.WriteUInt16BigEndian(ip[2..], (ushort)(20 + 8 + dhcp.Length));
        ip[8] = 64;   // TTL
        ip[9] = 17;   // UDP
        serverIp.GetAddressBytes().CopyTo(f, 14 + 12);
        for (int k = 0; k < 4; k++) f[14 + 16 + k] = 0xFF;
        BinaryPrimitives.WriteUInt16BigEndian(ip[10..], Checksum(ip));
        var udp = f.AsSpan(34, 8);
        BinaryPrimitives.WriteUInt16BigEndian(udp, ServerPort);
        BinaryPrimitives.WriteUInt16BigEndian(udp[2..], ClientPort);
        BinaryPrimitives.WriteUInt16BigEndian(udp[4..], (ushort)(8 + dhcp.Length));
        // UDP checksum 0 = not used (allowed for IPv4).
        dhcp.CopyTo(f, 42);
        return f;
    }

    public static ushort Checksum(ReadOnlySpan<byte> header)
    {
        uint sum = 0;
        for (int k = 0; k + 1 < header.Length; k += 2) if (k != 10) sum += BinaryPrimitives.ReadUInt16BigEndian(header[k..]);
        while (sum >> 16 != 0) sum = (sum & 0xFFFF) + (sum >> 16);
        return (ushort)~sum;
    }
}
