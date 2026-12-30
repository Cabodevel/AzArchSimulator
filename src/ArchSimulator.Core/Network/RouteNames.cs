using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Network;

/// <summary>Destinos y siguientes saltos de una tabla de rutas, por su nombre en el diagrama.</summary>
public sealed class RouteNames
{
    private static readonly (string Label, string Hop)[] Fixed =
    [
        ("Internet", "Internet"),
        ("Gateway de VPN o ExpressRoute", "VirtualNetworkGateway"),
        ("Dentro de la VNet", "VnetLocal"),
        ("Descartar el tráfico", "None"),
    ];

    private readonly List<(string Title, string Label, string Prefix)> _targets = [("", "Todo lo demás (0.0.0.0/0)", "0.0.0.0/0")];
    private readonly List<(string Label, string Ip)> _devices = [];

    public RouteNames(ArchIndex ix)
    {
        foreach (var v in ix.Of("vnet"))
            _targets.AddRange(ix.AddressSpace(v).Select(c => ("VNets", $"{v.Name} ({c})", c.ToString())));
        foreach (var s in ix.Of("subnet"))
            if (ix.Prefix(s) is { } c)
                _targets.Add(("Subnets", $"{s.Name} ({c})", c.ToString()));
        foreach (var o in ix.Of("onPremises"))
            if (Cidr.TryParseList(o.Get("cidr"), out var ranges))
                _targets.AddRange(ranges.Select(c => ("Redes on-premises", $"{o.Name} ({c})", c.ToString())));
        foreach (var n in ix.Of(ArchIndex.Appliances).OrderBy(n => Array.IndexOf(ArchIndex.Appliances, n.Service)))
            if (ix.IpOf(n) is { } ip)
                _devices.Add(($"{n.Name} ({Cidr.Ip(ip)})", Cidr.Ip(ip)));
    }

    public IReadOnlyList<OptionGroup> Targets =>
        [.. _targets.GroupBy(t => t.Title).Select(g => new OptionGroup(g.Key, [.. g.Select(t => t.Label).Distinct()]))];

    public IReadOnlyList<OptionGroup> Hops =>
        [
            .. new OptionGroup[]
            {
                new("Firewalls y equipos del diagrama", [.. _devices.Select(d => d.Label)]),
                new("Otros", [.. Fixed.Select(f => f.Label)]),
            }.Where(g => g.Values.Count > 0),
        ];

    public string ShowTarget(Cidr prefix) => _targets.FirstOrDefault(t => t.Prefix == prefix.ToString()).Label ?? prefix.ToString();

    public string ShowHop(string hop, string? ip) =>
        ip is not null
            ? _devices.FirstOrDefault(d => d.Ip == ip).Label ?? ip
            : Fixed.FirstOrDefault(f => f.Hop.Equals(hop, StringComparison.OrdinalIgnoreCase)).Label ?? hop;

    public string? ReadTarget(string? text)
    {
        var t = text?.Trim() ?? "";
        return _targets.FirstOrDefault(x => x.Label.Equals(t, StringComparison.CurrentCultureIgnoreCase)).Prefix
            ?? (Cidr.TryParse(t, out var c) ? c.ToString() : null);
    }

    public (string Hop, string? Ip)? ReadHop(string? text)
    {
        var t = text?.Trim() ?? "";
        if (Fixed.FirstOrDefault(f => f.Label.Equals(t, StringComparison.CurrentCultureIgnoreCase)) is { Hop: { } hop })
            return (hop, null);
        var ip = _devices.FirstOrDefault(d => d.Label.Equals(t, StringComparison.CurrentCultureIgnoreCase)).Ip
            ?? (Cidr.TryIp(t, out var v) ? Cidr.Ip(v) : null);
        return ip is null ? null : ("VirtualAppliance", ip);
    }
}
