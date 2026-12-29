using System.Globalization;
using ArchSimulator.Core.Model;
using static ArchSimulator.Core.Iac.V;

namespace ArchSimulator.Core.Iac;

// Red global: Virtual WAN, Traffic Manager y Private Link Service.
internal static partial class Emitters
{
    private static void VirtualWan(IacContext c, Node n)
    {
        var type = c.Need(n, "sku", "tipo de Virtual WAN.", "Standard", "Basic");
        if (c.Bicep)
            c.Arm(n, null, "Microsoft.Network/virtualWans" + Net, c.Name(n), O(("location", c.Loc(n)), ("properties", O(("type", type)))));
        else
            c.Tf(n, null, "azurerm_virtual_wan", c.Base(n).Add("type", type));
    }

    private static void VirtualHub(IacContext c, Node n)
    {
        if (c.Ix.Parent(n) is not { Service: "virtualWan" } wan || !c.Has(wan))
        {
            Skip(c, n, "Necesita estar dentro de una Virtual WAN.");
            return;
        }
        var prefix = c.Need(n, "addressPrefix", "rango del hub, por ejemplo 10.100.0.0/23.");
        var sku = wan.Get("sku");
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.Network/virtualHubs" + Net,
                c.Name(n),
                O(("location", c.Loc(n)), ("properties", O(("sku", sku), ("addressPrefix", prefix), ("virtualWan", O(("id", c.Id(wan)))))))
            );
        else
            c.Tf(n, null, "azurerm_virtual_hub", c.Base(n).Add("sku", sku).Add("address_prefix", prefix).Add("virtual_wan_id", c.Id(wan)));
        if (c.Get(n, "routingIntent") is not (null or "none") && !c.Ix.Children(n).Any(x => x.Service == "azureFirewall"))
            c.Partial(n, "El routing intent necesita un Azure Firewall dentro del hub: sin generar.");
    }

    /// <summary>Hub de Virtual WAN donde está el elemento, si ya se ha generado.</summary>
    private static Node? HubOf(IacContext c, Node n) => c.Ix.Parent(n) is { Service: "virtualHub" } h && c.Has(h) ? h : null;

    /// <summary>Lo que cada hub envía a su firewall.</summary>
    private static void RoutingIntent(IacContext c, Node hub, Node firewall)
    {
        var intent = hub.Get("routingIntent");
        var policies = new List<Obj>();
        foreach (var (key, name, destination) in new[] { ("private", "PrivateTraffic", "PrivateTraffic"), ("internet", "PublicTraffic", "Internet") })
            if (intent == key || intent == "both")
                policies.Add(
                    c.Bicep
                        ? O(("name", name), ("destinations", A(destination)), ("nextHop", c.Id(firewall)))
                        : O(("name", name), ("destinations", A(destination)), ("next_hop", c.Id(firewall)))
                );
        if (policies.Count == 0)
            return;
        if (c.Bicep)
            c.Arm(
                hub,
                "intencion",
                "Microsoft.Network/virtualHubs/routingIntent" + Net,
                "intencion",
                O(("properties", O(("routingPolicies", policies.ToArray())))),
                parent: c.Sym(hub)
            );
        else
            c.Tf(
                hub,
                "intencion",
                "azurerm_virtual_hub_routing_intent",
                O(("name", "intencion"), ("virtual_hub_id", c.Id(hub)), ("routing_policy", Many(policies)))
            );
    }

    /// <summary>Los gateways de un hub son otro tipo de recurso: su capacidad se mide en unidades de escala.</summary>
    private static void HubGateway(IacContext c, Node n, Node hub)
    {
        var vpn = n.Service == "vpnGateway";
        c.Ignore(n, "sku", "zoneRedundant", "activeActive", "circuits", "ip");
        if (n.Get("sku") is { } sku)
            c.Partial(n, $"Dentro de un hub no se usa el SKU «{sku}»: la capacidad se mide en unidades de escala.");
        var units = c.Number(n, "scale_units", vpn ? "unidades de escala, de 500 Mbps cada una." : "unidades de escala, de 2 Gbps cada una.");
        if (c.Bicep)
            c.Arm(
                n,
                null,
                (vpn ? "Microsoft.Network/vpnGateways" : "Microsoft.Network/expressRouteGateways") + Net,
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("virtualHub", O(("id", c.Id(hub)))),
                            ("vpnGatewayScaleUnit", vpn ? units : null),
                            ("autoScaleConfiguration", vpn ? null : O(("bounds", O(("min", units)))))
                        )
                    )
                )
            );
        else
            c.Tf(
                n,
                null,
                vpn ? "azurerm_vpn_gateway" : "azurerm_express_route_gateway",
                c.Base(n).Add("virtual_hub_id", c.Id(hub)).Add(vpn ? "scale_unit" : "scale_units", units)
            );
    }

    private static void HubConnection(IacContext c, Link l, Node vnet, Node hub)
    {
        c.Done(l);
        var symbol = c.LinkSym(l, "conexion");
        var name = $"a-{c.Sym(vnet).Replace('_', '-')}";
        bool? internet = hub.Get("routingIntent") is { } i ? i is "internet" or "both" : null;
        // El gateway del hub y el routing intent se crean antes: el router del hub no admite cambios simultáneos.
        var after = c.Ix.Children(hub).Where(c.Has).Select(x => c.Sym(x)).ToArray();
        if (c.Bicep)
            c.ArmAs(
                hub,
                symbol,
                "Microsoft.Network/virtualHubs/hubVirtualNetworkConnections" + Net,
                name,
                O(("properties", O(("remoteVirtualNetwork", O(("id", c.Id(vnet)))), ("enableInternetSecurity", internet)))),
                c.Sym(hub),
                null,
                true,
                after
            );
        else
            c.TfAs(
                hub,
                symbol,
                "azurerm_virtual_hub_connection",
                O(("name", name), ("virtual_hub_id", c.Id(hub)), ("remote_virtual_network_id", c.Id(vnet)), ("internet_security_enabled", internet)),
                true,
                after
            );
    }

    private static void TrafficManager(IacContext c, Node n)
    {
        const string api = "@2022-04-01";
        var method = c.Need(n, "routingMethod", "método de reparto.", "Performance", "Priority", "Weighted", "Geographic", "MultiValue", "Subnet");
        if (method is "Geographic" or "Subnet" or "MultiValue")
            c.Partial(n, $"El método «{method}» necesita datos de cada endpoint que no están en el diagrama: añádelos antes de desplegar.");
        var path = c.NodeParam(n, "health_path", "ruta de la comprobación de estado, por ejemplo /health.");
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.Network/trafficManagerProfiles" + api,
                c.Name(n),
                O(
                    ("location", "global"),
                    (
                        "properties",
                        O(
                            ("trafficRoutingMethod", method),
                            ("dnsConfig", O(("relativeName", c.Name(n)), ("ttl", 60))),
                            ("monitorConfig", O(("protocol", "HTTPS"), ("port", 443), ("path", path))),
                            ("maxReturn", method is "MultiValue" ? 2 : null)
                        )
                    )
                )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_traffic_manager_profile",
                c.Base(n, location: false)
                    .Add("traffic_routing_method", method)
                    .Add("max_return", method is "MultiValue" ? 2 : null)
                    .Add("dns_config", B(("relative_name", c.Name(n)), ("ttl", 60)))
                    .Add("monitor_config", B(("protocol", "HTTPS"), ("port", 443), ("path", path)))
            );
        var i = 0;
        foreach (var to in Targets(c, n).Select(t => t.To).Distinct())
        {
            // App Service y las IP públicas se enlazan por su identificador; el resto, por su nombre.
            var pip = to.Service is "applicationGateway" or "loadBalancer" && c.Exists(c.Sym(to, "pip"));
            Expr? id =
                to.Service == "appService" && c.Has(to) ? c.Id(to)
                : pip ? c.Id(c.Sym(to, "pip"))
                : null;
            var host = id is null ? PublicHost(c, to) : null;
            if (id is null && host is null)
            {
                c.Partial(n, $"No se puede añadir «{to.Name}» como endpoint.");
                continue;
            }
            i++;
            if (pip)
                c.Partial(to, "Traffic Manager exige que su IP pública tenga una etiqueta DNS.");
            var part = $"endpoint_{i.ToString(CultureInfo.InvariantCulture)}";
            var name = $"endpoint-{i.ToString(CultureInfo.InvariantCulture)}";
            var place = id is null && method is "Performance" ? c.Loc(to) : null;
            if (c.Bicep)
                c.Arm(
                    n,
                    part,
                    $"Microsoft.Network/trafficManagerProfiles/{(id is null ? "externalEndpoints" : "azureEndpoints")}{api}",
                    name,
                    O(("properties", O(("targetResourceId", id), ("target", host), ("endpointLocation", place), ("priority", i), ("weight", 1)))),
                    parent: c.Sym(n),
                    relation: true
                );
            else
                c.Tf(
                    n,
                    part,
                    id is null ? "azurerm_traffic_manager_external_endpoint" : "azurerm_traffic_manager_azure_endpoint",
                    O(
                        ("name", name),
                        ("profile_id", c.Id(n)),
                        ("target_resource_id", id),
                        ("target", host),
                        ("endpoint_location", place),
                        ("priority", i),
                        ("weight", 1)
                    ),
                    relation: true
                );
        }
        if (i == 0)
            c.Partial(n, "Sin endpoints: no hay conexiones de tráfico hacia servicios publicados.");
    }

    /// <summary>Nombre público de un destino, sin los que solo tienen dirección privada.</summary>
    private static Expr? PublicHost(IacContext c, Node to) =>
        to.Service == "frontDoor" && c.Exists(c.Sym(to, "endpoint")) ? c.P(c.Sym(to, "endpoint"), "properties.hostName", "host_name")
        : to.Service is "vm" or "loadBalancer" ? null
        : HostOf(c, to);

    private static void PrivateLinkService(IacContext c, Node n)
    {
        if (SubnetOf(c, n) is not { } subnet)
            return;
        var link = c.Ix.LinksOf(n, LinkKind.Association).FirstOrDefault(l => Other(c, l, n) is { Service: "loadBalancer" } b && c.Has(b));
        if (link is null)
        {
            Skip(c, n, "No está asociado a ningún Load Balancer que se genere.");
            return;
        }
        c.Done(link);
        var balancer = Other(c, link, n)!;
        var front = c.Cat(c.Id(balancer), "/frontendIPConfigurations/frontal");
        var ip = c.Get(n, "ip");
        var proxy = c.Flag(n, "proxyProtocol");
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.Network/privateLinkServices" + Net,
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("enableProxyProtocol", proxy),
                            ("loadBalancerFrontendIpConfigurations", A(O(("id", front)))),
                            (
                                "ipConfigurations",
                                A(
                                    O(
                                        ("name", "nat"),
                                        (
                                            "properties",
                                            O(
                                                ("primary", true),
                                                ("subnet", O(("id", c.Id(subnet)))),
                                                ("privateIPAllocationMethod", ip is null ? "Dynamic" : "Static"),
                                                ("privateIPAddress", ip)
                                            )
                                        )
                                    )
                                )
                            )
                        )
                    )
                )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_private_link_service",
                c.Base(n)
                    .Add("proxy_protocol_enabled", proxy)
                    .Add("load_balancer_frontend_ip_configuration_ids", A(front))
                    .Add("nat_ip_configuration", B(("name", "nat"), ("primary", true), ("subnet_id", c.Id(subnet)), ("private_ip_address", ip)))
            );
    }

    /// <summary>Private endpoints de la red gestionada de Data Factory y Data Explorer.</summary>
    private static void ManagedEndpoints(IacContext c, Node n)
    {
        if (n.Get("managedPrivateEndpoints") is not { } list || !c.Has(n))
            return;
        c.Ignore(n, "managedPrivateEndpoints");
        if (n.Service == "fabric")
        {
            c.Partial(n, $"Managed private endpoints ({list}): se crean en cada área de trabajo de Fabric.");
            return;
        }
        if (n.Service == "dataFactory" && n.Get("managedVnet") != "true")
        {
            c.Partial(n, "Los managed private endpoints necesitan la red gestionada: sin generar.");
            return;
        }
        var i = 0;
        foreach (var to in c.Arch.Nodes.Where(x => c.Ix.Lists(n, "managedPrivateEndpoints", x)))
        {
            if (!c.Has(to) || to.Service == "fabric" || (GroupIds.GetValueOrDefault(to.Service) ?? (to.Service == "storage" ? "blob" : null)) is not { } group)
            {
                c.Partial(n, $"Managed private endpoint hacia «{to.Name}»: sin generar.");
                continue;
            }
            i++;
            var symbol = c.Sym(n, $"mpe_{i.ToString(CultureInfo.InvariantCulture)}");
            var name = $"mpe-{i.ToString(CultureInfo.InvariantCulture)}";
            var id = c.Id(PrivateTarget(c, to));
            var factory = n.Service == "dataFactory";
            if (c.Bicep)
                c.ArmAs(
                    n,
                    symbol,
                    factory
                        ? "Microsoft.DataFactory/factories/managedVirtualNetworks/managedPrivateEndpoints@2018-06-01"
                        : "Microsoft.Kusto/clusters/managedPrivateEndpoints@2024-04-13",
                    name,
                    O(("properties", O(("groupId", group), ("privateLinkResourceId", id)))),
                    factory ? c.Sym(n, "red") : c.Sym(n),
                    null,
                    true,
                    null
                );
            else if (factory)
                c.TfAs(
                    n,
                    symbol,
                    "azurerm_data_factory_managed_private_endpoint",
                    O(("name", name), ("data_factory_id", c.Id(n)), ("target_resource_id", id), ("subresource_name", group)),
                    true,
                    null
                );
            else
                c.TfAs(
                    n,
                    symbol,
                    "azurerm_kusto_cluster_managed_private_endpoint",
                    O(
                        ("name", name),
                        ("resource_group_name", c.GroupName(c.GroupOf(n))),
                        ("cluster_name", c.P(c.Sym(n), "name", "name")),
                        ("private_link_resource_id", id),
                        ("group_id", group)
                    ),
                    true,
                    null
                );
        }
        if (i > 0)
            c.Partial(n, "Sus managed private endpoints quedan pendientes hasta que los apruebes en cada servicio de destino.");
    }
}
