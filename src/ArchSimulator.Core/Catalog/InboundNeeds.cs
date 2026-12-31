using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Catalog;

/// <summary>Tráfico de entrada que un servicio necesita para funcionar, aunque nadie lo dibuje.</summary>
/// <param name="Source">Etiqueta de Azure, o <see cref="InboundNeeds.Own"/> para la propia subnet.</param>
public sealed record InboundNeed(string Protocol, string Source, string Ports);

/// <summary>Toda la entrada que necesita un servicio.</summary>
/// <param name="Unknown">Por qué no se puede cerrar la entrada de su subnet. Null si se sabe lo que necesita.</param>
public sealed record InboundProfile(InboundNeed[] Rules, string? Unknown = null);

/// <summary>
/// Qué entrada hay que conservar al cerrar el resto en el NSG de una subnet. Solo figura lo que documenta Microsoft:
/// de lo demás no se sabe, y no se propone cerrar.
/// </summary>
public static class InboundNeeds
{
    /// <summary>La subnet donde está el servicio.</summary>
    public const string Own = "{subnet}";

    /// <summary>Sondas de estado: valen para cualquier subnet con algo detrás de un balanceador.</summary>
    public static readonly InboundNeed Probes = new("*", "AzureLoadBalancer", "*");

    private static readonly InboundProfile Nothing = new([]);

    private static InboundProfile Needs(params InboundNeed[] rules) => new(rules);

    private static InboundProfile No(string why) => new([], why);

    /// <summary>Lo que necesita este servicio en su subnet.</summary>
    /// <param name="integrated">Usa la subnet solo para salir.</param>
    public static InboundProfile Of(Node n, bool integrated)
    {
        var sku = n.Get("sku");
        switch (n.Service)
        {
            case "vm" or "vmss" or "loadBalancer" or "privateEndpoint":
                return Nothing;
            // Las reglas de entrada no se aplican a la integración con VNet, salvo en un App Service Environment, que vive en la subnet.
            // https://learn.microsoft.com/azure/app-service/overview-vnet-integration#network-routing
            case "appService" when integrated:
                return sku is null ? No("no se ha declarado su plan")
                    : sku == "IsolatedV2" ? No("un App Service Environment recibe tráfico que el diagrama no detalla")
                    : Nothing;
            case "functionApp" or "logicApp" when integrated:
                return Nothing;
            // https://learn.microsoft.com/azure/api-management/virtual-network-workspaces-resources#network-security-group
            case "apim" or "aiGateway" when integrated:
                return Nothing;
            // https://learn.microsoft.com/azure/api-management/virtual-network-reference
            case "apim" or "aiGateway" when sku is "Premium" or "Developer":
                return Needs(new("Tcp", "ApiManagement", "3443"), new("Tcp", "AzureLoadBalancer", "6390"));
            // https://learn.microsoft.com/azure/application-gateway/configuration-infrastructure#network-security-groups
            case "applicationGateway":
                return Needs(new InboundNeed("Tcp", "GatewayManager", "65200-65535"));
            // https://learn.microsoft.com/azure/bastion/bastion-nsg
            case "bastion":
                return Needs(new("Tcp", "Internet", "443"), new("Tcp", "GatewayManager", "443"), new("*", "VirtualNetwork", "8080,5701"));
            // https://learn.microsoft.com/azure/container-apps/firewall-integration#nsg-allow-rules
            case "containerApps":
                return Needs(new("Tcp", "AzureLoadBalancer", "30000-32767"), new("Tcp", Own, "*"));
            // https://learn.microsoft.com/azure/postgresql/network/concepts-networking-private
            case "postgres":
                return Needs(new InboundNeed("Tcp", Own, "5432"));
            // Azure pone y mantiene sus reglas de gestión.
            // https://learn.microsoft.com/azure/azure-sql/managed-instance/subnet-service-aided-configuration-enable
            case "sqlManagedInstance":
                return Nothing;
            // https://learn.microsoft.com/azure/databricks/security/network/classic/vnet-inject#network-security-group-rules
            case "databricks":
                return Needs(new InboundNeed("*", "VirtualNetwork", "*"));
            // https://learn.microsoft.com/azure/aks/concepts-network#network-security-groups
            case "aks":
                return n.Get("networkPlugin") switch
                {
                    "cni" => Needs(new InboundNeed("*", Own, "*")),
                    null => No("no se ha declarado su plugin de red"),
                    _ => No("necesita además el rango de sus pods, que no está en el diagrama"),
                };
            default:
                return No("no se conoce todo el tráfico de entrada que necesita");
        }
    }

    /// <summary>Puertos que hay que abrir en la subnet para llegar a un puerto del servicio.</summary>
    public static string Ports(Node host, int port)
    {
        var own = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // El proxy de Container Apps escucha en otros puertos detrás de su balanceador interno.
        return host.Service != "containerApps" ? own
            : port == 443 ? "443,31443"
            : port == 80 ? "80,31080"
            : own + ",30000-32767";
    }
}
