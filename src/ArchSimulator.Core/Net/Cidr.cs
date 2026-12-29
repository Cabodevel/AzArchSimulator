using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace ArchSimulator.Core.Net;

/// <summary>Prefijo IPv4.</summary>
public readonly record struct Cidr(uint Base, int Prefix)
{
    public uint Mask => Prefix == 0 ? 0 : uint.MaxValue << (32 - Prefix);
    public long Size => 1L << (32 - Prefix);

    public bool Contains(uint ip) => (ip & Mask) == Base;

    public bool Contains(Cidr o) => o.Prefix >= Prefix && Contains(o.Base);

    public bool Overlaps(Cidr o) => Contains(o) || o.Contains(this);

    public override string ToString() => $"{Ip(Base)}/{Prefix}";

    public static string Ip(uint v) => $"{v >> 24}.{(v >> 16) & 255}.{(v >> 8) & 255}.{v & 255}";

    public static bool TryIp(string? s, out uint ip)
    {
        ip = 0;
        var parts = s?.Trim().Split('.');
        if (parts is not { Length: 4 })
            return false;
        foreach (var p in parts)
        {
            if (!byte.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var b))
                return false;
            ip = (ip << 8) | b;
        }
        return true;
    }

    /// <summary>Acepta "10.0.0.0/16" o una IP suelta (/32). Rechaza bits de host activos.</summary>
    public static bool TryParse(string? s, out Cidr c)
    {
        c = default;
        var parts = s?.Trim().Split('/');
        if (parts is not { Length: 1 or 2 } || !TryIp(parts[0], out var ip))
            return false;
        var prefix = 32;
        if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out prefix) || prefix > 32))
            return false;
        c = new Cidr(ip, prefix);
        return (ip & c.Mask) == ip;
    }

    public static bool TryParseList(string? s, [NotNullWhen(true)] out List<Cidr>? list)
    {
        list = [];
        foreach (var p in (s ?? "").Split([',', ';', '\n', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TryParse(p, out var c))
            {
                list = null;
                return false;
            }
            list.Add(c);
        }
        if (list.Count > 0)
            return true;
        list = null;
        return false;
    }

    private static readonly Cidr[] Rfc1918 = [P("10.0.0.0/8"), P("172.16.0.0/12"), P("192.168.0.0/16"), P("100.64.0.0/10")];

    public static bool IsPrivate(uint ip) => Rfc1918.Any(c => c.Contains(ip));

    public static IReadOnlyList<Cidr> PrivateRanges => Rfc1918;

    public static Cidr P(string s) => TryParse(s, out var c) ? c : throw new FormatException($"CIDR no válido: {s}");

    /// <summary>Primer hueco libre del tamaño pedido dentro del espacio.</summary>
    public static Cidr? FirstFree(IEnumerable<Cidr> space, IReadOnlyCollection<Cidr> used, int prefix)
    {
        foreach (var s in space)
        {
            if (s.Prefix > prefix)
                continue;
            var step = 1L << (32 - prefix);
            for (long b = s.Base; b < s.Base + s.Size; )
            {
                var c = new Cidr((uint)b, prefix);
                var hits = used.Where(u => u.Overlaps(c)).ToList();
                if (hits.Count == 0)
                    return c;
                var end = hits.Max(u => u.Base + u.Size);
                b = Math.Max(b + step, (end + step - 1) / step * step);
            }
        }
        return null;
    }
}
