using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using static ArchSimulator.Core.Iac.V;

namespace ArchSimulator.Core.Iac;

/// <summary>Qué se escribe para cada servicio, en los dos formatos. Las relaciones van aparte, al final.</summary>
internal static partial class Emitters
{
    /// <summary>En orden de dependencia: cada emisor puede usar lo que han creado los anteriores.</summary>
    private static readonly (string Service, Action<IacContext, Node> Emit)[] Order =
    [
        ("managedIdentity", ManagedIdentity),
        ("logAnalytics", LogAnalytics),
        ("appInsights", AppInsights),
        ("sentinel", Sentinel),
        ("nsg", Nsg),
        ("routeTable", RouteTable),
        ("ddosProtection", Ddos),
        ("natGateway", NatGateway),
        ("privateDnsZone", PrivateDnsZone),
        ("vnet", Vnet),
        ("virtualWan", VirtualWan),
        ("virtualHub", VirtualHub),
        ("azureFirewall", AzureFirewall),
        ("bastion", Bastion),
        ("vpnGateway", Gateway),
        ("expressRouteGateway", Gateway),
        ("dnsResolver", DnsResolver),
        ("loadBalancer", LoadBalancer),
        ("privateLinkService", PrivateLinkService),
        ("storage", Storage),
        ("azureFiles", AzureFiles),
        ("netAppFiles", NetAppFiles),
        ("keyVault", KeyVault),
        ("acr", Acr),
        ("sqlDatabase", Sql),
        ("sqlManagedInstance", SqlManagedInstance),
        ("postgres", Postgres),
        ("mysql", MySql),
        ("cosmosDb", Cosmos),
        ("redis", Redis),
        ("serviceBus", Messaging),
        ("eventHubs", Messaging),
        ("eventGrid", EventGrid),
        ("appConfig", AppConfig),
        ("signalR", RealTime),
        ("webPubSub", RealTime),
        ("iotHub", IotHub),
        ("dataFactory", DataFactory),
        ("databricks", Databricks),
        ("fabric", Fabric),
        ("dataExplorer", DataExplorer),
        ("foundryAccount", Foundry),
        ("foundryProject", FoundryProject),
        ("foundryModel", FoundryModel),
        ("aiSearch", AiSearch),
        ("contentSafety", ContentSafety),
        ("apim", Apim),
        ("aiGateway", Apim),
        ("containerApps", ContainerApps),
        ("containerApp", ContainerApp),
        ("containerInstance", ContainerInstance),
        ("batch", Batch),
        ("virtualDesktop", VirtualDesktop),
        ("aks", Aks),
        ("appService", AppService),
        ("functionApp", FunctionApp),
        ("logicApp", LogicApp),
        ("staticWebApp", StaticWebApp),
        ("vm", Vm),
        ("applicationGateway", ApplicationGateway),
        ("vmss", Vmss),
        ("frontDoor", FrontDoor),
        ("trafficManager", TrafficManager),
        ("recoveryVault", RecoveryVault),
        ("monitor", Monitor),
        ("privateEndpoint", PrivateEndpoint),
        ("policy", Policy),
        ("defender", Defender),
    ];

    private static readonly Dictionary<string, string> NotDeployable = new()
    {
        ["internet"] = "Está fuera de Azure.",
        ["onPremises"] = "Está fuera de Azure. La conexión VPN o ExpressRoute necesita datos del otro extremo.",
        ["externalApi"] = "Está fuera de Azure.",
        ["tenant"] = "El tenant ya existe y no se despliega.",
        ["managementGroup"] = "La jerarquía de management groups se gestiona a nivel de tenant.",
        ["entraId"] = "MFA, Conditional Access, PIM y cuentas de emergencia se configuran en Entra ID, no con recursos de Azure.",
        ["agentService"] = "Los agentes se crean con el SDK o el portal de Foundry, no con recursos de Azure. Su cuenta y su proyecto sí se generan.",
        ["pod"] = "Se despliega con Kubernetes (kubectl, Helm o GitOps), no con recursos de Azure. Su clúster y su identidad sí se generan.",
        ["mcpServer"] = "Es una aplicación propia y el diagrama no dice en qué servicio se ejecuta.",
    };

    /// <summary>Se resuelven al preparar los grupos o dentro de su VNet.</summary>
    private static readonly string[] Structural = ["subscription", "resourceGroup", "region", "subnet"];

    private static readonly string[] SubscriptionLevel = ["policy", "defender"];

    /// <summary>Motivo por el que un servicio no se genera, o nulo si sí se genera.</summary>
    public static string? Skipped(string service) => NotDeployable.GetValueOrDefault(service);

    /// <summary>¿Está decidido qué hacer con el servicio? Un test lo exige para todo el catálogo.</summary>
    public static bool Knows(string service) => NotDeployable.ContainsKey(service) || Structural.Contains(service) || Order.Any(o => o.Service == service);

    public static bool InGroup(string service) => Order.Any(o => o.Service == service) && !SubscriptionLevel.Contains(service);

    public static void Run(IacContext c)
    {
        foreach (var n in c.Arch.Nodes)
            if (Skipped(n.Service) is { } reason)
                c.Note(IacNoteKind.NotGenerated, n, reason);
        foreach (var n in c.Ix.Of("subnet").Where(n => c.Ix.Vnet(n) is null))
            c.Note(IacNoteKind.NotGenerated, n, "La subnet no está dentro de ninguna VNet.");
        foreach (var (service, emit) in Order)
        {
            var outside = c.Options.SingleGroup && SubscriptionLevel.Contains(service);
            foreach (var n in c.Ix.Of(service).ToList())
                if (outside)
                    c.Note(IacNoteKind.NotGenerated, n, "Afecta a toda la suscripción y no entra en la prueba.");
                else
                    emit(c, n);
        }
        Relationships(c);
        c.Leftovers();
    }

    private static void Skip(IacContext c, Node n, string reason) => c.Note(IacNoteKind.NotGenerated, n, reason);

    /// <summary>Subnet del elemento; sin ella no se puede crear.</summary>
    private static Node? SubnetOf(IacContext c, Node n)
    {
        if (c.Ix.Subnet(n) is { } s && c.Has(s))
            return s;
        Skip(c, n, "Necesita estar dentro de una subnet de una VNet.");
        return null;
    }

    /// <summary>Subnet a la que se integra o en la que se inyecta un servicio de plataforma.</summary>
    private static Node? OptionalSubnet(IacContext c, Node n)
    {
        if (c.Ix.Subnet(n) is { } own && c.Has(own))
            return Admitted(NetKind.Injection) ? own : null;
        if (c.Ix.LinksOf(n, LinkKind.VnetIntegration).FirstOrDefault() is { } l && c.Ix.Node(l.To) is { } s && c.Has(s))
        {
            c.Done(l);
            return Admitted(NetKind.Integration) ? s : null;
        }
        return null;

        // Un plan sin declarar no impide exportar: ya queda pendiente como parámetro.
        bool Admitted(NetKind kind)
        {
            var a = NetworkSupport.Resolve(n, kind);
            if (a.State != NetState.Unsupported)
                return true;
            c.Partial(n, NetworkSupport.Explain(n, kind, a));
            return false;
        }
    }

    private static string? Pick(string? value, params (string From, string To)[] map) => map.FirstOrDefault(m => m.From == value).To;

    /// <summary>Acceso público en los servicios que solo admiten sí o no. «selected» es sí, con reglas.</summary>
    private static bool? Public(IacContext c, Node n) => c.Get(n, "publicNetworkAccess") is { } v ? v != "disabled" : null;

    private static string? EnabledText(bool? v) =>
        v is { } b
            ? b
                ? "Enabled"
                : "Disabled"
            : null;

    private static bool? Not(bool? v) => v is { } b ? !b : null;

    private static bool? LocalAuth(IacContext c, Node n) => c.Get(n, "localAuth") is { } v ? v == "enabled" : null;

    /// <summary>Redes permitidas, solo si el acceso es «selected».</summary>
    private static (List<Node> Subnets, List<object> Ips)? Selected(IacContext c, Node n, bool subnets = true)
    {
        var selected = c.Get(n, "publicNetworkAccess") == "selected";
        if (!selected)
        {
            c.Ignore(n, "allowedNetworks");
            return null;
        }
        var a = c.Allowed(n);
        if (!subnets && a.Subnets.Count > 0)
        {
            c.Partial(n, $"Este servicio solo admite direcciones IP en sus redes permitidas. Sin generar: {string.Join(", ", a.Subnets.Select(s => s.Name))}.");
            a.Subnets.Clear();
        }
        if (a.Subnets.Count + a.Ips.Count == 0)
            c.Partial(n, "El acceso público está limitado a redes concretas, pero no hay ninguna válida: se bloquean todas.");
        return a;
    }

    private static object[] SubnetIds(IacContext c, List<Node> subnets) => [.. subnets.Select(c.Id)];

    private static object? IdentityOf(IacContext c, Node n, bool always = false, bool single = false)
    {
        var mode = c.Get(n, "identity");
        var users =
            mode == "none" ? [] : c.Ix.LinksOf(n, LinkKind.Association).Where(l => Other(c, l, n) is { Service: "managedIdentity" } m && c.Has(m)).ToList();
        foreach (var l in users)
            c.Done(l);
        var ids = users.Select(l => c.Id(Other(c, l, n)!)).ToArray();
        if (mode == "user" && ids.Length == 0)
            c.Partial(n, "Declara una identidad de usuario, pero no hay ninguna conectada. Se queda sin identidad.");
        var system = mode == "system" || (always && ids.Length == 0);
        if (single && system && ids.Length > 0)
        {
            c.Partial(n, "Este servicio solo admite un tipo de identidad: se usa la de usuario.");
            system = false;
        }
        if (!system && ids.Length == 0)
            return null;
        if (!c.Bicep)
            return B(
                (
                    "type",
                    system && ids.Length > 0 ? "SystemAssigned, UserAssigned"
                    : system ? "SystemAssigned"
                    : "UserAssigned"
                ),
                ("identity_ids", OptA(ids))
            );
        Obj? map = null;
        if (ids.Length > 0)
        {
            map = [];
            foreach (var id in ids)
                map.Add((c.Cat(id), new Obj()));
        }
        return O(
            (
                "type",
                system && ids.Length > 0 ? "SystemAssigned, UserAssigned"
                : system ? "SystemAssigned"
                : "UserAssigned"
            ),
            ("userAssignedIdentities", map)
        );
    }

    private static Node? Other(IacContext c, Link l, Node n) => c.Ix.Node(l.From == n.Id ? l.To : l.From);

    /// <summary>IP pública estática del elemento.</summary>
    private static string Pip(IacContext c, Node n, string part, object? zones, string sku = "Standard")
    {
        var name = c.Name(n, part.Replace('_', '-'));
        return c.Bicep
            ? c.Arm(
                n,
                part,
                "Microsoft.Network/publicIPAddresses@2025-01-01",
                name,
                O(("location", c.Loc(n)), ("sku", O(("name", sku))), ("zones", zones), ("properties", O(("publicIPAllocationMethod", "Static"))))
            )
            : c.Tf(n, part, "azurerm_public_ip", c.Base(n, name).Add("allocation_method", "Static").Add("sku", sku).Add("zones", zones));
    }

    /// <summary>Conexiones de tráfico que salen del elemento, con el puerto declarado o el del servicio.</summary>
    private static IEnumerable<(Link Link, Node To, int? Port)> Targets(IacContext c, Node n) =>
        c
            .Ix.LinksOf(n, LinkKind.Traffic)
            .Where(l => l.From == n.Id)
            .Select(l =>
            {
                var to = c.Ix.Node(l.To)!;
                return (l, to, int.TryParse(l.Get("port"), out var p) ? p : c.Ix.Def(to)?.Ports.Select(x => (int?)x.Port).FirstOrDefault());
            });

    /// <summary>Nombre DNS o IP por el que un equilibrador alcanza el destino.</summary>
    private static Expr? HostOf(IacContext c, Node n) =>
        !c.Has(n)
            ? null
            : n.Service switch
            {
                "appService" or "functionApp" or "logicApp" when !(n.Service == "logicApp" && n.Get("sku") == "Consumption") => c.P(
                    c.Sym(n),
                    "properties.defaultHostName",
                    "default_hostname"
                ),
                "staticWebApp" => c.P(c.Sym(n), "properties.defaultHostname", "default_host_name"),
                "containerApps" when !c.Ix.Children(n).Any() => c.P(c.Sym(n), "properties.configuration.ingress.fqdn", "ingress[0].fqdn"),
                "containerApp" when n.Get("exposure") is "external" or "internal" => c.P(c.Sym(n), "properties.configuration.ingress.fqdn", "ingress[0].fqdn"),
                "apim" or "aiGateway" => c.Bicep
                    ? c.Call("replace", c.P(c.Sym(n), "properties.gatewayUrl", ""), "https://", "")
                    : c.Call("replace", c.P(c.Sym(n), "", "gateway_url"), "https://", ""),
                "storage" => c.Bicep ? c.Cat(c.Name(n), ".blob.", IacContext.Raw("environment().suffixes.storage")) : c.P(c.Sym(n), "", "primary_blob_host"),
                "vm" => c.P(c.Sym(n, "nic"), "properties.ipConfigurations[0].properties.privateIPAddress", "private_ip_address"),
                "loadBalancer" when c.Flag(n, "publicIp") != true => c.P(
                    c.Sym(n),
                    "properties.frontendIPConfigurations[0].properties.privateIPAddress",
                    "private_ip_address"
                ),
                _ => null,
            };
}
