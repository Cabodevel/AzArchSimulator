using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Proposals;

/// <summary>Reparte rangos libres, sin solaparse, a las VNets y subnets que no los tengan.</summary>
public static class AddressPlanner
{
    private static readonly string[] Reserved =
    [
        "AzureFirewallSubnet",
        "AzureFirewallManagementSubnet",
        "AzureBastionSubnet",
        "GatewaySubnet",
        "RouteServerSubnet",
    ];

    /// <summary>Solo cambia los elementos indicados, y nunca un rango ya declarado.</summary>
    public static void Assign(Architecture a, IReadOnlySet<string> ids)
    {
        var ix = new ArchIndex(a);
        foreach (var v in a.Nodes.Where(n => n.Service == "vnet" && ids.Contains(n.Id) && Free(n, "addressSpace")))
            if (Space(a, ix) is { } c)
                v.Props["addressSpace"] = c.ToString();
        foreach (var s in a.Nodes.Where(n => n.Service == "subnet" && ids.Contains(n.Id) && Free(n, "prefix")))
            if (Prefix(ix, s) is { } p)
                s.Props["prefix"] = p.ToString();
    }

    private static bool Free(Node n, string key) => string.IsNullOrWhiteSpace(n.Get(key));

    private static Cidr? Space(Architecture a, ArchIndex ix) =>
        Cidr.FirstFree(
            [Cidr.P("10.0.0.0/8")],
            [
                .. a.Nodes.Where(n => n.Service == "vnet").SelectMany(ix.AddressSpace),
                .. a.Nodes.Where(n => n.Service == "onPremises").SelectMany(n => Cidr.TryParseList(n.Get("cidr"), out var l) ? l : []),
            ],
            16
        );

    private static Cidr? Prefix(ArchIndex ix, Node subnet)
    {
        if (ix.Parent(subnet) is not { Service: "vnet" } vnet)
            return null;
        var taken = ix.Children(vnet).Where(n => n.Service == "subnet").Select(ix.Prefix).OfType<Cidr>().ToList();
        // En una VNet pequeña no cabe un /24.
        int[] sizes = Reserved.Contains(subnet.Name) ? [26, 27] : [24, 26, 27, 28];
        return sizes.Select(size => Cidr.FirstFree(ix.AddressSpace(vnet), taken, size)).FirstOrDefault(c => c is not null);
    }
}
