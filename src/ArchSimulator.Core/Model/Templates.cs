using ArchSimulator.Core.Catalog;

namespace ArchSimulator.Core.Model;

/// <summary>Constructor compacto de arquitecturas, usado por las plantillas y los tests.</summary>
public sealed class ArchBuilder(string name)
{
    public Architecture Arch { get; } = new() { Name = name };

    public ArchBuilder Meta(string region, string criticality, string classification, double rto, double rpo, string? secondary = null)
    {
        Arch.Meta = new()
        {
            PrimaryRegion = region,
            Criticality = criticality,
            DataClassification = classification,
            RtoHours = rto,
            RpoHours = rpo,
            SecondaryRegion = secondary,
        };
        return this;
    }

    /// <summary>props: "clave=valor". Los saltos de línea se admiten dentro del valor.</summary>
    public ArchBuilder Node(string id, string service, string? parent = null, string? name = null, params string[] props)
    {
        _ = ServiceCatalog.Get(service);
        Arch.Nodes.Add(
            new()
            {
                Id = id,
                Service = service,
                Parent = parent,
                Name = name ?? id,
                Props = Parse(props),
            }
        );
        return this;
    }

    public ArchBuilder Link(LinkKind kind, string from, string to, params string[] props)
    {
        if (Arch.Find(from) is null || Arch.Find(to) is null)
            throw new ArgumentException($"Enlace {from}->{to} con extremos inexistentes.");
        Arch.Links.Add(
            new()
            {
                Id = Arch.NewId(kind.ToString().ToLowerInvariant()),
                Kind = kind,
                From = from,
                To = to,
                Props = Parse(props),
            }
        );
        return this;
    }

    private static Dictionary<string, string> Parse(string[] props) => props.Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
}

public static class Templates
{
    public static readonly IReadOnlyList<(string Id, string Name, string Description, Func<Architecture> Create)> All =
    [
        ("hub-spoke", "Hub-spoke con Azure Firewall", "Dos spokes que se comunican por el firewall del hub, con conexión on-premises.", HubSpoke),
        ("web-paas", "Web zonal con PaaS privado", "Front Door, App Service, SQL y Key Vault por private endpoint.", WebPaas),
        ("agent-rag", "Agente de IA con RAG", "Agente de Foundry en red privada con AI Search, MCP y AI Gateway.", () => Agent(false)),
        (
            "agent-regions",
            "Agente con Foundry en otra región",
            "Todo en Spain Central y Foundry en Sweden Central por sus modelos, con dos VNets conectadas por peering.",
            () => Agent(true)
        ),
    ];

    private const LinkKind T = LinkKind.Traffic,
        A = LinkKind.Association,
        D = LinkKind.DnsLink,
        P = LinkKind.PrivateEndpoint,
        R = LinkKind.Rbac;

    private static ArchBuilder Platform(ArchBuilder b) =>
        b.Node("entra", "entraId", null, "Entra ID", "mfa=true", "conditionalAccess=true", "pim=true", "breakGlass=true")
            .Node("policy", "policy", null, "Azure Policy", "effect=deny", "initiatives=Diagnósticos a Log Analytics, Microsoft Cloud Security Benchmark")
            .Node("defender", "defender", null, "Defender for Cloud", "allPlans=true", "aiThreatProtection=true")
            .Node("logs", "logAnalytics", null, "log-central", "retentionDays=90", "localAuth=disabled")
            .Node("sentinel", "sentinel", null, "Sentinel")
            .Node("alerts", "monitor", null, "Alertas", "alerts=true", "serviceHealth=true")
            .Link(A, "sentinel", "logs");

    public static Architecture HubSpoke()
    {
        const string toFw = "0.0.0.0/0 VirtualAppliance 10.0.0.4\n10.0.0.0/8 VirtualAppliance 10.0.0.4";
        var b = Platform(new ArchBuilder("Hub-spoke con Azure Firewall").Meta("spaincentral", "high", "internal", 8, 4))
            .Node("onprem", "onPremises", null, "Sede central", "cidr=192.168.0.0/16", "dnsForwarding=true")
            .Node("mg", "managementGroup", null, "mg-corp")
            .Node("sub-conn", "subscription", "mg", "sub-connectivity", "purpose=connectivity", "budget=true")
            .Node("rg-hub", "resourceGroup", "sub-conn", "rg-hub", "deleteLock=true", "tags=owner=redes")
            .Node("hub", "vnet", "rg-hub", "vnet-hub", "addressSpace=10.0.0.0/16", "flowLogs=true")
            .Node("s-fw", "subnet", "hub", "AzureFirewallSubnet", "prefix=10.0.0.0/26")
            .Node("s-gw", "subnet", "hub", "GatewaySubnet", "prefix=10.0.1.0/27")
            .Node("s-bas", "subnet", "hub", "AzureBastionSubnet", "prefix=10.0.2.0/26")
            .Node(
                "fw",
                "azureFirewall",
                "s-fw",
                "afw-hub",
                "sku=Standard",
                "zoneRedundant=true",
                "publicIp=true",
                "threatIntel=deny",
                "dnsProxy=true",
                "rules=Allow Tcp 10.1.0.0/16 10.2.0.0/16 443\nAllow Tcp 192.168.0.0/16 10.1.0.0/16 443\nAllow Https 10.0.0.0/8 *.microsoft.com 443"
            )
            .Node("gw", "vpnGateway", "s-gw", "vgw-hub", "sku=VpnGw2AZ", "zoneRedundant=true", "activeActive=true")
            .Node("bas", "bastion", "s-bas", "bas-hub", "sku=Standard", "zoneRedundant=true", "publicIp=true")
            .Node("sub-work", "subscription", "mg", "sub-workloads", "purpose=workload", "budget=true")
            .Node("rg-app", "resourceGroup", "sub-work", "rg-app", "deleteLock=true", "tags=owner=aplicaciones")
            .Node("spoke1", "vnet", "rg-app", "vnet-frontal", "addressSpace=10.1.0.0/16", "flowLogs=true")
            .Node("s-web", "subnet", "spoke1", "snet-web", "prefix=10.1.0.0/24")
            .Node(
                "web",
                "vmss",
                "s-web",
                "vmss-web",
                "os=linux",
                "zones=3",
                "instances=3",
                "autoscale=true",
                "publicIp=false",
                "identity=system",
                "secrets=none",
                "diskEncryption=true",
                "patching=automatic",
                "listenPorts=443"
            )
            .Node("spoke2", "vnet", "rg-app", "vnet-backend", "addressSpace=10.2.0.0/16", "flowLogs=true")
            .Node("s-api", "subnet", "spoke2", "snet-api", "prefix=10.2.0.0/24")
            .Node(
                "api",
                "vmss",
                "s-api",
                "vmss-api",
                "os=linux",
                "zones=3",
                "instances=3",
                "autoscale=true",
                "publicIp=false",
                "identity=system",
                "secrets=none",
                "diskEncryption=true",
                "patching=automatic",
                "listenPorts=443"
            )
            .Node("nsg-web", "nsg", null, "nsg-web", "rules=100 Allow Inbound Tcp 192.168.0.0/16 * 443\n4000 Deny Inbound * * * *")
            .Node("nsg-api", "nsg", null, "nsg-api", "rules=100 Allow Inbound Tcp 10.1.0.0/24 * 443\n4000 Deny Inbound * * * *")
            .Node("nsg-bas", "nsg", null, "nsg-bastion", "rules=100 Allow Inbound Tcp Internet * 443")
            .Node("rt-web", "routeTable", null, "rt-web", "routes=" + toFw, "bgpPropagation=disabled")
            .Node("rt-api", "routeTable", null, "rt-api", "routes=" + toFw, "bgpPropagation=disabled")
            .Node(
                "rt-gw",
                "routeTable",
                null,
                "rt-gateway",
                "routes=10.1.0.0/16 VirtualAppliance 10.0.0.4\n10.2.0.0/16 VirtualAppliance 10.0.0.4",
                "bgpPropagation=enabled"
            )
            .Node("ddos", "ddosProtection", null, "ddos-plan")
            .Node("appi", "appInsights", null, "appi-corp", "localAuth=disabled")
            .Link(A, "nsg-web", "s-web")
            .Link(A, "nsg-api", "s-api")
            .Link(A, "nsg-bas", "s-bas")
            .Link(A, "rt-web", "s-web")
            .Link(A, "rt-api", "s-api")
            .Link(A, "rt-gw", "s-gw")
            .Link(A, "ddos", "hub")
            .Link(A, "appi", "logs")
            .Link(LinkKind.Peering, "hub", "spoke1", "allowForwardedTraffic=true", "gatewayTransit=true")
            .Link(LinkKind.Peering, "hub", "spoke2", "allowForwardedTraffic=true", "gatewayTransit=true")
            .Link(A, "onprem", "gw")
            .Link(T, "web", "api", "protocol=Tcp", "port=443", "encrypted=true")
            .Link(T, "onprem", "web", "protocol=Tcp", "port=443", "encrypted=true")
            .Link(LinkKind.Diagnostics, "fw", "logs");
        return AutoLayout.Arrange(b.Arch);
    }

    public static Architecture WebPaas()
    {
        var b = Platform(new ArchBuilder("Web zonal con PaaS privado").Meta("spaincentral", "high", "confidential", 4, 1, "swedencentral"))
            .Node("users", "internet", null, "Usuarios")
            .Node("afd", "frontDoor", null, "afd-web", "sku=Premium", "wafMode=prevention", "minTls=1.2", "privateOrigin=true")
            .Node("mg", "managementGroup", null, "mg-corp")
            .Node("sub", "subscription", "mg", "sub-web-prod", "purpose=workload", "budget=true")
            .Node("rg", "resourceGroup", "sub", "rg-web-prod", "deleteLock=true", "tags=owner=web")
            .Node("vnet", "vnet", "rg", "vnet-web", "addressSpace=10.10.0.0/16", "flowLogs=true")
            .Node(
                "s-int",
                "subnet",
                "vnet",
                "snet-integracion",
                "prefix=10.10.1.0/26",
                "delegation=Microsoft.Web/serverFarms",
                "defaultOutboundAccess=disabled"
            )
            .Node("s-pe", "subnet", "vnet", "snet-endpoints", "prefix=10.10.2.0/24", "privateEndpointPolicies=nsg", "defaultOutboundAccess=disabled")
            .Node(
                "app",
                "appService",
                "rg",
                "app-web",
                "os=linux",
                "sku=P1v4",
                "zoneRedundant=true",
                "instances=3",
                "autoscale=true",
                "publicNetworkAccess=disabled",
                "identity=system",
                "secrets=none",
                "minTls=1.2",
                "httpsOnly=true",
                "deploymentSlots=true",
                "basicAuthPublishing=false",
                "healthCheck=true"
            )
            .Node(
                "sql",
                "sqlDatabase",
                "rg",
                "sql-web",
                "sku=BusinessCritical",
                "zoneRedundant=true",
                "publicNetworkAccess=disabled",
                "localAuth=disabled",
                "minTls=1.2",
                "backup=true",
                "geoReplication=true",
                "customerManagedKey=true",
                "auditing=true",
                "defenderEnabled=true"
            )
            .Node(
                "kv",
                "keyVault",
                "rg",
                "kv-web",
                "sku=premium",
                "publicNetworkAccess=disabled",
                "authorization=rbac",
                "purgeProtection=true",
                "rotation=true"
            )
            .Node("pe-sql", "privateEndpoint", "s-pe", "pe-sql", "groupId=sqlServer", "approval=approved")
            .Node("pe-kv", "privateEndpoint", "s-pe", "pe-kv", "groupId=vault", "approval=approved")
            .Node("dns-sql", "privateDnsZone", null, "dns-sql", "zoneName=privatelink.database.windows.net")
            .Node("dns-kv", "privateDnsZone", null, "dns-kv", "zoneName=privatelink.vaultcore.azure.net")
            .Node("nsg-int", "nsg", null, "nsg-integracion", "rules=100 Allow Outbound Tcp * 10.10.2.0/24 443,1433")
            .Node("nsg-pe", "nsg", null, "nsg-endpoints", "rules=100 Allow Inbound Tcp 10.10.1.0/26 * 443,1433\n4000 Deny Inbound * * * *")
            .Node("nat", "natGateway", null, "nat-web", "sku=StandardV2", "zoneRedundant=true")
            .Node("appi", "appInsights", null, "appi-web", "localAuth=disabled")
            .Link(LinkKind.VnetIntegration, "app", "s-int", "routeAll=true")
            .Link(A, "nsg-int", "s-int")
            .Link(A, "nsg-pe", "s-pe")
            .Link(A, "nat", "s-int")
            .Link(A, "appi", "logs")
            .Link(P, "pe-sql", "sql")
            .Link(P, "pe-kv", "kv")
            .Link(D, "pe-sql", "dns-sql")
            .Link(D, "pe-kv", "dns-kv")
            .Link(D, "dns-sql", "vnet")
            .Link(D, "dns-kv", "vnet")
            .Link(T, "users", "afd", "protocol=Tcp", "port=443", "encrypted=true")
            .Link(T, "afd", "app", "protocol=Tcp", "port=443", "encrypted=true")
            .Link(T, "app", "sql", "protocol=Tcp", "port=1433", "auth=managedIdentity", "encrypted=true")
            .Link(T, "app", "kv", "protocol=Tcp", "port=443", "auth=managedIdentity", "encrypted=true")
            .Link(R, "app", "sql", "role=db_datawriter")
            .Link(R, "app", "kv", "role=Key Vault Secrets User");
        return AutoLayout.Arrange(b.Arch);
    }

    /// <param name="apart">Foundry y sus agentes en Sweden Central, y lo demás en Spain Central.</param>
    private static Architecture Agent(bool apart)
    {
        var b = Platform(
                new ArchBuilder(apart ? "Agente con Foundry en otra región" : "Agente de IA con RAG").Meta(
                    apart ? "spaincentral" : "swedencentral",
                    "high",
                    "confidential",
                    8,
                    4
                )
            )
            .Node("mg", "managementGroup", null, "mg-corp")
            .Node("sub", "subscription", "mg", "sub-ai-prod", "purpose=workload", "budget=true")
            .Node("rg", "resourceGroup", "sub", "rg-ai-prod", "deleteLock=true", "tags=owner=ia")
            .Node("vnet", "vnet", "rg", "vnet-ai", "addressSpace=10.20.0.0/16", "flowLogs=true")
            .Node("s-app", "subnet", "vnet", "snet-app", "prefix=10.20.0.0/26", "delegation=Microsoft.App/environments", "defaultOutboundAccess=disabled")
            .Node(
                "s-agent",
                "subnet",
                apart ? "vnet-ia" : "vnet",
                "snet-agentes",
                apart ? "prefix=10.21.1.0/24" : "prefix=10.20.1.0/24",
                "delegation=Microsoft.App/environments",
                "defaultOutboundAccess=disabled"
            )
            .Node("s-pe", "subnet", "vnet", "snet-endpoints", "prefix=10.20.2.0/24", "privateEndpointPolicies=nsg", "defaultOutboundAccess=disabled")
            .Node("s-mcp", "subnet", "vnet", "snet-mcp", "prefix=10.20.3.0/24", "defaultOutboundAccess=disabled");
        if (apart)
            // Azure exige que la VNet de los agentes esté en la región y la suscripción de Foundry.
            b.Node("rg-ia", "resourceGroup", "sub", "rg-foundry-prod", "region=swedencentral", "deleteLock=true", "tags=owner=ia")
                .Node("vnet-ia", "vnet", "rg-ia", "vnet-agentes", "addressSpace=10.21.0.0/16", "flowLogs=true")
                // Un NSG y un NAT Gateway solo sirven a VNets de su región.
                .Node("nsg-ia", "nsg", "rg-ia", "nsg-agentes", "rules=100 Allow Inbound Tcp VirtualNetwork * 443\n4000 Deny Inbound * * * *")
                .Node("nat-ia", "natGateway", "rg-ia", "nat-agentes", "sku=StandardV2", "zoneRedundant=true");
        b.Node(
                "chat",
                "containerApps",
                "s-app",
                "ca-chat",
                "zoneRedundant=true",
                "instances=3",
                "publicNetworkAccess=disabled",
                "publicIp=false",
                "identity=system",
                "secrets=none",
                "httpsOnly=true",
                "healthCheck=true"
            )
            .Node(
                "foundry",
                "foundryAccount",
                apart ? "rg-ia" : "rg",
                "aif-corp",
                "publicNetworkAccess=disabled",
                "localAuth=disabled",
                "identity=system",
                "customerManagedKey=true"
            )
            .Node("project", "foundryProject", "foundry", "proj-asistente", "identity=system", "tracing=true", "evaluations=true")
            .Node(
                "model",
                "foundryModel",
                "foundry",
                "modelo-chat",
                apart ? "model=gpt-5.1 2025-11-13" : "model=(indica modelo y versión)",
                "deploymentType=dataZoneStandard",
                "contentFilter=custom",
                "tpmLimit=200",
                "upgradePolicy=manual"
            )
            .Node(
                "agent",
                "agentService",
                "foundry",
                "agente-soporte",
                "agentIdentity=dedicated",
                "userContext=obo",
                "setup=customerOwned",
                "humanApproval=writeActions",
                "promptShields=true",
                "tracing=true",
                "evaluations=true",
                "maxSteps=15",
                "canWrite=true",
                "handlesSensitiveData=true"
            )
            .Node(
                "search",
                "aiSearch",
                "rg",
                "srch-corp",
                "sku=S1",
                "instances=3",
                "publicNetworkAccess=disabled",
                "localAuth=disabled",
                "identity=system",
                "customerManagedKey=true",
                "documentAccess=native"
            )
            .Node(
                "docs",
                "storage",
                "rg",
                "stdocs",
                "sku=ZRS",
                "publicNetworkAccess=disabled",
                "localAuth=disabled",
                "minTls=1.2",
                "anonymousAccess=false",
                "softDelete=true",
                "versioning=true",
                "customerManagedKey=true"
            )
            .Node("kv", "keyVault", "rg", "kv-ai", "sku=premium", "publicNetworkAccess=disabled", "authorization=rbac", "purgeProtection=true", "rotation=true")
            .Node(
                "mcp",
                "mcpServer",
                "s-mcp",
                "mcp-tickets",
                "auth=entraObo",
                "toolScope=allowlist",
                "canWrite=true",
                "trust=firstParty",
                "publicNetworkAccess=disabled",
                "publicIp=false",
                "identity=system",
                "logging=true"
            )
            .Node("pe-ai", "privateEndpoint", "s-pe", "pe-foundry", "groupId=account", "approval=approved")
            .Node("pe-srch", "privateEndpoint", "s-pe", "pe-search", "groupId=searchService", "approval=approved")
            .Node("pe-st", "privateEndpoint", "s-pe", "pe-storage", "groupId=blob", "approval=approved")
            .Node("pe-kv", "privateEndpoint", "s-pe", "pe-kv", "groupId=vault", "approval=approved")
            .Node("dns-ai", "privateDnsZone", null, "dns-foundry", "zoneName=privatelink.services.ai.azure.com")
            .Node("dns-srch", "privateDnsZone", null, "dns-search", "zoneName=privatelink.search.windows.net")
            .Node("dns-st", "privateDnsZone", null, "dns-blob", "zoneName=privatelink.blob.core.windows.net")
            .Node("dns-kv", "privateDnsZone", null, "dns-kv", "zoneName=privatelink.vaultcore.azure.net")
            .Node("nsg-ai", "nsg", null, "nsg-ai", "rules=100 Allow Inbound Tcp VirtualNetwork * 443\n4000 Deny Inbound * * * *")
            .Node("nat", "natGateway", null, "nat-ai", "sku=StandardV2", "zoneRedundant=true")
            .Node("appi", "appInsights", null, "appi-ai", "localAuth=disabled")
            .Link(LinkKind.VnetIntegration, "agent", "s-agent")
            .Link(A, "appi", "logs")
            .Link(A, "nat", "s-app")
            .Link(A, apart ? "nat-ia" : "nat", "s-agent")
            .Link(A, "nat", "s-mcp")
            .Link(A, "nsg-ai", "s-app")
            .Link(A, apart ? "nsg-ia" : "nsg-ai", "s-agent")
            .Link(A, "nsg-ai", "s-pe")
            .Link(A, "nsg-ai", "s-mcp")
            .Link(P, "pe-ai", "foundry")
            .Link(P, "pe-srch", "search")
            .Link(P, "pe-st", "docs")
            .Link(P, "pe-kv", "kv")
            .Link(D, "pe-ai", "dns-ai")
            .Link(D, "pe-srch", "dns-srch")
            .Link(D, "pe-st", "dns-st")
            .Link(D, "pe-kv", "dns-kv")
            .Link(D, "dns-ai", "vnet")
            .Link(D, "dns-srch", "vnet")
            .Link(D, "dns-st", "vnet")
            .Link(D, "dns-kv", "vnet")
            .Link(T, "chat", "agent", "port=443", "auth=obo", "encrypted=true")
            .Link(T, "agent", "search", "port=443", "auth=managedIdentity", "encrypted=true")
            .Link(T, "agent", "docs", "port=443", "auth=managedIdentity", "encrypted=true")
            .Link(T, "agent", "mcp", "port=443", "auth=obo", "encrypted=true")
            .Link(LinkKind.AgentTool, "agent", "search", "access=read")
            .Link(LinkKind.AgentTool, "agent", "mcp", "access=write", "requiresApproval=true")
            .Link(R, "agent", "search", "role=Search Index Data Reader")
            .Link(R, "agent", "docs", "role=Storage Blob Data Contributor")
            .Link(R, "chat", "foundry", "role=Azure AI User")
            .Link(R, "foundry", "kv", "role=Key Vault Crypto User");
        if (!apart)
            return AutoLayout.Arrange(b.Arch);
        b.Link(LinkKind.Peering, "vnet", "vnet-ia", "allowForwardedTraffic=false");
        // Los agentes resuelven los nombres privados desde su propia VNet.
        foreach (var zone in new[] { "dns-ai", "dns-srch", "dns-st", "dns-kv" })
            b.Link(D, zone, "vnet-ia");
        return AutoLayout.Arrange(b.Arch);
    }
}
