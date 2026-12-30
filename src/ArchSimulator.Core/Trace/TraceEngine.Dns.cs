using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Trace;

// Resolución de nombres: decide si el destino es una dirección privada o pública.
public sealed partial class TraceEngine
{
    /// <summary>Resuelve el nombre. ip nulo significa dirección pública.</summary>
    private bool ResolveDestination(Source src, Node dst, out uint? ip, out Node? pe)
    {
        ip = null;
        pe = null;
        var def = ix.Def(dst);
        if (dst.Service is "internet" or "externalApi")
        {
            Add("DNS", HopStatus.Pass, "Dirección pública", dst.Get("fqdn") ?? "Destino en Internet.", dst.Id);
            return true;
        }
        if (dst.Service == "onPremises")
        {
            if (!Cidr.TryParseList(dst.Get("cidr"), out var c))
                return Missing("DNS", dst, "cidr", "No se han declarado los rangos de la red on-premises.");
            ip = c[0].Base + 10;
            Add("DNS", HopStatus.Pass, $"Dirección on-premises {Cidr.Ip(ip.Value)}", $"Se toma una dirección de {c[0]}.", dst.Id);
            return true;
        }
        if (def is null || def.IsGroup || def.Placement == Placement.None && dst.Service is not ("foundryProject" or "foundryModel" or "agentService"))
        {
            Add(
                "DNS",
                HopStatus.Fail,
                $"{dst.Name} no recibe tráfico",
                def is { Ports.Length: > 0, Parents: [var parent, ..] }
                    ? $"Solo funciona dentro de {ServiceCatalog.Get(parent).Name}. Colócalo en uno."
                    : "Elige un recurso con endpoint de red.",
                dst.Id
            );
            Uncertain();
            return false;
        }

        if (dst.Service == "privateLinkService")
            return ResolveLinkService(src, dst, out ip, out pe);
        if (ix.Subnet(dst) is { } ds)
        {
            if (!Admits("Destino", dst, NetKind.Injection, ds))
                return false;
            if (src.Origin is Origin.Internet or Origin.AzurePublic)
            {
                if (!_published && dst.Get("publicIp") is null && def.Prop("publicIp") is not null)
                    return Missing("DNS", dst, "publicIp", $"No se ha declarado si {dst.Name} tiene IP pública.");
                if (!_published && dst.Get("publicIp") != "true")
                {
                    Add(
                        "DNS",
                        HopStatus.Fail,
                        "El destino solo tiene IP privada",
                        $"{dst.Name} no es alcanzable desde fuera de la red privada. Publícalo con Application Gateway o Front Door, o integra el origen en la VNet.",
                        dst.Id
                    );
                    return false;
                }
                Add("DNS", HopStatus.Pass, "Resuelve a su IP pública", dst.Name, dst.Id);
                return true;
            }
            if (ix.IpOf(dst) is not { } dip)
                return Missing("DNS", ds, "prefix", $"{dst.Name} no tiene dirección: revisa el prefijo de {ds.Name}.");
            ip = dip;
            Add("DNS", HopStatus.Pass, $"Resuelve a {Cidr.Ip(dip)}", $"{dst.Name}, en {ds.Name}.", dst.Id);
            return true;
        }
        if (def.Placement == Placement.Injected)
        {
            Add("DNS", HopStatus.Fail, $"{dst.Name} no está en ninguna subnet", "Este servicio solo existe dentro de una subnet. Colócalo en una.", dst.Id);
            Uncertain();
            return false;
        }

        if (dst.Get("publicIp") == "false" && def.Prop("publicNetworkAccess") is null)
        {
            Add("DNS", HopStatus.Fail, $"{dst.Name} no tiene dirección", "No tiene IP pública ni está en una subnet: nadie puede conectarse.", dst.Id);
            return false;
        }

        var pes = ix.PrivateEndpointsOf(dst).ToList();
        if (pes.Count == 0 || src.Origin is Origin.Internet or Origin.AzurePublic)
        {
            Add(
                "DNS",
                HopStatus.Pass,
                "Resuelve a su dirección pública",
                pes.Count == 0 ? $"{dst.Name} no tiene private endpoint." : "El origen no usa las zonas DNS privadas.",
                dst.Id
            );
            return true;
        }

        if (!DnsVnet(src, out var dnsVnet))
            return false;
        var zones = ix.ZonesFor(dst);
        var linkedZones = dnsVnet is null
            ? []
            : ix.Linked(dnsVnet, LinkKind.DnsLink, "privateDnsZone").Where(z => ix.IsZoneOf(dst, z.Get("zoneName"))).ToList();
        foreach (var candidate in pes.OrderByDescending(p => ix.Vnet(p) == src.Vnet))
            if (ix.Linked(candidate, LinkKind.DnsLink, "privateDnsZone").FirstOrDefault(linkedZones.Contains) is { } zone)
            {
                if (ix.IpOf(candidate) is not { } pip)
                    return Missing("DNS", candidate, "ip", $"{candidate.Name} no tiene dirección: revisa su subnet.");
                ip = pip;
                pe = candidate;
                Add(
                    "DNS",
                    HopStatus.Pass,
                    $"{zone.Get("zoneName")} -> {Cidr.Ip(pip)}",
                    $"La zona está enlazada a {dnsVnet!.Name} y contiene el registro de {candidate.Name}.",
                    zone.Id,
                    candidate.Id
                );
                return true;
            }
        if (linkedZones.Count > 0)
        {
            Add(
                "DNS",
                HopStatus.Fail,
                "La zona privada no tiene el registro",
                $"{linkedZones[0].Name} está enlazada a {dnsVnet!.Name}, pero ningún private endpoint de {dst.Name} registra su dirección en ella: la consulta devuelve NXDOMAIN. Enlaza el private endpoint con la zona.",
                [linkedZones[0].Id, .. pes.Select(p => p.Id)]
            );
            return false;
        }
        Add(
            "DNS",
            HopStatus.Info,
            "Resuelve a la dirección pública, no al private endpoint",
            $"{dst.Name} tiene private endpoint, pero {(dnsVnet is null ? "el origen no llega a una zona DNS privada" : $"{dnsVnet.Name} no está enlazada a {string.Join(" ni ", zones.Take(3))}")}. El tráfico saldrá por el endpoint público.",
            [dst.Id, .. pes.Select(p => p.Id)]
        );
        return true;
    }

    /// <summary>Un Private Link Service propio solo se alcanza por un private endpoint del consumidor.</summary>
    private bool ResolveLinkService(Source src, Node dst, out uint? ip, out Node? pe)
    {
        ip = null;
        pe = src.Origin is Origin.Internet or Origin.AzurePublic
            ? null
            : ix.PrivateEndpointsOf(dst).OrderByDescending(p => ix.Vnet(p) == src.Vnet).FirstOrDefault(p => ix.IpOf(p) is not null);
        if (pe is null)
        {
            Add(
                "DNS",
                HopStatus.Fail,
                $"{dst.Name} solo se alcanza por private endpoint",
                "Crea un private endpoint en la red del consumidor y conéctalo con este servicio.",
                dst.Id
            );
            return false;
        }
        ip = ix.IpOf(pe);
        Add(
            "DNS",
            HopStatus.Pass,
            $"Dirección de {pe.Name}: {Cidr.Ip(ip!.Value)}",
            "Private Link Service no crea ningún registro DNS: usa la IP o un registro propio.",
            pe.Id
        );
        return true;
    }

    /// <summary>VNet cuyas zonas privadas ve el origen.</summary>
    private bool DnsVnet(Source src, out Node? vnet)
    {
        vnet = src.Vnet;
        if (src.Origin == Origin.OnPrem)
        {
            if (src.Node.Get("dnsForwarding") is null)
                return Missing("DNS", src.Node, "dnsForwarding", "No se ha declarado si on-premises reenvía DNS a Azure.");
            vnet = src.Node.Get("dnsForwarding") == "true" ? ix.Of("dnsResolver").Select(ix.Vnet).FirstOrDefault(v => v is not null) : null;
            return true;
        }
        var custom = src.Vnet?.Get("dnsServers");
        if (custom is null || custom.Equals("azure", StringComparison.OrdinalIgnoreCase))
            return true;
        var server = ix.Of("dnsResolver", "azureFirewall", "vm")
            .FirstOrDefault(n =>
                n.Id == custom || n.Name.Equals(custom, StringComparison.OrdinalIgnoreCase) || Cidr.TryIp(custom, out var ip) && ix.IpOf(n) == ip
            );
        if (server is null)
        {
            Add(
                "DNS",
                HopStatus.Unknown,
                "Servidor DNS desconocido",
                $"{src.Vnet!.Name} usa '{custom}', que no corresponde a ningún elemento del diagrama.",
                [src.Vnet.Id],
                $"{src.Vnet.Id}.dnsServers"
            );
            return false;
        }
        vnet = ix.Vnet(server);
        Add("DNS", HopStatus.Info, $"Consulta a {server.Name}", $"La respuesta depende de las zonas enlazadas a {vnet?.Name ?? "su VNet"}.", server.Id);
        return true;
    }
}
