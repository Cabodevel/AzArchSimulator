using ArchSimulator.Core.Model;
using static ArchSimulator.Core.Iac.V;

namespace ArchSimulator.Core.Iac;

// Lo que une recursos que pueden estar en grupos o suscripciones distintos.
internal static partial class Emitters
{
    private static readonly Dictionary<string, string> GroupIds = new()
    {
        ["sqlDatabase"] = "sqlServer",
        ["postgres"] = "postgresqlServer",
        ["cosmosDb"] = "Sql",
        ["redis"] = "redisEnterprise",
        ["keyVault"] = "vault",
        ["acr"] = "registry",
        ["appService"] = "sites",
        ["functionApp"] = "sites",
        ["logicApp"] = "sites",
        ["dataFactory"] = "dataFactory",
        ["mysql"] = "mysqlServer",
        ["azureFiles"] = "file",
        ["databricks"] = "databricks_ui_api",
        ["fabric"] = "workspace",
        ["dataExplorer"] = "cluster",
        ["signalR"] = "signalr",
        ["webPubSub"] = "webpubsub",
        ["iotHub"] = "iotHub",
        ["virtualDesktop"] = "connection",
        ["batch"] = "batchAccount",
        ["staticWebApp"] = "staticSites",
        ["containerApps"] = "managedEnvironments",
        ["apim"] = "Gateway",
        ["aiGateway"] = "Gateway",
        ["serviceBus"] = "namespace",
        ["eventHubs"] = "namespace",
        ["eventGrid"] = "topic",
        ["appConfig"] = "configurationStores",
        ["foundryAccount"] = "account",
        ["contentSafety"] = "account",
        ["aiSearch"] = "searchService",
    };

    private static void PrivateEndpoint(IacContext c, Node n)
    {
        if (SubnetOf(c, n) is not { } subnet)
            return;
        if (c.Ix.PrivateEndpointTarget(n) is not { } target || !c.Has(target))
        {
            Skip(c, n, c.Ix.PrivateEndpointTarget(n) is { } t ? $"Su destino, «{t.Name}», no se genera." : "No está conectado a ningún servicio.");
            return;
        }
        foreach (var l in c.Ix.LinksOf(n, LinkKind.PrivateEndpoint).Where(l => Other(c, l, n) == target))
            c.Done(l);
        if (target.Service == "logicApp" && target.Get("sku") == "Consumption")
        {
            Skip(c, n, "Logic Apps en el plan Consumption no admite private endpoints.");
            return;
        }
        var known = GroupIds.GetValueOrDefault(target.Service);
        // Un Private Link Service propio no tiene subrecursos.
        object? group =
            target.Service == "privateLinkService"
                ? null
                : c.Get(n, "groupId") ?? known ?? (object)c.NodeParam(n, "group_id", "subrecurso, por ejemplo blob o file.");
        c.Ignore(n, "groupId");
        var manual = c.Get(n, "approval") is "pending" or "rejected";
        if (c.Get(n, "approval") == "rejected")
            c.Partial(n, "El diagrama marca la conexión como rechazada: se crea pendiente de aprobación.");
        if (c.Get(n, "ip") is not null)
            c.Partial(n, "La IP privada fija no se genera: la asigna Azure dentro de la subnet.");
        c.Ignore(n, "ip");
        var links = c.Ix.LinksOf(n, LinkKind.DnsLink).Where(l => Other(c, l, n) is { Service: "privateDnsZone" } z && c.Has(z)).ToList();
        foreach (var l in links)
            c.Done(l);
        var zones = links.Select(l => Other(c, l, n)!).ToList();
        if (zones.Count == 0 && group is not null)
            c.Partial(n, "Sin zona DNS privada conectada: el nombre del servicio seguirá apuntando a su IP pública.");
        // En Fabric, Private Link apunta a un recurso propio de cada área de trabajo, no a la capacidad.
        var id =
            target.Service == "fabric"
                ? c.NodeParam(n, "fabric_private_link_id", "identificador del recurso Microsoft.Fabric/privateLinkServicesForFabric.")
                : c.Id(PrivateTarget(c, target));
        if (c.Bicep)
        {
            var connection = A(
                O(
                    ("name", "principal"),
                    (
                        "properties",
                        O(("privateLinkServiceId", id), ("groupIds", group is null ? null : A(group)), ("requestMessage", manual ? "ArchSimulator" : null))
                    )
                )
            );
            c.Arm(
                n,
                null,
                "Microsoft.Network/privateEndpoints" + Net,
                c.Name(n),
                O(
                    ("location", c.Loc(subnet)),
                    (
                        "properties",
                        O(
                            ("subnet", O(("id", c.Id(subnet)))),
                            ("privateLinkServiceConnections", manual ? null : connection),
                            ("manualPrivateLinkServiceConnections", manual ? connection : null)
                        )
                    )
                ),
                relation: true
            );
            if (zones.Count > 0)
                c.Arm(
                    n,
                    "dns",
                    "Microsoft.Network/privateEndpoints/privateDnsZoneGroups" + Net,
                    "default",
                    O(
                        (
                            "properties",
                            O(("privateDnsZoneConfigs", zones.Select(z => O(("name", c.Sym(z)), ("properties", O(("privateDnsZoneId", c.Id(z)))))).ToArray()))
                        )
                    ),
                    parent: c.Sym(n),
                    relation: true
                );
            return;
        }
        c.Tf(
            n,
            null,
            "azurerm_private_endpoint",
            O(
                ("name", c.Name(n)),
                ("resource_group_name", c.GroupName(c.GroupOf(n))),
                ("location", c.Loc(subnet)),
                ("subnet_id", c.Id(subnet)),
                (
                    "private_service_connection",
                    B(
                        ("name", "principal"),
                        ("private_connection_resource_id", id),
                        ("subresource_names", group is null ? null : A(group)),
                        ("is_manual_connection", manual),
                        ("request_message", manual ? "ArchSimulator" : null)
                    )
                ),
                ("private_dns_zone_group", zones.Count == 0 ? null : B(("name", "default"), ("private_dns_zone_ids", zones.Select(c.Id).ToArray())))
            ),
            relation: true
        );
    }

    private static void Relationships(IacContext c)
    {
        foreach (var l in c.Arch.Links)
        {
            if (c.Ix.Node(l.From) is not { } from || c.Ix.Node(l.To) is not { } to || from == to)
                continue;
            switch (l.Kind)
            {
                case LinkKind.Peering when c.Has(from) && c.Has(to) && (from.Service == "virtualHub" || to.Service == "virtualHub"):
                    HubConnection(c, l, from.Service == "virtualHub" ? to : from, from.Service == "virtualHub" ? from : to);
                    break;
                case LinkKind.Association when from.Service == "pod" && to.Service == "managedIdentity":
                    PodIdentity(c, l, from, to);
                    break;
                case LinkKind.Association when to.Service == "pod" && from.Service == "managedIdentity":
                    PodIdentity(c, l, to, from);
                    break;
                case LinkKind.Peering when c.Has(from) && c.Has(to):
                    Peering(c, l, from, to);
                    break;
                case LinkKind.DnsLink:
                    DnsLink(c, l, from, to);
                    break;
                case LinkKind.Diagnostics when !c.IsDone(l) && c.Has(from) && c.Has(to):
                    Diagnostics(c, l, from, to);
                    break;
                case LinkKind.Rbac:
                    Role(c, l, from, to);
                    break;
            }
        }
        foreach (var n in c.Ix.Of("dataFactory", "dataExplorer", "fabric"))
            ManagedEndpoints(c, n);
        if (c.Options.SingleGroup)
            return;
        foreach (var g in c.Groups.Where(g => g.Node is not null))
        {
            c.Ignore(g.Node!, "tags");
            if (c.Flag(g.Node!, "deleteLock") == true)
                Lock(c, g);
        }
        foreach (var s in c.Ix.Of("subscription"))
        {
            c.Ignore(s, "purpose");
            if (s.Get("budget") == "true")
                Budget(c, s);
        }
    }

    private static void Peering(IacContext c, Link l, Node a, Node b)
    {
        bool HasGateway(Node v) => c.Ix.Of("vpnGateway", "expressRouteGateway").Any(g => c.Ix.Vnet(g) == v && c.Has(g));
        bool? forwarded = l.Get("allowForwardedTraffic") is { } f ? f == "true" : null;
        var transit = l.Get("gatewayTransit") == "true";
        if (transit && HasGateway(a) == HasGateway(b))
        {
            c.Partial(
                a,
                $"Comparte gateway con «{b.Name}», pero {(HasGateway(a) ? "las dos VNets tienen uno" : "ninguna de las dos tiene uno")}: no se activa."
            );
            transit = false;
        }
        c.Done(l);
        foreach (var (from, to) in new[] { (a, b), (b, a) })
        {
            var gives = transit && HasGateway(from);
            var uses = transit && !gives;
            // El peering que usa el gateway solo se puede crear cuando el gateway existe.
            var gateways = uses ? c.Ix.Of("vpnGateway", "expressRouteGateway").Where(g => c.Ix.Vnet(g) == to && c.Has(g)).Select(g => c.Sym(g)).ToArray() : [];
            var symbol = c.LinkSym(l, from == a ? "ida" : "vuelta");
            var name = $"a-{c.Sym(to).Replace('_', '-')}";
            if (c.Bicep)
                c.ArmAs(
                    from,
                    symbol,
                    "Microsoft.Network/virtualNetworks/virtualNetworkPeerings" + Net,
                    name,
                    O(
                        (
                            "properties",
                            O(
                                ("remoteVirtualNetwork", O(("id", c.Id(to)))),
                                ("allowVirtualNetworkAccess", true),
                                ("allowForwardedTraffic", forwarded),
                                ("allowGatewayTransit", gives ? true : null),
                                ("useRemoteGateways", uses ? true : null)
                            )
                        )
                    ),
                    c.Sym(from),
                    null,
                    true,
                    gateways
                );
            else
                c.TfAs(
                    from,
                    symbol,
                    "azurerm_virtual_network_peering",
                    O(
                        ("name", name),
                        ("resource_group_name", c.GroupName(c.GroupOf(from))),
                        ("virtual_network_name", c.P(c.Sym(from), "name", "name")),
                        ("remote_virtual_network_id", c.Id(to)),
                        ("allow_virtual_network_access", true),
                        ("allow_forwarded_traffic", forwarded),
                        ("allow_gateway_transit", gives ? true : null),
                        ("use_remote_gateways", uses ? true : null)
                    ),
                    true,
                    gateways
                );
        }
    }

    private static void DnsLink(IacContext c, Link l, Node from, Node to)
    {
        var (zone, vnet) = from.Service == "privateDnsZone" ? (from, to) : (to, from);
        if (zone.Service != "privateDnsZone" || vnet.Service != "vnet" || !c.Has(zone) || !c.Has(vnet))
            return;
        c.Done(l);
        var symbol = c.LinkSym(l, "vinculo");
        var name = c.Sym(vnet).Replace('_', '-');
        if (c.Bicep)
            c.ArmAs(
                zone,
                symbol,
                "Microsoft.Network/privateDnsZones/virtualNetworkLinks@2024-06-01",
                name,
                O(("location", "global"), ("properties", O(("registrationEnabled", false), ("virtualNetwork", O(("id", c.Id(vnet))))))),
                c.Sym(zone),
                null,
                true,
                null
            );
        else
            c.TfAs(
                zone,
                symbol,
                "azurerm_private_dns_zone_virtual_network_link",
                O(("name", name), ("private_dns_zone_id", c.Id(zone)), ("virtual_network_id", c.Id(vnet)), ("registration_enabled", false)),
                true,
                null
            );
    }

    /// <summary>Servicios cuya configuración de diagnóstico admite el grupo «allLogs».</summary>
    private static readonly string[] Loggable =
    [
        "nsg",
        "azureFirewall",
        "bastion",
        "vpnGateway",
        "expressRouteGateway",
        "applicationGateway",
        "frontDoor",
        "keyVault",
        "acr",
        "postgres",
        "cosmosDb",
        "serviceBus",
        "eventHubs",
        "eventGrid",
        "appConfig",
        "foundryAccount",
        "contentSafety",
        "aiSearch",
        "apim",
        "aiGateway",
        "containerApps",
        "aks",
        "appService",
        "functionApp",
        "staticWebApp",
        "sqlDatabase",
        "sqlManagedInstance",
        "mysql",
        "recoveryVault",
        "logicApp",
        "dataFactory",
        "databricks",
        "dataExplorer",
        "signalR",
        "webPubSub",
        "iotHub",
        "virtualDesktop",
        "batch",
        "trafficManager",
    ];

    private static void Diagnostics(IacContext c, Link l, Node from, Node to)
    {
        if (!Loggable.Contains(from.Service) || to.Service is not ("logAnalytics" or "storage"))
            return;
        c.Done(l);
        // En SQL los registros son de la base de datos, y en Container Apps, del entorno.
        var target = from.Service switch
        {
            "sqlDatabase" => c.Sym(from, "base"),
            "containerApps" => EnvironmentOf(c, from),
            _ => c.Sym(from),
        };
        var symbol = c.LinkSym(l, "diagnostico");
        var name = $"a-{c.Sym(to).Replace('_', '-')}";
        var logs = to.Service == "logAnalytics";
        if (c.Bicep)
            c.ArmAs(
                from,
                symbol,
                "Microsoft.Insights/diagnosticSettings@2021-05-01-preview",
                name,
                O(
                    (
                        "properties",
                        O(
                            ("workspaceId", logs ? c.Id(to) : null),
                            ("storageAccountId", logs ? null : c.Id(to)),
                            ("logs", A(O(("categoryGroup", "allLogs"), ("enabled", true))))
                        )
                    )
                ),
                null,
                target,
                true,
                null
            );
        else
            c.TfAs(
                from,
                symbol,
                "azurerm_monitor_diagnostic_setting",
                O(
                    ("name", name),
                    ("target_resource_id", c.Id(target)),
                    ("log_analytics_workspace_id", logs ? c.Id(to) : null),
                    ("storage_account_id", logs ? null : c.Id(to)),
                    ("enabled_log", B(("category_group", "allLogs")))
                ),
                true,
                null
            );
    }

    // https://learn.microsoft.com/azure/role-based-access-control/built-in-roles
    private static readonly Dictionary<string, string> Roles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Owner"] = "8e3af657-a8ff-443c-a75c-2fe8c4bcb635",
        ["Contributor"] = "b24988ac-6180-42a0-ab88-20f7382dd24c",
        ["Reader"] = "acdd72a7-3385-48ef-bd42-f606fba81ae7",
        ["User Access Administrator"] = "18d7d88d-d35e-4fb5-a5c3-7773c20a72d9",
        ["Network Contributor"] = "4d97b98b-1d4f-4787-a291-c67834d212e7",
        ["Virtual Machine Contributor"] = "9980e02c-c2be-4d73-94e8-173b1dc7cf3c",
        ["Managed Identity Operator"] = "f1a07417-d97a-45cb-824c-7a7467783830",
        ["AcrPull"] = "7f951dda-4ed3-4680-a7ca-43fe172d538d",
        ["AcrPush"] = "8311e382-0749-4cb8-b61a-304f252e45ec",
        ["Storage Blob Data Reader"] = "2a2b9908-6ea1-4ae2-8e65-a410df84e7d1",
        ["Storage Blob Data Contributor"] = "ba92f5b4-2d11-453d-a403-e96b0029c9fe",
        ["Storage Blob Data Owner"] = "b7e6dc6d-f1e8-4753-8033-0f276bb0955b",
        ["Storage File Data SMB Share Reader"] = "aba4ae5f-2193-4029-9191-0cb91df5e314",
        ["Storage File Data SMB Share Contributor"] = "0c867c2a-1d8c-454a-a3db-ab2ea1bdc8bb",
        ["Storage File Data SMB Share Elevated Contributor"] = "a7264617-510b-434b-a828-9731dc254ea7",
        ["Azure Batch Job Submitter"] = "48e5e92e-a480-4e71-aa9c-2778f4c13781",
        ["Azure Batch Data Contributor"] = "6aaa78f1-f7de-44ca-8722-c64a23943cae",
        ["SignalR App Server"] = "420fcaa2-552c-430f-98ca-3264be4806c7",
        ["SignalR REST API Owner"] = "fd53cd77-2268-407a-8f46-7e7863d0f521",
        ["SignalR Service Owner"] = "7e4f1700-ea5a-4f59-8f37-079cfe29dce3",
        ["Web PubSub Service Owner"] = "12cf5a90-567b-43ae-8102-96cf46c7d9b4",
        ["Web PubSub Service Reader"] = "bfb1c7d2-fb1a-466b-b2ba-aee63b92deaf",
        ["IoT Hub Data Contributor"] = "4fc6c259-987e-4a07-842e-c321cc9d413f",
        ["IoT Hub Data Reader"] = "b447c946-2db7-41ec-983d-d8bf3b1c77e3",
        ["Storage Queue Data Contributor"] = "974c5e8b-45b9-4653-ba55-5f855dd0fb88",
        ["Storage Table Data Contributor"] = "0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3",
        ["Azure Service Bus Data Receiver"] = "4f6d3b9b-027b-4f4c-9142-0e5a2a2247e0",
        ["Azure Service Bus Data Sender"] = "69a216fc-b8fb-44d8-bc22-1f3c2cd27a39",
        ["Azure Service Bus Data Owner"] = "090c5cfd-751d-490a-894a-3ce6f1109419",
        ["EventGrid Data Sender"] = "d5a91429-5739-47e2-a06b-3470a27159e7",
        ["Azure Event Hubs Data Receiver"] = "a638d3c7-ab3a-418d-83e6-5f17a39d4fde",
        ["Azure Event Hubs Data Sender"] = "2b629674-e913-4c01-ae53-ef4638d8f975",
        ["Azure Event Hubs Data Owner"] = "f526a384-b230-433a-b45c-95f59c4a2dec",
        ["App Configuration Data Reader"] = "516239f1-63e1-4d78-a4de-a74fb236a071",
        ["App Configuration Data Owner"] = "5ae67dd6-50cb-40e7-96ff-dc2bfa4b606b",
        ["Cognitive Services OpenAI User"] = "5e0bd9bd-7b93-4f28-af87-19fc36ad61bd",
        ["Cognitive Services OpenAI Contributor"] = "a001fd3d-188f-4b5d-821b-7da978bf7442",
        ["Cognitive Services User"] = "a97b65f3-24c7-4388-baec-2e87135dc908",
        ["Cognitive Services Contributor"] = "25fbc0a9-bd7c-42a3-aa1a-3b75d497ee68",
        ["Foundry User"] = "53ca6127-db72-4b80-b1b0-d745d6d5456d",
        ["Foundry Project Manager"] = "eadc314b-1a2d-4efa-be10-5d325db5065e",
        ["Search Index Data Reader"] = "1407120a-92aa-4202-b7e9-c0e197c71c8f",
        ["Search Index Data Contributor"] = "8ebe5a00-799e-43f5-93ac-243d3dce84a7",
        ["Search Service Contributor"] = "7ca78c08-252a-4471-8644-bb5ff32d4ba0",
        ["Key Vault Secrets User"] = "4633458b-17de-408a-b874-0445c86b69e6",
        ["Key Vault Crypto User"] = "12338af0-0e69-4776-bea7-57ae8d297424",
        ["Key Vault Secrets Officer"] = "b86a8fe4-44ce-4948-aee5-eccb2c155cd7",
        ["Key Vault Administrator"] = "00482a5a-887f-4fb3-b363-3b7fe8e74483",
        ["Key Vault Reader"] = "21090545-7ca7-4776-b22c-e363652d74d2",
        ["Key Vault Crypto Service Encryption User"] = "e147488a-f6f5-4113-8e2d-b22465e65bf6",
        ["Key Vault Certificate User"] = "db79e9a7-68ee-4b58-9aeb-b90e7c24fcba",
        ["Monitoring Metrics Publisher"] = "3913510d-42f4-4e42-8a64-420c390055eb",
        ["Log Analytics Reader"] = "73c42c96-874c-492b-b04d-ab87d138a893",
        ["Log Analytics Contributor"] = "92aaf0da-9dab-42b6-94a3-d43ce8d16293",
    };

    /// <summary>Roles que Microsoft ha cambiado de nombre: Terraform los busca por el actual.</summary>
    private static readonly Dictionary<string, string> Renamed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Azure AI User"] = "Foundry User",
        ["Azure AI Project Manager"] = "Foundry Project Manager",
    };

    private static void Role(IacContext c, Link l, Node from, Node to)
    {
        var name = l.Get("role");
        void No(string why)
        {
            c.Done(l);
            c.Partial(from, $"Rol {(name is null ? "" : $"«{name}» ")}en «{to.Name}»: sin generar. {why}");
        }
        if (l.Get("conditional") == "true")
            c.Partial(from, $"El rol en «{to.Name}» se declara con condición o PIM: se crearía permanente, así que no se genera.");
        if (l.Get("conditional") == "true")
        {
            c.Done(l);
            return;
        }
        if (from.Service == "agentService")
        {
            No("La identidad del agente se crea con el agente, fuera de este código.");
            return;
        }
        // Un pod actúa con la identidad que tiene conectada.
        if (from.Service == "pod" && c.Ix.Linked(from, LinkKind.Association, "managedIdentity").FirstOrDefault(c.Has) is { } own)
            from = own;
        if (!c.Has(from))
        {
            No($"«{from.Name}» no se genera.");
            return;
        }
        if (name is null)
        {
            No("Falta indicar el rol.");
            return;
        }
        if (to.Service is "sqlDatabase" or "sqlManagedInstance" or "postgres" or "mysql" or "redis" or "dataExplorer")
        {
            No("Los permisos sobre los datos se dan dentro del propio servicio, no con roles de Azure.");
            return;
        }
        var group =
            to.Service == "resourceGroup"
                ? c.Options.SingleGroup
                    ? c.Groups[0]
                    : c.Groups.First(g => g.Node == to)
                : null;
        if (to.Service == "subscription")
        {
            No("Los roles sobre toda la suscripción se asignan aparte.");
            return;
        }
        if (group is null && !c.Has(to))
        {
            No($"«{to.Name}» no se genera.");
            return;
        }
        if (Principal(c, from) is not { } principal)
        {
            No($"«{from.Name}» no tiene una managed identity en el diagrama.");
            return;
        }
        c.Done(l);
        var symbol = c.LinkSym(l, "rol");
        if (to.Service == "cosmosDb" && name.StartsWith("Cosmos DB Built-in Data", StringComparison.OrdinalIgnoreCase))
        {
            var role = name.EndsWith("Reader", StringComparison.OrdinalIgnoreCase)
                ? "00000000-0000-0000-0000-000000000001"
                : "00000000-0000-0000-0000-000000000002";
            var definition = c.Cat(c.Id(to), "/sqlRoleDefinitions/", role);
            if (c.Bicep)
                c.ArmAs(
                    to,
                    symbol,
                    "Microsoft.DocumentDB/databaseAccounts/sqlRoleAssignments@2024-11-15",
                    c.Call("guid", c.Id(to), c.Id(from), role),
                    O(("properties", O(("principalId", principal), ("roleDefinitionId", definition), ("scope", c.Id(to))))),
                    c.Sym(to),
                    null,
                    true,
                    null
                );
            else
                c.TfAs(
                    to,
                    symbol,
                    "azurerm_cosmosdb_sql_role_assignment",
                    O(
                        ("resource_group_name", c.GroupName(c.GroupOf(to))),
                        ("account_name", c.P(c.Sym(to), "name", "name")),
                        ("role_definition_id", definition),
                        ("principal_id", principal),
                        ("scope", c.Id(to))
                    ),
                    true,
                    null
                );
            return;
        }
        if (Renamed.TryGetValue(name, out var current))
        {
            c.Note(IacNoteKind.Changed, from, $"El rol «{name}» se llama ahora «{current}» en Azure.");
            name = current;
        }
        if (!c.Bicep)
        {
            c.TfAs(
                from,
                symbol,
                "azurerm_role_assignment",
                O(
                    ("scope", group is null ? c.Id(to) : c.GroupId(group)),
                    ("role_definition_name", name),
                    ("principal_id", principal),
                    ("principal_type", "ServicePrincipal")
                ),
                true,
                null
            );
            return;
        }
        object guid = Roles.TryGetValue(name, out var known)
            ? known
            : c.NodeParam(from, $"role_{c.Sym(to)}", $"identificador (GUID) del rol «{name}» en «{to.Name}».");
        var body = O(
            (
                "properties",
                O(
                    ("roleDefinitionId", c.Call("subscriptionResourceId", "Microsoft.Authorization/roleDefinitions", guid)),
                    ("principalId", principal),
                    ("principalType", "ServicePrincipal")
                )
            )
        );
        const string type = "Microsoft.Authorization/roleAssignments@2022-04-01";
        if (group is null)
            // Una subnet no tiene recurso propio en el código: el rol se da en su VNet solo si lo es el destino.
            if (to.Service == "subnet")
                c.Partial(from, $"Rol «{name}» en la subnet «{to.Name}»: sin generar en Bicep.");
            else
                c.ArmAs(to, symbol, type, c.Call("guid", c.Id(to), c.Id(from), guid), body, null, c.Sym(to), true, null);
        else
            c.Add(
                new(symbol, type, c.Call("guid", IacContext.Raw("resourceGroup().id"), c.Id(from), guid), body)
                {
                    Group = group,
                    Sub = group.Sub,
                    Relation = true,
                }
            );
    }

    private static Expr? Principal(IacContext c, Node n)
    {
        if (n.Service == "managedIdentity")
            return c.P(c.Sym(n), "properties.principalId", "principal_id");
        var body = c.Find(c.Sym(n)).Body.FirstOrDefault(x => x.Key is "identity").Value;
        var o = body is Blocks b ? b.Items[0] : body as Obj;
        if (o?.FirstOrDefault(x => x.Key is "type").Value is not string type)
            return null;
        if (type.StartsWith("SystemAssigned", StringComparison.Ordinal))
            return c.P(c.Sym(n), "identity.principalId", "identity[0].principal_id");
        return c.Ix.Linked(n, LinkKind.Association, "managedIdentity").FirstOrDefault(c.Has) is { } m ? Principal(c, m) : null;
    }

    private static void Lock(IacContext c, Group g)
    {
        var symbol = $"{g.Symbol}_bloqueo";
        c.Add(
            c.Bicep
                ? new(symbol, "Microsoft.Authorization/locks@2020-05-01", "no-borrar", O(("properties", O(("level", "CanNotDelete")))))
                {
                    Group = g,
                    Sub = g.Sub,
                    Relation = true,
                }
                : new(symbol, "azurerm_management_lock", null, O(("name", "no-borrar"), ("scope", c.GroupId(g)), ("lock_level", "CanNotDelete")))
                {
                    Group = g,
                    Sub = g.Sub,
                    Family = "relaciones",
                }
        );
    }

    private static void Budget(IacContext c, Node s)
    {
        var sub = c.Subs.First(x => x.Symbol == c.Sym(s));
        var amount = c.Number(s, "budget_amount", "importe mensual del presupuesto.");
        var start = c.Param(new("budget_start", "Primer día del mes en que empiezan los presupuestos, con la forma 2030-01-01."));
        var mail = c.Param(new("budget_email", "Correo que recibe los avisos de presupuesto."));
        var threshold = c.Param(new("budget_threshold", "Porcentaje del presupuesto que dispara el aviso.") { Number = true });
        var symbol = c.Sym(s, "presupuesto");
        if (c.Bicep)
            Governance(
                c,
                sub,
                symbol,
                "Microsoft.Consumption/budgets@2024-08-01",
                "mensual",
                O(
                    (
                        "properties",
                        O(
                            ("category", "Cost"),
                            ("amount", amount),
                            ("timeGrain", "Monthly"),
                            ("timePeriod", O(("startDate", start))),
                            (
                                "notifications",
                                O(("aviso", O(("enabled", true), ("operator", "GreaterThanOrEqualTo"), ("threshold", threshold), ("contactEmails", A(mail)))))
                            )
                        )
                    )
                )
            );
        else
            Governance(
                c,
                sub,
                symbol,
                "azurerm_consumption_budget_subscription",
                null,
                O(
                    ("name", "mensual"),
                    ("subscription_id", SubscriptionId(c, sub)),
                    ("amount", amount),
                    ("time_grain", "Monthly"),
                    ("time_period", B(("start_date", c.Cat(start, "T00:00:00Z")))),
                    ("notification", B(("operator", "GreaterThanOrEqualTo"), ("threshold", threshold), ("contact_emails", A(mail))))
                )
            );
    }
}
