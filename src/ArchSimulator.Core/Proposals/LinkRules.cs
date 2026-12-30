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

    private static readonly string[] Attached = ["nsg", "routeTable", "natGateway", "ddosProtection", "privateLinkService"];

    /// <summary>Piezas de red: no reciben roles ni se asocian a cualquier cosa.</summary>
    private static readonly string[] Pieces = [.. Attached, "privateEndpoint", "privateDnsZone", "subnet", "vnet"];

    /// <summary>Nada les envía tráfico: lo filtran, lo dirigen o resuelven nombres.</summary>
    private static readonly string[] Silent = ["nsg", "routeTable", "ddosProtection", "privateDnsZone"];

    /// <summary>¿Se ha dibujado al revés de como se guarda? Quien conecta no tiene por qué saber el sentido.</summary>
    public static bool Reversed(LinkKind kind, Node from, Node to) =>
        kind switch
        {
            LinkKind.PrivateEndpoint or LinkKind.VnetIntegration => Error(kind, from, to) is not null && Error(kind, to, from) is null,
            LinkKind.Association => !Attached.Contains(from.Service) && Attached.Contains(to.Service) && Error(kind, to, from) is null,
            _ => false,
        };

    private static bool Fits(LinkKind kind, Node from, Node to)
    {
        if (Reversed(kind, from, to))
            return true;
        if (Error(kind, from, to) is not null)
            return false;
        var piece = Pieces.Contains(from.Service) || Pieces.Contains(to.Service);
        return kind switch
        {
            LinkKind.Rbac => !piece || from.Service == "managedIdentity",
            LinkKind.Association => !piece || Attached.Contains(from.Service),
            LinkKind.Traffic => from.Service != "privateEndpoint" && !Silent.Contains(from.Service) && !Silent.Contains(to.Service),
            LinkKind.Diagnostics => from.Service != "privateEndpoint",
            _ => true,
        };
    }

    /// <summary>Tipos posibles en cualquiera de los dos sentidos, con el más probable primero.</summary>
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
        var ok = order.Where(k => Fits(k, from, to)).ToList();
        if (Attached.Contains(from.Service) || from.Service == "managedIdentity" || to.Service == "managedIdentity")
            ok = [.. ok.OrderBy(k => k != LinkKind.Association)];
        if (from.Service == "managedIdentity" && to.Service is not ("vm" or "appService"))
            ok = [.. ok.OrderBy(k => k != LinkKind.Rbac)];
        return ok;
    }

    /// <summary>La conexión en palabras, cuando el nombre del tipo no basta para elegir.</summary>
    public static string Describe(LinkKind kind, Node from, Node to) =>
        (kind, from.Service, to.Service) switch
        {
            (LinkKind.PrivateEndpoint, "privateEndpoint", _) => $"{from.Name} da entrada privada a {to.Name}",
            (LinkKind.PrivateEndpoint, _, _) => $"{to.Name} da entrada privada a {from.Name}",
            (LinkKind.Traffic, _, "privateEndpoint") => $"{from.Name} llama a través de {to.Name}",
            _ => ServiceCatalog.Links[kind].Label,
        };

    /// <summary>Por qué no se pueden conectar, si hay una razón concreta.</summary>
    public static string? Why(Node from, Node to)
    {
        if (Attached.Contains(from.Service))
            return Error(LinkKind.Association, from, to);
        if (Attached.Contains(to.Service))
            return Error(LinkKind.Association, to, from);
        return from.Service == "subnet" ? Error(LinkKind.VnetIntegration, to, from)
            : to.Service == "subnet" ? Error(LinkKind.VnetIntegration, from, to)
            : null;
    }
}
