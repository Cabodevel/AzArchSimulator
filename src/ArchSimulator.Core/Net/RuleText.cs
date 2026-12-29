namespace ArchSimulator.Core.Net;

public sealed record NsgRule(int Priority, bool Allow, bool Inbound, string Protocol, string Source, string Destination, string Ports, string Text);

public sealed record UdrRoute(Cidr Prefix, string NextHop, string? Ip, string Text);

public sealed record FwRule(bool Allow, string Protocol, string Source, string Destination, string Ports, string Text)
{
    /// <summary>Las reglas de aplicación siempre hacen SNAT; las de red no lo hacen hacia rangos privados.</summary>
    public bool IsApplication => Protocol.ToLowerInvariant() is "http" or "https" or "mssql";
}

/// <summary>Reglas en texto, una por línea. Las líneas vacías y las que empiezan por # se ignoran.</summary>
public static class RuleText
{
    public const string NsgFormat = "prioridad Allow|Deny Inbound|Outbound Tcp|Udp|Icmp|* origen destino puertos";
    public const string RouteFormat = "prefijo VirtualAppliance|Internet|VirtualNetworkGateway|VnetLocal|None [IP]";
    public const string FwFormat = "Allow|Deny Tcp|Udp|Http|Https|Mssql|* origen destino puertos";

    private static IEnumerable<(string Text, string[] F)> Lines(string? s) =>
        (s ?? "")
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && l[0] != '#')
            .Select(l => (l, l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));

    private static bool Is(string a, params string[] any) => any.Contains(a, StringComparer.OrdinalIgnoreCase);

    public static (List<NsgRule> Rules, List<string> Errors) Nsg(string? s)
    {
        var ok = new List<NsgRule>();
        var bad = new List<string>();
        foreach (var (t, f) in Lines(s))
            if (
                f.Length == 7
                && int.TryParse(f[0], out var p)
                && p is >= 100 and <= 4096
                && Is(f[1], "Allow", "Deny")
                && Is(f[2], "Inbound", "Outbound")
                && Is(f[3], "Tcp", "Udp", "Icmp", "*")
                && ValidPorts(f[6])
                && ok.All(r => r.Priority != p || r.Inbound != Is(f[2], "Inbound"))
            )
                ok.Add(new(p, Is(f[1], "Allow"), Is(f[2], "Inbound"), f[3], f[4], f[5], f[6], t));
            else
                bad.Add(t);
        return (ok.OrderBy(r => r.Priority).ToList(), bad);
    }

    public static (List<UdrRoute> Rules, List<string> Errors) Routes(string? s)
    {
        var ok = new List<UdrRoute>();
        var bad = new List<string>();
        foreach (var (t, f) in Lines(s))
        {
            var appliance = f.Length > 1 && Is(f[1], "VirtualAppliance");
            if (
                f.Length == (appliance ? 3 : 2)
                && Cidr.TryParse(f[0], out var c)
                && Is(f[1], "VirtualAppliance", "Internet", "VirtualNetworkGateway", "VnetLocal", "None")
                && (!appliance || Cidr.TryIp(f[2], out _))
            )
                ok.Add(new(c, f[1], appliance ? f[2] : null, t));
            else
                bad.Add(t);
        }
        return (ok, bad);
    }

    public static (List<FwRule> Rules, List<string> Errors) Firewall(string? s)
    {
        var ok = new List<FwRule>();
        var bad = new List<string>();
        foreach (var (t, f) in Lines(s))
            if (f.Length == 5 && Is(f[0], "Allow", "Deny") && Is(f[1], "Tcp", "Udp", "Http", "Https", "Mssql", "*") && ValidPorts(f[4]))
                ok.Add(new(Is(f[0], "Allow"), f[1], f[2], f[3], f[4], t));
            else
                bad.Add(t);
        return (ok, bad);
    }

    private static bool ValidPorts(string s) =>
        s == "*"
        || s.Split(',')
            .All(p =>
            {
                var r = p.Split('-');
                return r.Length is 1 or 2 && r.All(x => int.TryParse(x, out var n) && n is >= 0 and <= 65535);
            });

    public static bool PortMatches(string spec, int port) =>
        spec == "*"
        || spec.Split(',')
            .Any(p =>
            {
                var r = p.Split('-');
                return int.TryParse(r[0], out var lo) && (r.Length == 1 ? lo == port : int.TryParse(r[1], out var hi) && port >= lo && port <= hi);
            });

    public static bool ProtoMatches(string rule, string proto) =>
        rule == "*"
        || rule.Equals(proto, StringComparison.OrdinalIgnoreCase)
        || (proto.Equals("Tcp", StringComparison.OrdinalIgnoreCase) && Is(rule, "Http", "Https", "Mssql"));

    public static bool Glob(string pattern, string value) =>
        pattern == "*"
        || pattern.Equals(value, StringComparison.OrdinalIgnoreCase)
        || (pattern.StartsWith("*.", StringComparison.Ordinal) && value.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase));
}
