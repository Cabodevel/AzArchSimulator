using System.Text.Json.Serialization;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Proposals;

/// <summary>Extremos admitidos por cada tipo de conexión.</summary>
public static class LinkRules
{
    public static string? Error(LinkKind kind, Node from, Node to)
    {
        var (f, t) = (from.Service, to.Service);
        bool Either(string s) => f == s || t == s;
        var container = ServiceCatalog.Find(f)?.IsGroup == true || ServiceCatalog.Find(t)?.IsGroup == true;
        return kind switch
        {
            LinkKind.Peering => f is "vnet" && t is "vnet" or "virtualHub" || f is "virtualHub" && t is "vnet"
                ? null
                : "une dos VNets, o una VNet con un hub de Virtual WAN.",
            LinkKind.VnetIntegration => t == "subnet" && ServiceCatalog.Find(f)?.CanIntegrate == true
                ? null
                : "va de un servicio con integración de VNet a una subnet.",
            LinkKind.PrivateEndpoint => f == "privateEndpoint" && (t == "privateLinkService" || ServiceCatalog.Find(t) is { PrivateDnsZones.Length: > 0 })
                ? null
                : "va de un private endpoint a un servicio compatible con Private Link.",
            LinkKind.DnsLink => Either("privateDnsZone") && (Either("vnet") || Either("privateEndpoint"))
                ? null
                : "une una zona DNS privada con una VNet o con un private endpoint.",
            LinkKind.Traffic => container ? "el tráfico va entre recursos, no entre contenedores." : null,
            LinkKind.AgentTool => f == "agentService" ? null : "sale de un agente.",
            LinkKind.Diagnostics => t is "logAnalytics" or "appInsights" or "storage" or "eventHubs"
                ? null
                : "termina en Log Analytics, Application Insights, Storage o Event Hubs.",
            LinkKind.Association => f is "nsg" or "routeTable" or "natGateway"
                ? t == "subnet"
                    ? null
                    : $"{f} se asocia a una subnet."
                : f == "ddosProtection"
                    ? t == "vnet"
                        ? null
                        : "DDoS Protection se asocia a una VNet."
                    : f == "privateLinkService"
                        ? t == "loadBalancer"
                            ? null
                            : "Private Link Service se asocia al Load Balancer que publica."
                        : null,
            _ => null,
        };
    }

    /// <summary>Tipos posibles, con el más probable primero.</summary>
    public static List<LinkKind> Suggest(Node from, Node to)
    {
        var order = new[]
        {
            LinkKind.PrivateEndpoint,
            LinkKind.DnsLink,
            LinkKind.Peering,
            LinkKind.VnetIntegration,
            LinkKind.Diagnostics,
            LinkKind.AgentTool,
            LinkKind.Traffic,
            LinkKind.Rbac,
            LinkKind.Association,
        };
        var ok = order.Where(k => Error(k, from, to) is null).ToList();
        if (
            from.Service is "nsg" or "routeTable" or "natGateway" or "ddosProtection" or "managedIdentity" or "privateLinkService"
            || to.Service == "managedIdentity"
        )
            ok = [.. ok.OrderBy(k => k != LinkKind.Association)];
        if (from.Service == "managedIdentity" && to.Service is not ("vm" or "appService"))
            ok = [.. ok.OrderBy(k => k != LinkKind.Rbac)];
        return ok;
    }
}
