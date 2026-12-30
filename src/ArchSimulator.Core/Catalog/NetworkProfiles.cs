namespace ArchSimulator.Core.Catalog;

/// <summary>Injection: vive en la subnet. Integration: solo sale por ella. PrivateEndpoint: se entra por una IP privada.</summary>
public enum NetKind
{
    Injection,
    Integration,
    PrivateEndpoint,
}

/// <summary>Con quién puede compartir subnet.</summary>
public enum SubnetSharing
{
    Any,

    /// <summary>Solo con recursos de la misma delegación o, si no la hay, del mismo servicio.</summary>
    SameService,
    OneInstance,
}

/// <summary>Un modo de red de un servicio, con los planes que lo admiten y lo que exige a la subnet.</summary>
/// <param name="Skus">Planes que lo admiten. Null: no depende del plan.</param>
public sealed record NetMode(NetKind Kind, string Url, string[]? Skus = null)
{
    public string? Delegation { get; init; }

    /// <summary>La subnet no puede estar delegada en ningún servicio.</summary>
    public bool ForbidsDelegation { get; init; }

    /// <summary>La subnet no puede ser más pequeña que este prefijo.</summary>
    public int? MinPrefix { get; init; }
    public int? RecommendedPrefix { get; init; }
    public SubnetSharing Sharing { get; init; }

    /// <summary>Subnets que ocupa cada recurso.</summary>
    public int Subnets { get; init; } = 1;

    /// <summary>En este modo, el servicio no admite además private endpoints.</summary>
    public bool ExcludesPrivateEndpoint { get; init; }

    /// <summary>Sin «routeAll», el tráfico hacia direcciones públicas no pasa por la VNet.</summary>
    public bool RouteAllMatters { get; init; }
}

/// <summary>
/// Qué admite cada servicio y en qué plan. Es la única fuente: la usan las reglas, el trazador, la exportación y las recomendaciones.
/// Lo que la documentación no limita no se restringe aquí.
/// </summary>
public static class NetworkProfiles
{
    private const string L = "https://learn.microsoft.com/azure/";
    private const string Web = "Microsoft.Web/serverFarms";
    private const string App = "Microsoft.App/environments";

    private static NetMode In(string url, params string[] skus) => new(NetKind.Injection, L + url, skus.Length == 0 ? null : skus);

    private static NetMode Out(string url, params string[] skus) => new(NetKind.Integration, L + url, skus.Length == 0 ? null : skus);

    private static NetMode Pe(string url, params string[] skus) => new(NetKind.PrivateEndpoint, L + url, skus);

    private static NetMode[] Apim(params string[] privateEndpoint) =>
        [
            In("api-management/virtual-network-injection-resources", "Premium", "Developer") with
            {
                ForbidsDelegation = true,
                MinPrefix = 29,
                ExcludesPrivateEndpoint = true,
            },
            In("api-management/inject-vnet-v2", "PremiumV2") with
            {
                Delegation = "Microsoft.ApiManagement/service",
                MinPrefix = 27,
                RecommendedPrefix = 24,
                Sharing = SubnetSharing.OneInstance,
            },
            Out("api-management/integrate-vnet-outbound", "PremiumV2") with
            {
                Delegation = "Microsoft.ApiManagement/service",
                MinPrefix = 27,
                RecommendedPrefix = 24,
                Sharing = SubnetSharing.OneInstance,
            },
            Out("api-management/integrate-vnet-outbound", "StandardV2") with
            {
                Delegation = Web,
                MinPrefix = 27,
                RecommendedPrefix = 24,
                Sharing = SubnetSharing.OneInstance,
            },
            Pe("api-management/private-endpoint", privateEndpoint),
        ];

    // La misma subnet, tanto si se dibuja dentro como si se conecta por integración.
    private static NetMode[] Environment(string url) =>
        [.. new[] { In(url), Out(url) }.Select(m => m with { Delegation = App, MinPrefix = 27, Sharing = SubnetSharing.OneInstance })];

    private static readonly NetMode Agents = Out("foundry/agents/how-to/virtual-networks") with
    {
        Delegation = App,
        MinPrefix = 27,
        RecommendedPrefix = 24,
        Sharing = SubnetSharing.OneInstance,
    };

    private static NetMode Named(string url, int min, int? recommended = null) =>
        In(url) with
        {
            MinPrefix = min,
            RecommendedPrefix = recommended,
            Sharing = SubnetSharing.SameService,
        };

    private static readonly Dictionary<string, NetMode[]> ByService = new()
    {
        ["azureFirewall"] = [Named("firewall/firewall-faq", 26)],
        ["applicationGateway"] = [Named("application-gateway/configuration-infrastructure", 26, 24)],
        ["bastion"] = [Named("bastion/configuration-settings", 26)],
        ["vpnGateway"] = [Named("vpn-gateway/vpn-gateway-about-vpn-gateway-settings", 27)],
        ["expressRouteGateway"] = [Named("expressroute/expressroute-about-virtual-network-gateways", 27)],
        ["dnsResolver"] = [Named("dns/dns-private-resolver-overview", 28) with { Delegation = "Microsoft.Network/dnsResolvers" }],
        ["sqlManagedInstance"] =
        [
            Named("azure-sql/managed-instance/connectivity-architecture-overview", 27) with
            {
                Delegation = "Microsoft.Sql/managedInstances",
            },
        ],
        ["netAppFiles"] = [Named("azure-netapp-files/azure-netapp-files-delegate-subnet", 28, 26) with { Delegation = "Microsoft.Netapp/volumes" }],
        ["postgres"] =
        [
            Named("postgresql/network/concepts-networking-private", 28) with
            {
                Delegation = "Microsoft.DBforPostgreSQL/flexibleServers",
                ExcludesPrivateEndpoint = true,
            },
        ],
        ["mysql"] =
        [
            Named("mysql/flexible-server/concepts-networking-vnet", 29) with
            {
                Delegation = "Microsoft.DBforMySQL/flexibleServers",
                ExcludesPrivateEndpoint = true,
            },
        ],
        ["containerInstance"] =
        [
            Named("container-instances/container-instances-virtual-network-concepts", 29, 24) with
            {
                Delegation = "Microsoft.ContainerInstance/containerGroups",
            },
        ],
        ["containerApps"] = Environment("container-apps/custom-virtual-networks"),
        ["mcpServer"] = [In("foundry/agents/how-to/mcp-authentication"), Out("foundry/agents/how-to/mcp-authentication")],
        ["batch"] = [Out("batch/batch-virtual-network")],
        ["databricks"] =
        [
            Out("databricks/security/network/classic/vnet-inject") with
            {
                Delegation = "Microsoft.Databricks/workspaces",
                MinPrefix = 26,
                Sharing = SubnetSharing.OneInstance,
                Subnets = 2,
            },
            Pe("databricks/security/network/concepts/private-link", "Premium"),
        ],
        ["foundryAccount"] = [Agents],
        ["agentService"] = [Agents],
        ["appService"] =
        [
            Out("app-service/overview-vnet-integration", "Basic", "Standard", "Premium", "PremiumV2", "PremiumV3", "PremiumV4", "ElasticPremium") with
            {
                Delegation = Web,
                MinPrefix = 28,
                RecommendedPrefix = 26,
                Sharing = SubnetSharing.SameService,
                RouteAllMatters = true,
            },
            // El plan Isolated es un App Service Environment: ocupa la subnet entera.
            Out("app-service/environment/networking", "IsolatedV2") with
            {
                Delegation = "Microsoft.Web/hostingEnvironments",
                MinPrefix = 27,
                RecommendedPrefix = 24,
                Sharing = SubnetSharing.SameService,
            },
            Pe("app-service/overview-private-endpoint", "Basic", "Standard", "PremiumV2", "PremiumV3", "PremiumV4", "ElasticPremium", "IsolatedV2"),
        ],
        ["functionApp"] =
        [
            Out("azure-functions/functions-networking-options", "FlexConsumption") with
            {
                Delegation = App,
                MinPrefix = 27,
                RecommendedPrefix = 27,
                Sharing = SubnetSharing.SameService,
            },
            Out("azure-functions/functions-networking-options", "Premium", "Dedicated") with
            {
                Delegation = Web,
                MinPrefix = 28,
                RecommendedPrefix = 26,
                Sharing = SubnetSharing.SameService,
                RouteAllMatters = true,
            },
            Pe("azure-functions/functions-networking-options", "FlexConsumption", "Premium", "Dedicated"),
        ],
        ["logicApp"] =
        [
            Out("logic-apps/secure-single-tenant-workflow-virtual-network-private-endpoint", "Standard") with
            {
                Delegation = Web,
                MinPrefix = 28,
                RecommendedPrefix = 26,
                Sharing = SubnetSharing.SameService,
                RouteAllMatters = true,
            },
            Pe("logic-apps/secure-single-tenant-workflow-virtual-network-private-endpoint", "Standard"),
        ],
        ["apim"] = Apim("PremiumV2", "Premium", "StandardV2", "Standard", "Basic", "Developer"),
        ["aiGateway"] = Apim("PremiumV2", "Premium", "StandardV2", "Standard", "Developer"),
        ["staticWebApp"] = [Pe("static-web-apps/private-endpoint", "Standard")],
        ["acr"] = [Pe("container-registry/container-registry-private-link", "Premium")],
        ["serviceBus"] = [Pe("service-bus-messaging/private-link-service", "Premium")],
        ["eventHubs"] = [Pe("event-hubs/private-link-service", "Premium", "Dedicated", "Standard")],
        ["signalR"] = [Pe("azure-signalr/howto-private-endpoints", "Premium", "Standard")],
        ["webPubSub"] = [Pe("azure-web-pubsub/howto-secure-private-endpoints", "Premium", "Standard")],
        ["appConfig"] = [Pe("azure-app-configuration/concept-private-endpoint", "Premium", "Standard", "Developer")],
        ["aiSearch"] = [Pe("search/service-create-private-endpoint", "Basic", "S1", "S2", "S3", "L1", "L2", "Serverless")],
    };

    public static IReadOnlyDictionary<string, NetMode[]> All => ByService;

    public static IEnumerable<NetMode> Of(string service, NetKind kind) => ByService.GetValueOrDefault(service, []).Where(m => m.Kind == kind);
}
