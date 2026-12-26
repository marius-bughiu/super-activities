using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Super.SecOps.Activities;

/// <summary>
/// An address or a range. An IPv4 address is stored as its IPv4-mapped IPv6 address, so both notations of
/// one address are equal.
/// </summary>
internal readonly record struct IpNetwork(ulong High, ulong Low, int Prefix)
{
    private const int MappedBits = 96;
    private const ulong Mapped = 0xFFFF_0000_0000;

    internal static IpNetwork FromIPv4(uint address, int prefix = 32) => new IpNetwork(0, Mapped | address, 128).Truncate(prefix + MappedBits);

    internal static bool TryParseIPv6(string text, int prefix, out IpNetwork network)
    {
        network = default;
        if (text.Length > 45 || !IPAddress.TryParse(text, out var address) || address.AddressFamily != AddressFamily.InterNetworkV6)
            return false;
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        network = new IpNetwork(BinaryPrimitives.ReadUInt64BigEndian(bytes), BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]), 128).Truncate(prefix);
        return true;
    }

    /// <summary>
    /// Reads an IPv4 address with one to four parts as browsers do. A leading zero means octal and 0x means
    /// hexadecimal. See https://url.spec.whatwg.org/#concept-ipv4-parser.
    /// </summary>
    internal static bool TryParseIPv4(ReadOnlySpan<char> text, bool fourParts, out uint address, out bool unusual)
    {
        (address, unusual) = (0, false);
        ulong value = 0;
        int parts = 0;
        while (true)
        {
            int dot = text.IndexOf('.');
            var part = dot < 0 ? text : text[..dot];
            if (++parts > 4 || !TryParsePart(part, out ulong number, ref unusual))
                return false;
            if (dot < 0)
            {
                // The last part fills the remaining bytes, so 127.1 is 127.0.0.1.
                int bits = 8 * (5 - parts);
                if (number >= 1UL << bits || (fourParts && parts != 4))
                    return false;
                address = (uint)(value << bits | number);
                unusual |= parts != 4;
                return true;
            }
            if (number > 255)
                return false;
            value = value << 8 | number;
            text = text[(dot + 1)..];
        }
    }

    private static bool TryParsePart(ReadOnlySpan<char> part, out ulong number, ref bool unusual)
    {
        number = 0;
        int radix = 10;
        if (part.Length > 1 && part[0] == '0')
        {
            unusual = true;
            radix = part[1] is 'x' or 'X' ? 16 : 8;
            part = part[(radix == 16 ? 2 : 1)..].TrimStart('0');
            if (part.Length == 0)
                return true;
        }
        if (part.Length is 0 or > 12)
            return false;
        foreach (char c in part)
        {
            int digit = Ascii.IsDigit(c) ? c - '0' : Ascii.IsHex(c) ? (c | 0x20) - 'a' + 10 : radix;
            if (digit >= radix)
                return false;
            number = number * (uint)radix + (uint)digit;
        }
        return true;
    }

    internal IpNetwork Truncate(int prefix) => new(
        prefix >= 64 ? High : prefix == 0 ? 0 : High & ulong.MaxValue << (64 - prefix),
        prefix <= 64 ? 0 : Low & ulong.MaxValue << (128 - prefix), prefix);

    internal bool Contains(IpNetwork other) => Prefix <= other.Prefix && other.Truncate(Prefix) == this;

    /// <summary>The shortest notation, with the prefix length only for a range.</summary>
    internal string ToString(IndicatorType type)
    {
        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, High);
        BinaryPrimitives.WriteUInt64BigEndian(bytes[8..], Low);
        bool v4 = type == IndicatorType.IPv4;
        string text = new IPAddress(v4 ? bytes[12..] : bytes).ToString();
        int prefix = v4 ? Prefix - MappedBits : Prefix;
        return Prefix == 128 ? text : text + "/" + prefix.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Whether the whole range lies in a block that is not globally reachable.</summary>
    internal bool IsNonPublic
    {
        get
        {
            var network = this;
            return NonPublic.Any(block => block.Contains(network)) && !Reachable.Any(block => block.Contains(network) || network.Contains(block));
        }
    }

    // The entries of the IANA registries for special-purpose addresses that are not globally reachable, as of
    // 2026-12-23, and multicast. https://www.iana.org/assignments/iana-ipv4-special-registry
    // https://www.iana.org/assignments/iana-ipv6-special-registry
    // Two entries that form a larger block are one here, such as 224.0.0.0/4 and 240.0.0.0/4. A range can cover both.
    internal static readonly IpNetwork[] NonPublic = Array.ConvertAll<string, IpNetwork>(
    [
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24",
        "192.0.2.0/24", "192.88.99.2/32", "192.168.0.0/16", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24",
        "224.0.0.0/3",
        "::/127", "64:ff9b:1::/48", "100::/63", "2001::/23", "2001:db8::/32", "3fff::/20",
        "5f00::/16", "fc00::/7", "fe80::/10", "ff00::/8"
    ], Block);

    // Exceptions inside those blocks. Teredo has no entry for its reachability and is treated as reachable.
    private static readonly IpNetwork[] Reachable = Array.ConvertAll<string, IpNetwork>(
    [
        "192.0.0.9/32", "192.0.0.10/32", "2001::/32", "2001:1::1/128", "2001:1::2/128", "2001:1::3/128", "2001:3::/32",
        "2001:4:112::/48", "2001:20::/28", "2001:30::/28"
    ], Block);

    private static IpNetwork Block(string text)
    {
        int slash = text.IndexOf('/');
        int prefix = int.Parse(text.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture);
        if (TryParseIPv6(text[..slash], prefix, out var network))
            return network;
        TryParseIPv4(text.AsSpan(0, slash), fourParts: true, out uint address, out _);
        return FromIPv4(address, prefix);
    }
}
