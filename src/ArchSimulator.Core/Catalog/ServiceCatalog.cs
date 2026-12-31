using static ArchSimulator.Core.Catalog.Category;
using static ArchSimulator.Core.Catalog.Placement;

namespace ArchSimulator.Core.Catalog;

public static class ServiceCatalog
{
    private const string L = "https://learn.microsoft.com/azure/";

    private static PropDef B(string k, string l, string? h = null) => new(k, l, PropType.Bool, null, h);

    private static PropDef E(string k, string l, params string[] o) => new(k, l, PropType.Enum, o);

    private static PropDef T(string k, string l, string? h = null) => new(k, l, PropType.Text, null, h);

    /// <summary>Texto libre con sugerencias.</summary>
    private static PropDef S(string k, string l, string h, params string[] o) => new(k, l, PropType.Text, null, h) { Suggestions = o };

    private static PropDef I(string k, string l, string? h = null) => new(k, l, PropType.Int, null, h);

    private static PropDef Lines(string k, string l, string h) => new(k, l, PropType.Lines, null, h);

    // Planes y tamaños que se sugieren, contrastados con Microsoft Learn y la lista de precios en diciembre de 2026.
    private static readonly string[] MachineSizes =
    [
        "Standard_B2als_v2",
        "Standard_B2s_v2",
        "Standard_B4s_v2",
        "Standard_D2s_v5",
        "Standard_D4s_v5",
        "Standard_D8s_v5",
        "Standard_D16s_v5",
        "Standard_D2as_v5",
        "Standard_D4as_v5",
        "Standard_D8as_v5",
        "Standard_D2ds_v5",
        "Standard_D4ds_v5",
        "Standard_D8ds_v5",
        "Standard_D2s_v6",
        "Standard_D4s_v6",
        "Standard_D8s_v6",
        "Standard_D16s_v6",
        "Standard_D4ds_v6",
        "Standard_D8ds_v6",
        "Standard_E2s_v5",
        "Standard_E4s_v5",
        "Standard_E8s_v5",
        "Standard_E4as_v5",
        "Standard_E8as_v5",
        "Standard_E4s_v6",
        "Standard_E8s_v6",
        "Standard_F2s_v2",
        "Standard_F4s_v2",
        "Standard_F8s_v2",
        "Standard_F4as_v6",
        "Standard_F8as_v6",
    ];

    private static readonly string[] AppPlans =
    [
        "F1",
        "B1",
        "B2",
        "B3",
        "S1",
        "S2",
        "S3",
        "P0v3",
        "P1v3",
        "P2v3",
        "P3v3",
        "P0v4",
        "P1v4",
        "P2v4",
        "P3v4",
        "I1v2",
        "I2v2",
        "I3v2",
        "I4v2",
        "I5v2",
        "I6v2",
    ];

    private static readonly string[] SqlLevels =
    [
        "Basic",
        "S0",
        "S1",
        "S2",
        "S3",
        "S4",
        "S6",
        "S7",
        "S9",
        "S12",
        "P1",
        "P2",
        "P4",
        "P6",
        "P11",
        "P15",
        "GP_S_Gen5_1",
        "GP_S_Gen5_2",
        "GP_S_Gen5_4",
        "GP_S_Gen5_8",
        "GP_Gen5_2",
        "GP_Gen5_4",
        "GP_Gen5_8",
        "GP_Gen5_16",
        "GP_Gen5_32",
        "GP_Gen5_40",
        "GP_Gen5_80",
        "BC_Gen5_2",
        "BC_Gen5_4",
        "BC_Gen5_8",
        "BC_Gen5_16",
        "BC_Gen5_32",
        "BC_Gen5_40",
        "BC_Gen5_80",
        "HS_Gen5_2",
        "HS_Gen5_4",
        "HS_Gen5_8",
        "HS_Gen5_16",
        "HS_Gen5_32",
        "HS_Gen5_40",
        "HS_Gen5_80",
    ];

    private static readonly string[] PostgresSizes =
    [
        "B_Standard_B1ms",
        "B_Standard_B2s",
        "B_Standard_B2ms",
        "GP_Standard_D2ds_v5",
        "GP_Standard_D4ds_v5",
        "GP_Standard_D8ds_v5",
        "GP_Standard_D16ds_v5",
        "GP_Standard_D32ds_v5",
        "GP_Standard_D48ds_v5",
        "GP_Standard_D64ds_v5",
        "GP_Standard_D2ads_v5",
        "GP_Standard_D4ads_v5",
        "GP_Standard_D8ads_v5",
        "GP_Standard_D16ads_v5",
        "MO_Standard_E2ds_v5",
        "MO_Standard_E4ds_v5",
        "MO_Standard_E8ds_v5",
        "MO_Standard_E16ds_v5",
        "MO_Standard_E32ds_v5",
        "MO_Standard_E48ds_v5",
        "MO_Standard_E64ds_v5",
    ];

    private static readonly string[] MySqlSizes =
    [
        "B_Standard_B1ms",
        "B_Standard_B2s",
        "B_Standard_B2ms",
        "GP_Standard_D2ads_v5",
        "GP_Standard_D4ads_v5",
        "GP_Standard_D8ads_v5",
        "GP_Standard_D16ads_v5",
        "GP_Standard_D32ads_v5",
        "GP_Standard_D48ads_v5",
        "GP_Standard_D64ads_v5",
        "MO_Standard_E2ds_v4",
        "MO_Standard_E4ds_v4",
        "MO_Standard_E8ds_v4",
        "MO_Standard_E16ds_v4",
        "MO_Standard_E32ds_v4",
        "MO_Standard_E48ds_v4",
        "MO_Standard_E64ds_v4",
        "MO_Standard_E2ads_v5",
        "MO_Standard_E4ads_v5",
        "MO_Standard_E8ads_v5",
        "MO_Standard_E16ads_v5",
    ];

    private static readonly string[] RedisSizes =
    [
        "Balanced_B0",
        "Balanced_B1",
        "Balanced_B3",
        "Balanced_B5",
        "Balanced_B10",
        "Balanced_B20",
        "Balanced_B50",
        "Balanced_B100",
        "Balanced_B150",
        "Balanced_B250",
        "MemoryOptimized_M10",
        "MemoryOptimized_M20",
        "MemoryOptimized_M50",
        "MemoryOptimized_M100",
        "MemoryOptimized_M150",
        "MemoryOptimized_M250",
        "ComputeOptimized_X1",
        "ComputeOptimized_X3",
        "ComputeOptimized_X5",
        "ComputeOptimized_X10",
        "ComputeOptimized_X20",
        "ComputeOptimized_X50",
        "ComputeOptimized_X100",
    ];

    private static readonly string[] FabricSizes = ["F2", "F4", "F8", "F16", "F32", "F64", "F128", "F256", "F512", "F1024", "F2048"];

    private static readonly string[] KustoSizes =
    [
        "Dev(No SLA)_Standard_E2a_v4",
        "Standard_E2ads_v5",
        "Standard_E4ads_v5",
        "Standard_E8ads_v5",
        "Standard_E16ads_v5",
        "Standard_E2d_v5",
        "Standard_E4d_v5",
        "Standard_E8d_v5",
        "Standard_E16d_v5",
        "Standard_L8as_v3",
        "Standard_L16as_v3",
        "Standard_L32as_v3",
    ];

    private static readonly PropDef Os = E("os", "Sistema operativo", "linux", "windows");
    private static readonly PropDef Zr = B("zoneRedundant", "Redundancia de zona");
    private static readonly PropDef Pub = E("publicNetworkAccess", "Acceso público", "disabled", "selected", "enabled");
    private static readonly PropDef Nets = T(
        "allowedNetworks",
        "Redes permitidas",
        "Subnets, NAT o firewall por nombre, CIDR o AzureFrontDoor.Backend, separados por comas. Solo con acceso 'selected'."
    );
    private static readonly PropDef Local = E("localAuth", "Autenticación con claves o contraseñas", "disabled", "enabled");
    private static readonly PropDef Tls = E("minTls", "TLS mínimo", "1.3", "1.2", "1.1", "1.0");
    private static readonly PropDef PublicIp = B("publicIp", "Tiene IP pública");
    private static readonly PropDef Ip = T("ip", "IP privada", "Vacío: se asigna automáticamente.");
    private static readonly PropDef Region = T(
        "region",
        "Región",
        "Código de Azure, como spaincentral. Vacío: la de su grupo, su contenedor o la arquitectura."
    );
    private static readonly PropDef Geo = B("geoReplication", "Réplica en otra región");
    private static readonly PropDef Cmk = B("customerManagedKey", "Clave gestionada por el cliente (CMK)");
    private static readonly PropDef Instances = I("instances", "Instancias mínimas");
    private static readonly PropDef Mi = E("identity", "Managed identity", "system", "user", "none");
    private static readonly PropDef Ports = T("listenPorts", "Puertos en escucha", "Ejemplo: 443,8080");
    private static readonly PropDef ManagedEndpoints = T(
        "managedPrivateEndpoints",
        "Managed private endpoints",
        "Servicios a los que llega por su red gestionada, por nombre y separados por comas."
    );
    private static readonly PropDef Secrets = E("secrets", "Origen de los secretos", "none", "keyVault", "appSettings");

    /// <summary>Servicios que no se despliegan en una región. La ubicación en red no lo dice: un NSG no tiene, y es regional.</summary>
    public static readonly string[] Worldwide = ["frontDoor", "trafficManager", "privateDnsZone", "entraId", "monitor", "defender", "policy"];

    /// <summary>Viven donde lo que los contiene, no se despliegan o no tienen región.</summary>
    private static readonly string[] NoRegion =
    [
        .. Worldwide,
        "tenant",
        "managementGroup",
        "subscription",
        "subnet",
        "privateEndpoint",
        "internet",
        "onPremises",
        "externalApi",
        "pod",
        "containerApp",
        "foundryProject",
        "foundryModel",
        "agentService",
        // Se activa sobre un área de Log Analytics.
        "sentinel",
    ];

    private static readonly ServiceDefinition[] Declared =
    [
        // ---- Contenedores
        new("tenant", "Tenant de Entra", Contenedor, None)
        {
            Icon = "10342",
            IsContainer = true,
            Parents = ["-"],
            LearnUrl = L + "cloud-adoption-framework/ready/landing-zone/design-area/azure-ad-define",
        },
        new("managementGroup", "Management group", Contenedor, None)
        {
            Icon = "10011",
            IsContainer = true,
            Parents = ["tenant", "managementGroup"],
            LearnUrl = L + "governance/management-groups/overview",
        },
        new("subscription", "Suscripción", Contenedor, None)
        {
            Icon = "10002",
            IsContainer = true,
            Parents = ["tenant", "managementGroup"],
            Props = [E("purpose", "Propósito", "connectivity", "identity", "management", "workload", "sandbox"), B("budget", "Presupuesto con alertas")],
            LearnUrl = L + "cloud-adoption-framework/ready/landing-zone/design-area/resource-org-subscriptions",
        },
        new("resourceGroup", "Resource group", Contenedor, None)
        {
            Icon = "10007",
            IsContainer = true,
            Parents = ["subscription", "region"],
            Props = [B("deleteLock", "Bloqueo contra borrado"), T("tags", "Etiquetas", "owner=..., costCenter=...")],
            LearnUrl = L + "azure-resource-manager/management/manage-resource-groups-portal",
        },
        new("region", "Región", Contenedor, None)
        {
            Icon = "10116",
            IsContainer = true,
            Parents = ["subscription", "tenant", "managementGroup"],
            Props = [T("region", "Código de región", "Ejemplo: spaincentral")],
            LearnUrl = L + "reliability/regions-list",
        },
        new("vnet", "Virtual network", Contenedor, None)
        {
            Icon = "10061",
            IsContainer = true,
            Parents = ["region", "resourceGroup", "subscription", "tenant", "managementGroup"],
            Props =
            [
                new("addressSpace", "Espacio de direcciones", PropType.CidrList, null, "Ejemplo: 10.0.0.0/16"),
                T("dnsServers", "Servidores DNS", "Vacío o 'azure': DNS de Azure. Si no, IP o nombre del DNS Resolver o firewall."),
                B("encryption", "Cifrado de VNet"),
                B("flowLogs", "Flow logs de VNet"),
            ],
            LearnUrl = L + "virtual-network/virtual-networks-overview",
        },
        new("subnet", "Subnet", Contenedor, None)
        {
            Icon = "02742",
            IsContainer = true,
            Parents = ["vnet"],
            Props =
            [
                new("prefix", "Prefijo", PropType.Cidr, null, "Ejemplo: 10.0.1.0/24"),
                T("delegation", "Delegación", "Ejemplo: Microsoft.Web/serverFarms"),
                T("serviceEndpoints", "Service endpoints", "Ejemplo: Microsoft.Storage, Microsoft.Sql"),
                E("privateEndpointPolicies", "Network policies de private endpoint", "disabled", "nsg", "routeTable", "enabled"),
                E("defaultOutboundAccess", "Salida predeterminada a Internet", "disabled", "enabled"),
            ],
            LearnUrl = L + "virtual-network/virtual-network-manage-subnet",
        },
        new("virtualWan", "Virtual WAN", Contenedor, None)
        {
            Icon = "10353",
            IsContainer = true,
            Parents = ["resourceGroup", "subscription", "region"],
            Props = [E("sku", "Tipo", "Standard", "Basic")],
            LearnUrl = L + "virtual-wan/virtual-wan-about",
        },
        new("virtualHub", "Hub de Virtual WAN", Contenedor, None)
        {
            Icon = "00860",
            IsContainer = true,
            Parents = ["virtualWan"],
            Props =
            [
                new("addressPrefix", "Rango del hub", PropType.Cidr, null, "Ejemplo: 10.100.0.0/23"),
                E("routingIntent", "Tráfico que pasa por el firewall (routing intent)", "both", "private", "internet", "none"),
            ],
            LearnUrl = L + "virtual-wan/hub-settings",
        },
        // ---- Externos
        new("internet", "Internet / usuarios", Externo, Global)
        {
            Icon = "10783",
            Parents = ["-"],
            LearnUrl = L + "virtual-network/virtual-networks-udr-overview",
        },
        new("onPremises", "Red on-premises", Externo, None)
        {
            Icon = "10782",
            Parents = ["-"],
            Props = [new("cidr", "Rangos de direcciones", PropType.CidrList), B("dnsForwarding", "Reenvía DNS al DNS Resolver de Azure")],
            LearnUrl = L + "architecture/reference-architectures/hybrid-networking/",
        },
        new("externalApi", "API o SaaS externo", Externo, Global)
        {
            Icon = "10808",
            Parents = ["-"],
            Ports = [("Tcp", 443)],
            Props = [T("fqdn", "FQDN"), B("dataProcessingAgreement", "Contrato de tratamiento de datos")],
            LearnUrl = L + "well-architected/security/networking",
        },
        // ---- Red
        new("nsg", "Network Security Group", Red, None)
        {
            Icon = "10067",
            Props = [Lines("rules", "Reglas", "100 Allow Inbound Tcp AzureFrontDoor.Backend * 443")],
            LearnUrl = L + "virtual-network/network-security-groups-overview",
        },
        new("routeTable", "Tabla de rutas (UDR)", Red, None)
        {
            Icon = "10082",
            Props = [Lines("routes", "Rutas", "0.0.0.0/0 VirtualAppliance 10.0.0.4"), E("bgpPropagation", "Propagación BGP", "disabled", "enabled")],
            LearnUrl = L + "virtual-network/virtual-networks-udr-overview",
        },
        new("azureFirewall", "Azure Firewall", Red, Injected)
        {
            Icon = "10084",
            Parents = ["subnet", "virtualHub"],
            SubnetName = "AzureFirewallSubnet",
            Props =
            [
                E("sku", "SKU", "Basic", "Standard", "Premium"),
                Zr,
                Ip,
                PublicIp,
                Lines("rules", "Reglas", "Allow Https 10.1.0.0/16 *.microsoft.com 443"),
                E("threatIntel", "Threat intelligence", "deny", "alert", "off"),
                E("idps", "IDPS (Premium)", "deny", "alert", "off"),
                B("dnsProxy", "DNS proxy"),
            ],
            LearnUrl = L + "firewall/overview",
        },
        new("applicationGateway", "Application Gateway", Red, Injected)
        {
            Icon = "10076",
            Parents = ["subnet"],
            IsL7Proxy = true,
            Ports = [("Tcp", 443), ("Tcp", 80)],
            Props =
            [
                E("sku", "SKU", "WAF_v2", "Standard_v2"),
                E("wafMode", "Modo WAF", "prevention", "detection", "off"),
                Zr,
                PublicIp,
                Tls,
                Instances,
                Mi,
                Ip,
            ],
            LearnUrl = L + "application-gateway/overview",
        },
        new("frontDoor", "Azure Front Door", Red, Global)
        {
            Icon = "10073",
            IsL7Proxy = true,
            Ports = [("Tcp", 443), ("Tcp", 80)],
            ServiceTag = "AzureFrontDoor.Backend",
            Props =
            [
                E("sku", "SKU", "Premium", "Standard"),
                E("wafMode", "Modo WAF", "prevention", "detection", "off"),
                Tls,
                B("privateOrigin", "Origen con Private Link"),
            ],
            LearnUrl = L + "frontdoor/front-door-overview",
        },
        new("loadBalancer", "Load Balancer", Red, Injected)
        {
            Icon = "10062",
            Parents = ["subnet"],
            Props = [E("sku", "SKU", "Standard", "Basic"), Zr, PublicIp, Ip],
            LearnUrl = L + "load-balancer/load-balancer-overview",
        },
        new("bastion", "Azure Bastion", Red, Injected)
        {
            Icon = "02422",
            Parents = ["subnet"],
            SubnetName = "AzureBastionSubnet",
            Ports = [("Tcp", 443)],
            Props = [E("sku", "SKU", "Basic", "Standard", "Premium"), Zr, PublicIp, Ip],
            LearnUrl = L + "bastion/bastion-overview",
        },
        new("vpnGateway", "VPN Gateway", Red, Injected)
        {
            Icon = "10063",
            Parents = ["subnet", "virtualHub"],
            SubnetName = "GatewaySubnet",
            Props =
            [
                S("sku", "SKU", "Ejemplo: VpnGw2AZ", "VpnGw1AZ", "VpnGw2AZ", "VpnGw3AZ", "VpnGw4AZ", "VpnGw5AZ"),
                Zr,
                B("activeActive", "Activo-activo"),
                Ip,
            ],
            LearnUrl = L + "vpn-gateway/vpn-gateway-about-vpngateways",
        },
        new("expressRouteGateway", "ExpressRoute Gateway", Red, Injected)
        {
            Icon = "10079",
            Parents = ["subnet", "virtualHub"],
            SubnetName = "GatewaySubnet",
            Props =
            [
                S("sku", "SKU", "Ejemplo: ErGw1AZ", "ErGw1AZ", "ErGw2AZ", "ErGw3AZ", "ErGwScale"),
                Zr,
                I("circuits", "Circuitos en ubicaciones distintas"),
                Ip,
            ],
            LearnUrl = L + "expressroute/expressroute-about-virtual-network-gateways",
        },
        new("natGateway", "NAT Gateway", Red, None)
        {
            Icon = "10310",
            Props = [E("sku", "SKU", "StandardV2", "Standard"), Zr],
            LearnUrl = L + "nat-gateway/nat-overview",
        },
        new("privateDnsZone", "Private DNS zone", Red, None)
        {
            Icon = "10064",
            Props = [T("zoneName", "Nombre de la zona", "Ejemplo: privatelink.database.windows.net")],
            LearnUrl = L + "dns/private-dns-overview",
        },
        new("dnsResolver", "DNS Private Resolver", Red, Injected)
        {
            Icon = "02882",
            Parents = ["subnet"],
            Ports = [("Udp", 53), ("Tcp", 53)],
            Props = [Ip],
            LearnUrl = L + "dns/dns-private-resolver-overview",
        },
        new("ddosProtection", "DDoS Network Protection", Red, None) { Icon = "10072", LearnUrl = L + "ddos-protection/ddos-protection-overview" },
        new("privateEndpoint", "Private endpoint", Red, Injected)
        {
            Icon = "02579",
            Parents = ["subnet"],
            Props = [Ip, T("groupId", "Subrecurso", "Ejemplo: sqlServer, blob, vault"), E("approval", "Aprobación", "approved", "pending", "rejected")],
            LearnUrl = L + "private-link/private-endpoint-overview",
        },
        new("privateLinkService", "Private Link Service", Red, Injected)
        {
            Icon = "01105",
            Parents = ["subnet"],
            Props = [Ip, B("proxyProtocol", "TCP Proxy v2")],
            LearnUrl = L + "private-link/private-link-service-overview",
        },
        new("trafficManager", "Traffic Manager", Red, Global)
        {
            Icon = "10065",
            Props = [E("routingMethod", "Método de reparto", "Performance", "Priority", "Weighted", "Geographic", "MultiValue", "Subnet")],
            LearnUrl = L + "traffic-manager/traffic-manager-overview",
        },
        // ---- Cómputo
        new("vm", "Virtual Machine", Computo, Injected)
        {
            Icon = "10021",
            Parents = ["subnet"],
            Props =
            [
                Os,
                S("sku", "Tamaño", "Ejemplo: Standard_D4s_v5", MachineSizes),
                I("zones", "Número de zonas usadas"),
                Instances,
                PublicIp,
                Ip,
                Mi,
                Secrets,
                B("ipForwarding", "Reenvío IP (NVA)"),
                B("backup", "Copia de seguridad"),
                B("diskEncryption", "Cifrado en el host"),
                E("patching", "Actualización", "automatic", "manual"),
                B("trustedLaunch", "Trusted launch"),
                T("listenPorts", "Puertos en escucha", "Ejemplo: 443,8080"),
            ],
            LearnUrl = L + "virtual-machines/overview",
        },
        new("vmss", "VM Scale Set", Computo, Injected)
        {
            Icon = "10034",
            Parents = ["subnet"],
            Props =
            [
                Os,
                S("sku", "Tamaño", "Ejemplo: Standard_D4s_v5", MachineSizes),
                I("zones", "Número de zonas usadas"),
                Instances,
                B("autoscale", "Autoescalado"),
                PublicIp,
                Ip,
                Mi,
                Secrets,
                B("diskEncryption", "Cifrado en el host"),
                E("patching", "Actualización", "automatic", "manual"),
                T("listenPorts", "Puertos en escucha"),
            ],
            LearnUrl = L + "virtual-machine-scale-sets/overview",
        },
        new("aks", "Azure Kubernetes Service", Computo, Injected)
        {
            Icon = "10023",
            IsContainer = true,
            IsHost = true,
            Expandable = true,
            Parents = ["subnet"],
            Ports = [("Tcp", 443), ("Tcp", 80)],
            Props =
            [
                E("sku", "Nivel", "Premium", "Standard", "Free"),
                S("nodeSize", "Tamaño de los nodos", "Ejemplo: Standard_D4ds_v5", MachineSizes),
                I("zones", "Número de zonas usadas"),
                Instances,
                B("autoscale", "Autoescalado"),
                B("privateCluster", "Clúster privado"),
                E("networkPlugin", "Plugin de red", "cni-overlay", "cni", "kubenet"),
                E("networkPolicy", "Network policy", "cilium", "azure", "calico", "none"),
                B("workloadIdentity", "Workload identity"),
                Local,
                B("defenderEnabled", "Defender for Containers"),
                B("policyAddon", "Azure Policy add-on"),
                Secrets,
                PublicIp,
                Ip,
                Mi,
            ],
            LearnUrl = L + "aks/what-is-aks",
        },
        new("pod", "Pod de AKS", Computo, None)
        {
            Parents = ["aks"],
            Ports = [("Tcp", 443), ("Tcp", 80)],
            Props =
            [
                E("workload", "Tipo de carga", "Deployment", "StatefulSet", "DaemonSet", "Job"),
                T("namespace", "Namespace"),
                T("serviceAccount", "Cuenta de servicio", "La que usa workload identity."),
                E("exposure", "Publicación", "none", "clusterIP", "internalLoadBalancer", "public"),
                Ports,
                I("instances", "Réplicas"),
                B("resourceLimits", "Peticiones y límites de recursos"),
                B("healthCheck", "Sondas de estado"),
                B("privileged", "Con privilegios en el nodo"),
                Secrets,
            ],
            LearnUrl = L + "aks/core-aks-concepts",
        },
        new("appService", "App Service", Computo, Paas)
        {
            Icon = "10035",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.azurewebsites.net"],
            PublicSuffix = "azurewebsites.net",
            Props =
            [
                Os,
                S("sku", "Plan", "Ejemplo: P1v4", AppPlans),
                Zr,
                Instances,
                B("autoscale", "Autoescalado"),
                Pub,
                Nets,
                Mi,
                Secrets,
                Tls,
                B("httpsOnly", "Solo HTTPS"),
                B("deploymentSlots", "Slots de despliegue"),
                B("basicAuthPublishing", "Publicación con autenticación básica"),
                B("healthCheck", "Health check"),
            ],
            LearnUrl = L + "app-service/overview",
        },
        new("functionApp", "Azure Functions", Computo, Paas)
        {
            Icon = "10029",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.azurewebsites.net"],
            PublicSuffix = "azurewebsites.net",
            Props =
            [
                Os,
                E("sku", "Plan", "FlexConsumption", "Premium", "Dedicated", "Consumption"),
                Zr,
                Pub,
                Nets,
                Mi,
                Secrets,
                Tls,
                B("httpsOnly", "Solo HTTPS"),
            ],
            LearnUrl = L + "azure-functions/functions-overview",
        },
        new("staticWebApp", "Azure Static Web Apps", Computo, Paas)
        {
            Icon = "01007",
            Ports = [("Tcp", 443)],
            // Azure asigna el número de partición al crear la aplicación.
            PrivateDnsZones = ["privatelink.{partitionId}.azurestaticapps.net", "privatelink.azurestaticapps.net"],
            PublicSuffix = "azurestaticapps.net",
            Props = [E("sku", "Plan", "Standard", "Free"), Pub, Nets, Mi, Secrets, B("previewEnvironments", "Entornos de vista previa")],
            LearnUrl = L + "static-web-apps/overview",
        },
        new("containerApps", "Azure Container Apps (entorno)", Computo, Paas)
        {
            Icon = "02989",
            IsContainer = true,
            IsHost = true,
            Expandable = true,
            Ports = [("Tcp", 443), ("Tcp", 80)],
            PrivateDnsZones = ["privatelink.{region}.azurecontainerapps.io"],
            PublicSuffix = "azurecontainerapps.io",
            Props =
            [
                Zr,
                I("instances", "Réplicas mínimas"),
                Pub,
                PublicIp,
                Ip,
                Mi,
                Secrets,
                B("httpsOnly", "Solo HTTPS"),
                B("healthCheck", "Sondas de estado"),
            ],
            LearnUrl = L + "container-apps/environment",
        },
        new("containerApp", "Container App", Computo, None)
        {
            Icon = "02884",
            Parents = ["containerApps"],
            Ports = [("Tcp", 443), ("Tcp", 80)],
            Props =
            [
                E("exposure", "Entrada", "external", "internal", "none"),
                I("instances", "Réplicas mínimas"),
                Mi,
                Secrets,
                B("httpsOnly", "Solo HTTPS"),
                B("healthCheck", "Sondas de estado"),
            ],
            LearnUrl = L + "container-apps/overview",
        },
        new("containerInstance", "Container Instances", Computo, Paas)
        {
            Icon = "10104",
            PublicSuffix = "azurecontainer.io",
            Props = [Os, Ports, PublicIp, Ip, Mi, Secrets, B("healthCheck", "Sondas de estado")],
            LearnUrl = L + "container-instances/container-instances-overview",
        },
        new("batch", "Azure Batch", Computo, Paas)
        {
            Icon = "10031",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.batch.azure.com"],
            PublicSuffix = "batch.azure.com",
            ServiceTag = "BatchNodeManagement",
            DataRoles = ["Azure Batch Job Submitter", "Azure Batch Data Contributor"],
            Props = [Pub, Nets, Local, Mi, Cmk],
            LearnUrl = L + "batch/batch-technical-overview",
        },
        new("virtualDesktop", "Azure Virtual Desktop", Computo, Paas)
        {
            Icon = "00327",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.wvd.microsoft.com"],
            PublicSuffix = "wvd.microsoft.com",
            ServiceTag = "WindowsVirtualDesktop",
            Props =
            [
                E("poolType", "Tipo de grupo de hosts", "Pooled", "Personal"),
                I("maxSessions", "Sesiones máximas por host"),
                Pub,
                B("startOnConnect", "Encender la máquina al conectar"),
            ],
            LearnUrl = L + "virtual-desktop/overview",
        },
        new("acr", "Container Registry", Computo, Paas)
        {
            Icon = "10105",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.azurecr.io"],
            PublicSuffix = "azurecr.io",
            ServiceTag = "AzureContainerRegistry",
            DataRoles = ["AcrPull", "AcrPush"],
            Props = [E("sku", "SKU", "Premium", "Standard", "Basic"), Zr, Pub, Nets, Local, Geo, B("imageScanning", "Análisis de imágenes")],
            LearnUrl = L + "container-registry/container-registry-intro",
        },
        // ---- Datos
        new("sqlDatabase", "Azure SQL Database", Datos, Paas)
        {
            Icon = "10130",
            Ports = [("Tcp", 1433)],
            PrivateDnsZones = ["privatelink.database.windows.net"],
            PublicSuffix = "database.windows.net",
            ServiceEndpoint = "Microsoft.Sql",
            ServiceTag = "Sql",
            DataRoles = ["db_datareader", "db_datawriter", "db_owner"],
            Props =
            [
                S("sku", "Nivel", "Ejemplo: BC_Gen5_4", SqlLevels),
                Zr,
                Pub,
                Nets,
                Local,
                Tls,
                B("backup", "Retención de copias definida"),
                Geo,
                Cmk,
                B("auditing", "Auditoría"),
                B("defenderEnabled", "Defender for SQL"),
            ],
            LearnUrl = L + "azure-sql/database/sql-database-paas-overview",
        },
        new("sqlManagedInstance", "Azure SQL Managed Instance", Datos, Injected)
        {
            Icon = "10136",
            Parents = ["subnet"],
            Ports = [("Tcp", 1433)],
            PublicSuffix = "database.windows.net",
            ServiceTag = "SqlManagement",
            DataRoles = ["db_datareader", "db_datawriter", "db_owner"],
            Props =
            [
                S("sku", "Nivel", "Ejemplo: GP_Gen5 o BC_Gen5", "GP_Gen5", "BC_Gen5"),
                I("vcores", "Núcleos virtuales"),
                I("storageGb", "Almacenamiento (GB)"),
                Zr,
                B("publicEndpoint", "Endpoint público de datos"),
                Local,
                Tls,
                B("backup", "Retención de copias definida"),
                Geo,
                Cmk,
                B("auditing", "Auditoría"),
                B("defenderEnabled", "Defender for SQL"),
                Mi,
                Ip,
            ],
            LearnUrl = L + "azure-sql/managed-instance/sql-managed-instance-paas-overview",
        },
        new("postgres", "PostgreSQL flexible server", Datos, Paas)
        {
            Icon = "10131",
            Ports = [("Tcp", 5432), ("Tcp", 6432)],
            PrivateDnsZones = ["privatelink.postgres.database.azure.com"],
            PublicSuffix = "postgres.database.azure.com",
            DataRoles = ["readonly", "readwrite", "azure_pg_admin"],
            Props =
            [
                S("sku", "Nivel", "Ejemplo: GP_Standard_D4ds_v5", PostgresSizes),
                Zr,
                Pub,
                Nets,
                Local,
                Tls,
                B("backup", "Retención de copias definida"),
                Geo,
                Cmk,
                Ip,
            ],
            LearnUrl = L + "postgresql/flexible-server/overview",
        },
        new("mysql", "MySQL flexible server", Datos, Paas)
        {
            Icon = "10122",
            Ports = [("Tcp", 3306)],
            PrivateDnsZones = ["privatelink.mysql.database.azure.com"],
            PublicSuffix = "mysql.database.azure.com",
            DataRoles = ["readonly", "readwrite", "admin"],
            Props =
            [
                S("sku", "Nivel", "Ejemplo: GP_Standard_D4ads_v5", MySqlSizes),
                Zr,
                Pub,
                Nets,
                Local,
                Tls,
                B("backup", "Retención de copias definida"),
                Geo,
                Cmk,
                Ip,
            ],
            LearnUrl = L + "mysql/flexible-server/overview",
        },
        new("cosmosDb", "Azure Cosmos DB", Datos, Paas)
        {
            Icon = "10121",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.documents.azure.com"],
            PublicSuffix = "documents.azure.com",
            ServiceEndpoint = "Microsoft.AzureCosmosDB",
            ServiceTag = "AzureCosmosDB",
            DataRoles = ["Cosmos DB Built-in Data Reader", "Cosmos DB Built-in Data Contributor"],
            Props = [Zr, Pub, Nets, Local, Tls, B("backup", "Copia continua"), Geo, Cmk],
            LearnUrl = L + "cosmos-db/introduction",
        },
        new("storage", "Storage Account", Datos, Paas)
        {
            Icon = "10086",
            Ports = [("Tcp", 443), ("Tcp", 445)],
            PrivateDnsZones =
            [
                "privatelink.blob.core.windows.net",
                "privatelink.file.core.windows.net",
                "privatelink.queue.core.windows.net",
                "privatelink.table.core.windows.net",
                "privatelink.dfs.core.windows.net",
            ],
            PublicSuffix = "blob.core.windows.net",
            ServiceEndpoint = "Microsoft.Storage",
            ServiceTag = "Storage",
            DataRoles = ["Storage Blob Data Reader", "Storage Blob Data Contributor", "Storage Blob Data Owner"],
            Props =
            [
                E("sku", "Redundancia", "ZRS", "GZRS", "RA-GZRS", "GRS", "RA-GRS", "LRS"),
                Pub,
                Nets,
                Local,
                Tls,
                B("anonymousAccess", "Acceso anónimo a blobs"),
                B("softDelete", "Borrado reversible"),
                B("versioning", "Versionado"),
                Cmk,
            ],
            LearnUrl = L + "storage/common/storage-account-overview",
        },
        new("azureFiles", "Azure Files", Datos, Paas)
        {
            Icon = "10400",
            Ports = [("Tcp", 445), ("Tcp", 2049), ("Tcp", 443)],
            PrivateDnsZones = ["privatelink.file.core.windows.net"],
            PublicSuffix = "file.core.windows.net",
            ServiceEndpoint = "Microsoft.Storage",
            ServiceTag = "Storage",
            DataRoles = ["Storage File Data SMB Share Reader", "Storage File Data SMB Share Contributor", "Storage File Data SMB Share Elevated Contributor"],
            Props =
            [
                E("tier", "Rendimiento", "Premium", "Standard"),
                E("sku", "Redundancia", "ZRS", "GZRS", "GRS", "LRS"),
                E("protocol", "Protocolo", "SMB", "NFS"),
                I("quotaGb", "Tamaño (GB)"),
                Pub,
                Nets,
                Local,
                Tls,
                B("backup", "Copia de seguridad"),
                B("softDelete", "Borrado reversible"),
                Cmk,
            ],
            LearnUrl = L + "storage/files/storage-files-introduction",
        },
        new("netAppFiles", "Azure NetApp Files", Datos, Injected)
        {
            Icon = "10096",
            Parents = ["subnet"],
            Ports = [("Tcp", 2049), ("Tcp", 445)],
            Props =
            [
                E("serviceLevel", "Nivel de servicio", "Ultra", "Premium", "Standard"),
                E("protocol", "Protocolo", "NFSv4.1", "NFSv3", "SMB"),
                I("poolTb", "Tamaño del grupo (TB)"),
                I("quotaGb", "Tamaño del volumen (GB)"),
                B("backup", "Instantáneas o copia programadas"),
                Geo,
                Ip,
            ],
            LearnUrl = L + "azure-netapp-files/azure-netapp-files-introduction",
        },
        // ---- Analítica
        new("databricks", "Azure Databricks", Analitica, Paas)
        {
            Icon = "10787",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.azuredatabricks.net"],
            PublicSuffix = "azuredatabricks.net",
            ServiceTag = "AzureDatabricks",
            Props = [E("sku", "Plan", "Premium", "Standard"), Pub, B("noPublicIp", "Clústeres sin IP pública"), Cmk],
            LearnUrl = L + "databricks/introduction/",
        },
        new("fabric", "Microsoft Fabric", Analitica, Paas)
        {
            Ports = [("Tcp", 443), ("Tcp", 1433)],
            PrivateDnsZones = ["privatelink.fabric.microsoft.com"],
            PublicSuffix = "fabric.microsoft.com",
            Props = [S("sku", "Capacidad", "Ejemplo: F64", FabricSizes), Pub, ManagedEndpoints],
            LearnUrl = "https://learn.microsoft.com/fabric/fundamentals/microsoft-fabric-overview",
        },
        new("dataExplorer", "Azure Data Explorer", Analitica, Paas)
        {
            Icon = "10145",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.{region}.kusto.windows.net"],
            PublicSuffix = "kusto.windows.net",
            ServiceTag = "AzureDataExplorerManagement",
            DataRoles = ["AllDatabasesViewer", "AllDatabasesAdmin"],
            Props =
            [
                S("sku", "Tamaño", "Ejemplo: Standard_E8ads_v5", KustoSizes),
                I("zones", "Número de zonas usadas"),
                Instances,
                B("autoscale", "Autoescalado"),
                Pub,
                Nets,
                Mi,
                Cmk,
                ManagedEndpoints,
            ],
            LearnUrl = L + "data-explorer/data-explorer-overview",
        },
        new("redis", "Azure Managed Redis", Datos, Paas)
        {
            Icon = "03675",
            Ports = [("Tcp", 10000)],
            PrivateDnsZones = ["privatelink.redis.azure.net"],
            PublicSuffix = "redis.azure.net",
            DataRoles = ["Data Contributor"],
            Props = [S("sku", "SKU", "Ejemplo: Balanced_B5", RedisSizes), Zr, Pub, Local, Tls, Geo],
            LearnUrl = L + "redis/overview",
        },
        // ---- Integración
        new("apim", "API Management", Integracion, Paas)
        {
            Icon = "10042",
            IsL7Proxy = true,
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.azure-api.net"],
            PublicSuffix = "azure-api.net",
            Props =
            [
                E("sku", "SKU", "PremiumV2", "Premium", "StandardV2", "Standard", "BasicV2", "Basic", "Developer", "Consumption"),
                Zr,
                Pub,
                PublicIp,
                Ip,
                Mi,
                Secrets,
                Tls,
                B("rateLimiting", "Límites de peticiones"),
                B("jwtValidation", "Validación de tokens"),
            ],
            LearnUrl = L + "api-management/api-management-key-concepts",
        },
        new("serviceBus", "Service Bus", Integracion, Paas)
        {
            Icon = "10836",
            Ports = [("Tcp", 5671), ("Tcp", 443)],
            PrivateDnsZones = ["privatelink.servicebus.windows.net"],
            PublicSuffix = "servicebus.windows.net",
            ServiceEndpoint = "Microsoft.ServiceBus",
            ServiceTag = "ServiceBus",
            DataRoles = ["Azure Service Bus Data Receiver", "Azure Service Bus Data Sender", "Azure Service Bus Data Owner"],
            Props = [E("sku", "SKU", "Premium", "Standard", "Basic"), Zr, Pub, Nets, Local, Tls, Geo, B("deadLettering", "Gestión de dead-letter")],
            LearnUrl = L + "service-bus-messaging/service-bus-messaging-overview",
        },
        new("eventGrid", "Event Grid", Integracion, Paas)
        {
            Icon = "10206",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.eventgrid.azure.net"],
            PublicSuffix = "eventgrid.azure.net",
            ServiceTag = "AzureEventGrid",
            DataRoles = ["EventGrid Data Sender"],
            Props = [Zr, Pub, Nets, Local, Tls, B("deadLettering", "Destino de dead-letter")],
            LearnUrl = L + "event-grid/overview",
        },
        new("eventHubs", "Event Hubs", Integracion, Paas)
        {
            Icon = "00039",
            Ports = [("Tcp", 5671), ("Tcp", 9093), ("Tcp", 443)],
            PrivateDnsZones = ["privatelink.servicebus.windows.net"],
            PublicSuffix = "servicebus.windows.net",
            ServiceEndpoint = "Microsoft.EventHub",
            ServiceTag = "EventHub",
            DataRoles = ["Azure Event Hubs Data Receiver", "Azure Event Hubs Data Sender", "Azure Event Hubs Data Owner"],
            Props = [E("sku", "SKU", "Premium", "Dedicated", "Standard", "Basic"), Zr, Pub, Nets, Local, Tls, Geo],
            LearnUrl = L + "event-hubs/event-hubs-about",
        },
        new("logicApp", "Logic Apps", Integracion, Paas)
        {
            Icon = "02631",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.azurewebsites.net"],
            PublicSuffix = "azurewebsites.net",
            ServiceTag = "LogicApps",
            Props = [E("sku", "Plan", "Standard", "Consumption"), Zr, Pub, Nets, Mi, Secrets, Tls, B("httpsOnly", "Solo HTTPS")],
            LearnUrl = L + "logic-apps/logic-apps-overview",
        },
        new("dataFactory", "Azure Data Factory", Integracion, Paas)
        {
            Icon = "10126",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.datafactory.azure.net"],
            PublicSuffix = "datafactory.azure.net",
            ServiceTag = "DataFactory",
            Props = [Pub, B("managedVnet", "Red gestionada"), ManagedEndpoints, Mi, Secrets, Cmk],
            LearnUrl = L + "data-factory/introduction",
        },
        new("signalR", "Azure SignalR Service", Integracion, Paas)
        {
            Icon = "10052",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.service.signalr.net"],
            PublicSuffix = "service.signalr.net",
            ServiceTag = "AzureSignalR",
            DataRoles = ["SignalR App Server", "SignalR REST API Owner", "SignalR Service Owner"],
            Props = [E("sku", "SKU", "Premium", "Standard", "Free"), I("units", "Unidades"), Zr, Pub, Local, Mi],
            LearnUrl = L + "azure-signalr/signalr-overview",
        },
        new("webPubSub", "Azure Web PubSub", Integracion, Paas)
        {
            Icon = "02987",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.webpubsub.azure.com"],
            PublicSuffix = "webpubsub.azure.com",
            ServiceTag = "AzureWebPubSub",
            DataRoles = ["Web PubSub Service Reader", "Web PubSub Service Owner"],
            Props = [E("sku", "SKU", "Premium", "Standard", "Free"), I("units", "Unidades"), Zr, Pub, Local, Mi],
            LearnUrl = L + "azure-web-pubsub/overview",
        },
        new("iotHub", "Azure IoT Hub", Integracion, Paas)
        {
            Icon = "10182",
            Ports = [("Tcp", 8883), ("Tcp", 5671), ("Tcp", 443)],
            PrivateDnsZones = ["privatelink.azure-devices.net"],
            PublicSuffix = "azure-devices.net",
            ServiceTag = "AzureIoTHub",
            DataRoles = ["IoT Hub Data Reader", "IoT Hub Data Contributor"],
            Props = [E("sku", "SKU", "S3", "S2", "S1", "B3", "B2", "B1", "F1"), I("units", "Unidades"), Pub, Nets, Local, Tls, Mi],
            LearnUrl = L + "iot-hub/iot-concepts-and-iot-hub",
        },
        new("appConfig", "App Configuration", Integracion, Paas)
        {
            Icon = "10219",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.azconfig.io"],
            PublicSuffix = "azconfig.io",
            DataRoles = ["App Configuration Data Reader", "App Configuration Data Owner"],
            Props = [E("sku", "SKU", "Premium", "Standard", "Developer", "Free"), Pub, Local, Geo, B("softDelete", "Protección contra purga")],
            LearnUrl = L + "azure-app-configuration/overview",
        },
        // ---- IA
        new("foundryAccount", "Microsoft Foundry", Category.IA, Paas)
        {
            Icon = "035746832",
            IsContainer = true,
            IsHost = true,
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.services.ai.azure.com", "privatelink.openai.azure.com", "privatelink.cognitiveservices.azure.com"],
            PublicSuffix = "services.ai.azure.com",
            ServiceEndpoint = "Microsoft.CognitiveServices",
            ServiceTag = "CognitiveServicesManagement",
            DataRoles = ["Cognitive Services OpenAI User", "Cognitive Services User", "Azure AI User", "Azure AI Project Manager"],
            Props = [Pub, Nets, Local, Mi, Cmk],
            LearnUrl = L + "foundry/what-is-foundry",
        },
        new("foundryProject", "Proyecto de Foundry", Category.IA, None)
        {
            Icon = "036509415",
            Parents = ["foundryAccount"],
            Ports = [("Tcp", 443)],
            Props = [Mi, B("tracing", "Trazas a Application Insights"), B("evaluations", "Evaluación continua")],
            LearnUrl = L + "foundry/how-to/create-projects",
        },
        new("foundryModel", "Despliegue de modelo", Category.IA, None)
        {
            Icon = "038470614",
            Parents = ["foundryAccount"],
            Ports = [("Tcp", 443)],
            Props =
            [
                T("model", "Modelo y versión", "Ejemplo: gpt-5.1 2025-11-13"),
                E(
                    "deploymentType",
                    "Tipo de despliegue",
                    "standard",
                    "dataZoneStandard",
                    "globalStandard",
                    "provisioned",
                    "dataZoneProvisioned",
                    "globalProvisioned"
                ) with
                {
                    Names = ["Standard", "Data Zone Standard", "Global Standard", "Provisioned", "Data Zone Provisioned", "Global Provisioned"],
                },
                E("contentFilter", "Guardrails de contenido", "custom", "default", "off"),
                I("tpmLimit", "Límite de tokens por minuto (miles)"),
                E("upgradePolicy", "Actualización de versión", "manual", "onExpiry", "auto"),
            ],
            LearnUrl = L + "foundry/foundry-models/concepts/models-sold-directly-by-azure",
        },
        new("agentService", "Agente de Foundry", Category.IA, None)
        {
            Icon = "038470523",
            Parents = ["foundryAccount"],
            Ports = [("Tcp", 443)],
            Props =
            [
                E("agentIdentity", "Identidad del agente", "dedicated", "shared", "none"),
                E("userContext", "Actúa en nombre de", "obo", "application"),
                E("setup", "Almacenamiento de estado", "customerOwned", "microsoftManaged"),
                E("humanApproval", "Aprobación humana de acciones", "writeActions", "always", "never"),
                B("promptShields", "Protección contra prompt injection"),
                B("tracing", "Trazas"),
                B("evaluations", "Evaluación antes de publicar"),
                I("maxSteps", "Máximo de pasos por ejecución"),
                B("canWrite", "Puede modificar datos o sistemas"),
                B("handlesSensitiveData", "Trata datos sensibles"),
            ],
            LearnUrl = L + "foundry/agents/overview",
        },
        new("aiSearch", "Azure AI Search", Category.IA, Paas)
        {
            Icon = "10044",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.search.windows.net"],
            PublicSuffix = "search.windows.net",
            DataRoles = ["Search Index Data Reader", "Search Index Data Contributor", "Search Service Contributor"],
            Props =
            [
                S("sku", "Nivel", "Ejemplo: S1", "Free", "Basic", "S1", "S2", "S3", "L1", "L2"),
                I("instances", "Réplicas"),
                Pub,
                Nets,
                Local,
                Mi,
                Cmk,
                E("documentAccess", "Filtrado por permisos del usuario", "native", "securityFilter", "none"),
            ],
            LearnUrl = L + "search/search-what-is-azure-search",
        },
        new("contentSafety", "Azure AI Content Safety", Category.IA, Paas)
        {
            Icon = "03390",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.cognitiveservices.azure.com"],
            PublicSuffix = "cognitiveservices.azure.com",
            DataRoles = ["Cognitive Services User"],
            Props = [Pub, Nets, Local],
            LearnUrl = L + "ai-services/content-safety/overview",
        },
        new("mcpServer", "Servidor MCP", Category.IA, Paas)
        {
            Icon = "036509374",
            Ports = [("Tcp", 443)],
            Props =
            [
                E("auth", "Autenticación", "entraObo", "agentIdentity", "oauth", "apiKey", "none"),
                E("toolScope", "Alcance de herramientas", "allowlist", "all"),
                B("canWrite", "Expone operaciones de escritura"),
                E("trust", "Procedencia", "firstParty", "verifiedThirdParty", "unverified"),
                Pub,
                PublicIp,
                Ip,
                Mi,
                B("logging", "Registro de llamadas"),
            ],
            LearnUrl = L + "foundry/agents/how-to/mcp-authentication",
        },
        new("aiGateway", "AI Gateway (APIM)", Category.IA, Paas)
        {
            Icon = "037838045",
            IsL7Proxy = true,
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.azure-api.net"],
            PublicSuffix = "azure-api.net",
            Props =
            [
                E("sku", "SKU", "PremiumV2", "Premium", "StandardV2", "Standard", "Developer"),
                Zr,
                B("tokenLimits", "Límites de tokens por consumidor"),
                B("backendPool", "Balanceo y circuit breaker entre modelos"),
                B("tokenMetrics", "Métricas de tokens"),
                Pub,
                PublicIp,
                Ip,
                Mi,
            ],
            LearnUrl = L + "api-management/genai-gateway-capabilities",
        },
        // ---- Identidad
        new("entraId", "Microsoft Entra ID", Identidad, Global)
        {
            Icon = "10231",
            Ports = [("Tcp", 443)],
            ServiceTag = "AzureActiveDirectory",
            Props =
            [
                B("mfa", "MFA obligatoria"),
                B("conditionalAccess", "Conditional Access"),
                B("pim", "PIM para roles privilegiados"),
                B("breakGlass", "Cuentas de emergencia"),
            ],
            LearnUrl = "https://learn.microsoft.com/entra/fundamentals/what-is-entra",
        },
        new("managedIdentity", "Managed identity de usuario", Identidad, None)
        {
            Icon = "10227",
            LearnUrl = "https://learn.microsoft.com/entra/identity/managed-identities-azure-resources/overview",
        },
        new("keyVault", "Key Vault", Identidad, Paas)
        {
            Icon = "10245",
            Ports = [("Tcp", 443)],
            PrivateDnsZones = ["privatelink.vaultcore.azure.net"],
            PublicSuffix = "vault.azure.net",
            ServiceEndpoint = "Microsoft.KeyVault",
            ServiceTag = "AzureKeyVault",
            DataRoles = ["Key Vault Secrets User", "Key Vault Crypto User", "Key Vault Secrets Officer", "Key Vault Administrator"],
            Props =
            [
                E("sku", "SKU", "premium", "standard"),
                Pub,
                Nets,
                E("authorization", "Autorización", "rbac", "accessPolicies"),
                B("purgeProtection", "Protección contra purga"),
                B("rotation", "Rotación automática"),
            ],
            LearnUrl = L + "key-vault/general/overview",
        },
        // ---- Operación
        new("monitor", "Azure Monitor (alertas)", Operacion, Global)
        {
            Icon = "00001",
            Props = [B("alerts", "Alertas con action groups"), B("serviceHealth", "Alertas de Service Health")],
            LearnUrl = L + "azure-monitor/overview",
        },
        new("logAnalytics", "Log Analytics", Operacion, Global)
        {
            Icon = "00009",
            Ports = [("Tcp", 443)],
            ServiceTag = "AzureMonitor",
            PublicSuffix = "ods.opinsights.azure.com",
            Props = [I("retentionDays", "Retención (días)"), Local],
            LearnUrl = L + "azure-monitor/logs/log-analytics-workspace-overview",
        },
        new("appInsights", "Application Insights", Operacion, Global)
        {
            Icon = "00012",
            Ports = [("Tcp", 443)],
            ServiceTag = "AzureMonitor",
            PublicSuffix = "applicationinsights.azure.com",
            Props = [Local],
            LearnUrl = L + "azure-monitor/app/app-insights-overview",
        },
        new("defender", "Defender for Cloud", Operacion, Global)
        {
            Icon = "10241",
            Props = [B("allPlans", "Planes activos para todos los servicios usados"), B("aiThreatProtection", "Protección de cargas de IA")],
            LearnUrl = L + "defender-for-cloud/defender-for-cloud-introduction",
        },
        new("sentinel", "Microsoft Sentinel", Operacion, Global) { Icon = "10248", LearnUrl = L + "sentinel/overview" },
        new("policy", "Azure Policy", Operacion, Global)
        {
            Icon = "10316",
            Props = [E("effect", "Efecto principal", "deny", "audit"), T("initiatives", "Iniciativas asignadas")],
            LearnUrl = L + "governance/policy/overview",
        },
        new("recoveryVault", "Recovery Services vault", Operacion, Paas)
        {
            Icon = "00017",
            Ports = [("Tcp", 443)],
            Props =
            [
                B("immutability", "Inmutabilidad"),
                B("softDelete", "Borrado reversible"),
                B("crossRegionRestore", "Restauración entre regiones"),
                B("restoreTested", "Restauración probada"),
            ],
            LearnUrl = L + "backup/backup-azure-recovery-services-vault-overview",
        },
    ];

    public static readonly IReadOnlyList<ServiceDefinition> All =
    [
        .. Declared.Select(s => NoRegion.Contains(s.Id) || s.Id == "region" ? s : s with { Props = [Region, .. s.Props] }),
    ];

    private static readonly Dictionary<string, ServiceDefinition> ById = All.ToDictionary(s => s.Id);

    public static ServiceDefinition? Find(string id) => ById.GetValueOrDefault(id);

    public static ServiceDefinition Get(string id) => ById[id];

    /// <summary>¿Puede el servicio colocarse en ese contenedor?</summary>
    public static bool CanContain(string? parentService, string childService)
    {
        var child = Find(childService);
        if (child is null)
            return false;
        if (parentService is null)
            return true; // suelto en el lienzo; las reglas avisan si le falta contenedor
        if (Find(parentService) is not { IsContainer: true })
            return false;
        if (child.Parents.Length > 0)
            return child.Parents.Contains(parentService);
        if (parentService == "subnet")
            return child.CanInject;
        return !Get(parentService).IsHost && parentService is not ("virtualWan" or "virtualHub");
    }

    public static readonly IReadOnlyDictionary<Model.LinkKind, (string Label, PropDef[] Props)> Links = new Dictionary<Model.LinkKind, (string, PropDef[])>
    {
        [Model.LinkKind.Traffic] = (
            "Tráfico",
            [
                E("protocol", "Protocolo", "Tcp", "Udp"),
                I("port", "Puerto"),
                E("auth", "Autenticación", "managedIdentity", "obo", "userToken", "key", "password", "none") with
                {
                    Names = ["Managed identity", "En nombre del usuario (OBO)", "Token del usuario", "Clave", "Contraseña", "Ninguna"],
                },
                B("encrypted", "Cifrado en tránsito"),
            ]
        ),
        [Model.LinkKind.Peering] = (
            "Peering o conexión a hub",
            [B("allowForwardedTraffic", "Permitir tráfico reenviado"), B("gatewayTransit", "Compartir gateway del hub")]
        ),
        [Model.LinkKind.VnetIntegration] = ("Integración con VNet", [B("routeAll", "Enrutar todo el tráfico por la VNet")]),
        [Model.LinkKind.PrivateEndpoint] = ("Private endpoint", []),
        [Model.LinkKind.DnsLink] = ("DNS (zona-VNet o endpoint-zona)", []),
        [Model.LinkKind.Rbac] = ("Asignación de rol", [T("role", "Rol"), B("conditional", "Con condición o PIM")]),
        [Model.LinkKind.Diagnostics] = ("Diagnóstico y logs", []),
        [Model.LinkKind.AgentTool] = (
            "Herramienta o conocimiento del agente",
            [E("access", "Acceso", "read", "write"), B("requiresApproval", "Requiere aprobación")]
        ),
        [Model.LinkKind.Association] = ("Asociación", []),
    };
}
