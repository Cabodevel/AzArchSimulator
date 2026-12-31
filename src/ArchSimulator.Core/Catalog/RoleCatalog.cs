namespace ArchSimulator.Core.Catalog;

/// <summary>Sugerencias que van juntas en una lista.</summary>
public sealed record OptionGroup(string Title, IReadOnlyList<string> Values)
{
    /// <summary>Aclaración de cada valor. También se busca por ella.</summary>
    public Func<string, string?> Note { get; init; } = _ => null;
}

/// <summary>
/// Roles que se sugieren para cada servicio y sus identificadores. Solo sugiere: las reglas y el trazador
/// siguen usando <see cref="ServiceDefinition.DataRoles"/>.
/// </summary>
public static class RoleCatalog
{
    public const string DataTitle = "Acceso a los datos",
        InnerTitle = "Se dan dentro del propio servicio",
        ManageTitle = "Gestión del servicio",
        GeneralTitle = "Generales",
        NewTitle = "Nuevos en Azure";

    /// <summary>Servicios cuyos permisos sobre los datos no son roles de Azure.</summary>
    public static readonly IReadOnlyList<string> Inner = ["sqlDatabase", "sqlManagedInstance", "postgres", "mysql", "redis", "dataExplorer"];

    /// <summary>Permisos de Cosmos DB sobre los datos: son de la cuenta y no están en la lista de roles de Azure.</summary>
    public const string CosmosPrefix = "Cosmos DB Built-in Data";

    /// <summary>Roles que Microsoft ha cambiado de nombre.</summary>
    private static readonly Dictionary<string, string> Renamed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Azure AI User"] = "Foundry User",
        ["Azure AI Project Manager"] = "Foundry Project Manager",
    };

    private static readonly Lazy<IReadOnlyDictionary<string, string>> All = new(Read);

    /// <summary>Roles integrados de Azure: nombre e identificador.</summary>
    public static IReadOnlyDictionary<string, string> Ids => All.Value;

    /// <summary>De menor a mayor privilegio.</summary>
    private static readonly Dictionary<string, string[]> Manage = new()
    {
        ["tenant"] = ["Management Group Reader", "Management Group Contributor"],
        ["managementGroup"] = ["Management Group Reader", "Management Group Contributor", "Resource Policy Contributor"],
        ["subscription"] =
        [
            "Cost Management Reader",
            "Monitoring Reader",
            "Security Reader",
            "Cost Management Contributor",
            "Monitoring Contributor",
            "Resource Policy Contributor",
        ],
        ["resourceGroup"] = ["Monitoring Reader", "Monitoring Contributor", "Managed Identity Operator", "Resource Policy Contributor"],
        ["vm"] = Machines,
        ["vmss"] = Machines,
        ["aks"] =
        [
            "Azure Kubernetes Service Cluster User Role",
            "Azure Kubernetes Service RBAC Reader",
            "Azure Kubernetes Service RBAC Writer",
            "Azure Kubernetes Service RBAC Admin",
            "Azure Kubernetes Service Contributor Role",
            "Azure Kubernetes Service RBAC Cluster Admin",
        ],
        ["appService"] = ["Website Contributor", "Web Plan Contributor"],
        ["functionApp"] = ["Website Contributor", "Web Plan Contributor"],
        ["staticWebApp"] = ["Website Contributor"],
        ["logicApp"] =
        [
            "Logic App Operator",
            "Logic App Contributor",
            "Logic Apps Standard Reader",
            "Logic Apps Standard Operator",
            "Logic Apps Standard Developer",
            "Logic Apps Standard Contributor",
        ],
        ["containerApps"] = ["Container Apps ManagedEnvironments Reader", "Container Apps ManagedEnvironments Contributor"],
        ["containerApp"] = ["Container Apps Operator", "Container Apps Contributor"],
        ["containerInstance"] = ["Azure Container Instances Contributor Role"],
        ["batch"] = ["Azure Batch Account Reader", "Azure Batch Account Contributor"],
        ["virtualDesktop"] = ["Desktop Virtualization User", "Desktop Virtualization Reader", "Desktop Virtualization Contributor"],
        ["acr"] = ["Container Registry Repository Reader", "Container Registry Repository Writer", "Container Registry Repository Contributor", "AcrDelete"],
        ["sqlDatabase"] = ["SQL DB Contributor", "SQL Security Manager", "SQL Server Contributor"],
        ["sqlManagedInstance"] = ["SQL Security Manager", "SQL Managed Instance Contributor"],
        ["cosmosDb"] = ["Cosmos DB Account Reader Role", "Cosmos DB Operator", "DocumentDB Account Contributor"],
        ["storage"] =
        [
            "Storage Queue Data Reader",
            "Storage Queue Data Message Sender",
            "Storage Queue Data Message Processor",
            "Storage Queue Data Contributor",
            "Storage Table Data Reader",
            "Storage Table Data Contributor",
            "Storage Blob Delegator",
            "Storage Account Contributor",
        ],
        ["azureFiles"] = ["Storage File Data Privileged Reader", "Storage File Data Privileged Contributor", "Storage Account Contributor"],
        ["redis"] = ["Azure Managed Redis Reader", "Azure Managed Redis Contributor"],
        ["apim"] = Gateways,
        ["aiGateway"] = Gateways,
        ["eventGrid"] = ["EventGrid EventSubscription Reader", "EventGrid EventSubscription Contributor", "EventGrid Contributor"],
        ["eventHubs"] = ["Schema Registry Reader", "Schema Registry Contributor"],
        ["dataFactory"] = ["Data Factory Contributor"],
        ["signalR"] = ["SignalR REST API Reader", "SignalR/Web PubSub Contributor"],
        ["webPubSub"] = ["SignalR/Web PubSub Contributor"],
        ["iotHub"] = ["IoT Hub Twin Contributor", "IoT Hub Registry Contributor"],
        ["appConfig"] = ["App Configuration Reader", "App Configuration Contributor"],
        ["foundryAccount"] = ["Cognitive Services OpenAI Contributor", "Cognitive Services Contributor", "Foundry Account Owner", "Foundry Owner"],
        ["foundryProject"] = ["Foundry Agent Consumer", "Foundry User", "Foundry Project Manager"],
        ["contentSafety"] = ["Cognitive Services Contributor"],
        ["keyVault"] =
        [
            "Key Vault Reader",
            "Key Vault Certificate User",
            "Key Vault Crypto Service Encryption User",
            "Key Vault Certificates Officer",
            "Key Vault Crypto Officer",
            "Key Vault Contributor",
        ],
        ["managedIdentity"] = ["Managed Identity Operator", "Managed Identity Contributor"],
        ["monitor"] = ["Monitoring Reader", "Monitoring Contributor"],
        ["logAnalytics"] = ["Log Analytics Data Reader", "Log Analytics Reader", "Log Analytics Contributor"],
        ["appInsights"] =
        [
            "Monitoring Metrics Publisher",
            "Monitoring Reader",
            "Application Insights Snapshot Debugger",
            "Application Insights Component Contributor",
        ],
        ["defender"] = ["Security Reader", "Security Admin"],
        ["sentinel"] = ["Microsoft Sentinel Reader", "Microsoft Sentinel Responder", "Microsoft Sentinel Contributor"],
        ["policy"] = ["Resource Policy Contributor"],
        ["recoveryVault"] =
        [
            "Backup Reader",
            "Backup Operator",
            "Backup Contributor",
            "Site Recovery Reader",
            "Site Recovery Operator",
            "Site Recovery Contributor",
        ],
        ["frontDoor"] = ["CDN Profile Reader", "CDN Endpoint Contributor", "CDN Profile Contributor"],
        ["trafficManager"] = ["Traffic Manager Contributor"],
        ["privateDnsZone"] = ["Private DNS Zone Contributor"],
    };

    private static string[] Machines => ["Virtual Machine User Login", "Virtual Machine Contributor", "Virtual Machine Administrator Login"];

    private static string[] Gateways => ["API Management Service Reader Role", "API Management Service Operator Role", "API Management Service Contributor"];

    /// <summary>Roles que sirven en cualquier recurso. Los amplios se ofrecen, y la regla SEC-012 avisa al elegirlos.</summary>
    private static string[] General(ServiceDefinition service) => ["Reader", "Contributor", "User Access Administrator", "Owner"];

    /// <summary>Proveedor de recursos de Azure de cada servicio. Sirve para saber a cuál corresponde un rol nuevo.</summary>
    private static readonly Dictionary<string, string[]> Providers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.Compute"] = ["vm", "vmss"],
        ["Microsoft.ContainerService"] = ["aks"],
        ["Microsoft.Web"] = ["appService", "functionApp", "staticWebApp"],
        ["Microsoft.Logic"] = ["logicApp"],
        ["Microsoft.App"] = ["containerApps", "containerApp"],
        ["Microsoft.ContainerInstance"] = ["containerInstance"],
        ["Microsoft.Batch"] = ["batch"],
        ["Microsoft.DesktopVirtualization"] = ["virtualDesktop"],
        ["Microsoft.ContainerRegistry"] = ["acr"],
        ["Microsoft.Sql"] = ["sqlDatabase", "sqlManagedInstance"],
        ["Microsoft.DocumentDB"] = ["cosmosDb"],
        ["Microsoft.Storage"] = ["storage"],
        ["Microsoft.Cache"] = ["redis"],
        ["Microsoft.ApiManagement"] = ["apim", "aiGateway"],
        ["Microsoft.ServiceBus"] = ["serviceBus"],
        ["Microsoft.EventGrid"] = ["eventGrid"],
        ["Microsoft.EventHub"] = ["eventHubs"],
        ["Microsoft.DataFactory"] = ["dataFactory"],
        ["Microsoft.SignalRService"] = ["signalR", "webPubSub"],
        ["Microsoft.Devices"] = ["iotHub"],
        ["Microsoft.AppConfiguration"] = ["appConfig"],
        ["Microsoft.CognitiveServices"] = ["foundryAccount", "foundryProject"],
        ["Microsoft.Search"] = ["aiSearch"],
        ["Microsoft.KeyVault"] = ["keyVault"],
        ["Microsoft.ManagedIdentity"] = ["managedIdentity"],
        ["Microsoft.RecoveryServices"] = ["recoveryVault"],
        ["Microsoft.SecurityInsights"] = ["sentinel"],
        ["Microsoft.Security"] = ["defender"],
    };

    /// <summary>Proveedores que casi todos los roles incluyen y que no dicen para qué servicio son.</summary>
    private static readonly HashSet<string> Auxiliary = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.Authorization",
        "Microsoft.Insights",
        "Microsoft.Resources",
        "Microsoft.Support",
        "Microsoft.ResourceHealth",
        "Microsoft.AlertsManagement",
    };

    /// <summary>Servicios a los que corresponde un rol por sus permisos. Vacío si toca varios proveedores: no se adivina.</summary>
    public static string[] ServicesFor(IReadOnlyCollection<string> actions)
    {
        var own = actions.Select(a => a.Split('/')[0]).Where(p => !Auxiliary.Contains(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (own is not [var provider] || !Providers.TryGetValue(provider, out var services))
            return [];
        // Blobs, colas, tablas y archivos comparten proveedor.
        return services is ["storage"] && actions.Any(a => a.Contains("/fileServices/", StringComparison.OrdinalIgnoreCase)) ? ["azureFiles"] : services;
    }

    /// <summary>Sugerencias para asignar un rol sobre el servicio, lo específico primero.</summary>
    public static IReadOnlyList<OptionGroup> For(string service, CatalogData? data = null)
    {
        if (ServiceCatalog.Find(service) is not { } def)
            return [];
        var manage = Manage.GetValueOrDefault(service)
            ?? (def.Category == Category.Red || service is "vnet" or "subnet" or "virtualHub" ? ["Network Contributor"] : []);
        OptionGroup[] groups =
        [
            // Conservan el nombre que conocen las reglas y el trazador. Al exportar sale el actual.
            new(Inner.Contains(service) ? InnerTitle : DataTitle, [.. def.DataRoles.Where(r => !Gone(r, data))]),
            new(ManageTitle, [.. manage.Where(r => !Gone(r, data)).Select(r => Current(r, data?.Roles))]),
            new(NewTitle, data?.ServiceRoles.GetValueOrDefault(service) ?? []),
            new(GeneralTitle, General(def)),
        ];
        return [.. groups.Where(g => g.Values.Count > 0)];
    }

    /// <summary>Nombre actual de un rol que ha cambiado, o el mismo.</summary>
    /// <param name="latest">Roles actualizados desde Azure, si los hay.</param>
    public static string Current(string name, IReadOnlyDictionary<string, string>? latest = null)
    {
        name = Renamed.GetValueOrDefault(name, name);
        if (latest is not { Count: > 0 } || latest.ContainsKey(name) || !Ids.TryGetValue(name, out var id))
            return name;
        return latest.FirstOrDefault(r => r.Value.Equals(id, StringComparison.OrdinalIgnoreCase)).Key ?? name;
    }

    /// <summary>Identificador de un rol por su nombre actual. Nulo si no se conoce.</summary>
    public static string? IdOf(string name, IReadOnlyDictionary<string, string>? latest = null) =>
        latest is not null && latest.TryGetValue(name, out var id) && Guid.TryParseExact(id, "D", out _) ? id : Ids.GetValueOrDefault(name);

    /// <summary>¿Lo ha retirado Azure? Lo que no es un rol de Azure no se puede saber.</summary>
    private static bool Gone(string name, CatalogData? data) =>
        data is { Roles.Count: > 0 }
        && Ids.TryGetValue(Current(name), out var id)
        && !data.Roles.ContainsKey(Current(name))
        && !data.Roles.Values.Contains(id, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string> Read()
    {
        using var text = new StreamReader(typeof(RoleCatalog).Assembly.GetManifestResourceStream("ArchSimulator.Core.Catalog.roles.txt")!);
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (text.ReadLine() is { } line)
            if (line.Length > 37 && line[0] != '#')
                ids[line[37..]] = line[..36];
        return ids;
    }
}
