using System.Globalization;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Network;
using static ArchSimulator.Core.Iac.V;

namespace ArchSimulator.Core.Iac;

internal static partial class Emitters
{
    private const string Net = "@2025-01-01";

    private static void Bad(IacContext c, Node n, List<string> lines)
    {
        foreach (var l in lines)
            c.Partial(n, $"Línea que no se entiende y no se genera: «{l}».");
    }

    private static (object? One, object[]? Many) OneOrMany(object[] items) => items.Length == 1 ? (items[0], null) : (null, items);

    /// <summary>Orígenes o destinos como los entiende Azure: una subnet es su prefijo y un recurso, su IP. Null si alguno no se puede traducir.</summary>
    private static object[]? Addresses(IacContext c, Node n, RuleNames names, string spec, string line, bool fqdn = false)
    {
        var result = new List<object>();
        foreach (var t in Items(spec).Cast<string>())
        {
            if (names.Place(t) is not { } place)
            {
                if (!names.Knows(t, fqdn))
                {
                    c.Partial(n, $"Regla sin generar: «{t}» no es un rango ni una etiqueta de Azure, y no está en el diagrama. «{line}».");
                    return null;
                }
                result.Add(t.Equals("Any", StringComparison.OrdinalIgnoreCase) ? "*" : t);
            }
            else if (place.Service == "subnet")
                result.Add(SubnetPrefix(c, place));
            else if (place.Service == "onPremises")
            {
                if (!Cidr.TryParseList(place.Get("cidr"), out var ranges))
                {
                    c.Partial(n, $"Regla sin generar: declara los rangos de {place.Name}. «{line}».");
                    return null;
                }
                result.AddRange(ranges.Select(r => (object)r.ToString()));
            }
            else if (Cidr.TryIp(place.Get("ip"), out var ip))
                result.Add(Cidr.Ip(ip));
            else if (c.Ix.Subnet(place) is { } subnet)
            {
                c.Partial(n, $"Una regla usa el rango de {subnet.Name} en lugar de {place.Name}, que no tiene una IP declarada.");
                result.Add(SubnetPrefix(c, subnet));
            }
            else
            {
                c.Partial(n, $"Regla sin generar: {place.Name} no tiene una IP declarada. «{line}».");
                return null;
            }
        }
        return result.Contains("*") ? ["*"] : [.. result.Distinct()];
    }

    private static void Nsg(IacContext c, Node n)
    {
        var (rules, bad) = RuleText.Nsg(c.Get(n, "rules"));
        Bad(c, n, bad);
        var names = new RuleNames(c.Ix);
        var items = new List<Obj>();
        foreach (var r in rules)
        {
            if (Addresses(c, n, names, r.Source, r.Text) is not { } from || Addresses(c, n, names, r.Destination, r.Text) is not { } to)
                continue;
            var (src, srcs) = OneOrMany(from);
            var (dst, dsts) = OneOrMany(to);
            var (port, ports) = OneOrMany(Items(r.Ports));
            var direction = r.Inbound ? "Inbound" : "Outbound";
            var access = r.Allow ? "Allow" : "Deny";
            var protocol = r.Protocol == "*" ? "*" : char.ToUpperInvariant(r.Protocol[0]) + r.Protocol[1..].ToLowerInvariant();
            var name = $"{access}-{direction}-{r.Priority.ToString(CultureInfo.InvariantCulture)}";
            items.Add(
                c.Bicep
                    ? O(
                        ("name", name),
                        (
                            "properties",
                            O(
                                ("priority", r.Priority),
                                ("access", access),
                                ("direction", direction),
                                ("protocol", protocol),
                                ("sourcePortRange", "*"),
                                ("sourceAddressPrefix", src),
                                ("sourceAddressPrefixes", srcs),
                                ("destinationAddressPrefix", dst),
                                ("destinationAddressPrefixes", dsts),
                                ("destinationPortRange", port),
                                ("destinationPortRanges", ports)
                            )
                        )
                    )
                    : O(
                        ("name", name),
                        ("priority", r.Priority),
                        ("access", access),
                        ("direction", direction),
                        ("protocol", protocol),
                        ("source_port_range", "*"),
                        ("source_address_prefix", src),
                        ("source_address_prefixes", srcs),
                        ("destination_address_prefix", dst),
                        ("destination_address_prefixes", dsts),
                        ("destination_port_range", port),
                        ("destination_port_ranges", ports)
                    )
            );
        }
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.Network/networkSecurityGroups" + Net,
                c.Name(n),
                O(("location", c.Loc(n)), ("properties", O(("securityRules", items.ToArray()))))
            );
        else
            c.Tf(n, null, "azurerm_network_security_group", c.Base(n).Add("security_rule", Many(items)));
    }

    private static void RouteTable(IacContext c, Node n)
    {
        var (routes, bad) = RuleText.Routes(c.Get(n, "routes"));
        Bad(c, n, bad);
        var bgp = c.Get(n, "bgpPropagation");
        var items = routes.Select(
            (r, i) =>
            {
                var name = $"ruta-{(i + 1).ToString(CultureInfo.InvariantCulture)}";
                var hop = Pick(
                    r.NextHop.ToLowerInvariant(),
                    ("virtualappliance", "VirtualAppliance"),
                    ("internet", "Internet"),
                    ("virtualnetworkgateway", "VirtualNetworkGateway"),
                    ("vnetlocal", "VnetLocal"),
                    ("none", "None")
                );
                return c.Bicep
                    ? O(("name", name), ("properties", O(("addressPrefix", r.Prefix.ToString()), ("nextHopType", hop), ("nextHopIpAddress", r.Ip))))
                    : O(("name", name), ("address_prefix", r.Prefix.ToString()), ("next_hop_type", hop), ("next_hop_in_ip_address", r.Ip));
            }
        );
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.Network/routeTables" + Net,
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("properties", O(("disableBgpRoutePropagation", bgp is null ? null : bgp == "disabled"), ("routes", items.ToArray())))
                )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_route_table",
                c.Base(n).Add("bgp_route_propagation_enabled", bgp is null ? null : bgp == "enabled").Add("route", Many(items))
            );
    }

    private static void Ddos(IacContext c, Node n)
    {
        if (c.Bicep)
            c.Arm(n, null, "Microsoft.Network/ddosProtectionPlans" + Net, c.Name(n), O(("location", c.Loc(n))));
        else
            c.Tf(n, null, "azurerm_network_ddos_protection_plan", c.Base(n));
    }

    private static void NatGateway(IacContext c, Node n)
    {
        var sku = c.Need(n, "sku", "SKU del NAT Gateway y de su IP.", "StandardV2", "Standard");
        if (c.Flag(n, "zoneRedundant") == true && sku is "Standard")
            c.Partial(n, "El SKU Standard es de una sola zona. Para redundancia de zona hace falta StandardV2.");
        var name = c.Name(n, "pip");
        if (c.Bicep)
        {
            var pip = c.Arm(
                n,
                "pip",
                "Microsoft.Network/publicIPAddresses" + Net,
                name,
                O(("location", c.Loc(n)), ("sku", O(("name", sku))), ("properties", O(("publicIPAllocationMethod", "Static"))))
            );
            c.Arm(
                n,
                null,
                "Microsoft.Network/natGateways" + Net,
                c.Name(n),
                O(("location", c.Loc(n)), ("sku", O(("name", sku))), ("properties", O(("publicIpAddresses", A(O(("id", c.Id(pip))))))))
            );
            return;
        }
        var ip = c.Tf(n, "pip", "azurerm_public_ip", c.Base(n, name).Add("allocation_method", "Static").Add("sku", sku));
        c.Tf(n, null, "azurerm_nat_gateway", c.Base(n).Add("sku_name", sku));
        c.Tf(n, "ip", "azurerm_nat_gateway_public_ip_association", O(("nat_gateway_id", c.Id(n)), ("public_ip_address_id", c.Id(ip))));
    }

    private static void PrivateDnsZone(IacContext c, Node n)
    {
        c.Ignore(n, "zoneName");
        var name = c.Need(n, "zoneName", "nombre de la zona DNS.");
        if (c.Bicep)
            c.Arm(n, null, "Microsoft.Network/privateDnsZones@2024-06-01", name, O(("location", "global")));
        else
            c.Tf(n, null, "azurerm_private_dns_zone", O(("name", name), ("resource_group_name", c.GroupName(c.GroupOf(n)))));
    }

    private static object[]? DnsServers(IacContext c, Node n)
    {
        var list = new List<object>();
        foreach (var t in (c.Get(n, "dnsServers") ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (t.Equals("azure", StringComparison.OrdinalIgnoreCase))
                continue;
            else if (Cidr.TryIp(t, out _))
                list.Add(t);
            else if (c.Arch.Nodes.FirstOrDefault(x => x.Name.Equals(t, StringComparison.OrdinalIgnoreCase) || x.Id == t) is { } x && c.Ix.IpOf(x) is { } ip)
                list.Add(Cidr.Ip(ip));
            else
                c.Partial(n, $"Servidores DNS: no se conoce la IP de «{t}».");
        return OptA(list);
    }

    private static void Vnet(IacContext c, Node n)
    {
        object space = OptA(c.Ix.AddressSpace(n).Select(x => (object)x.ToString())) is { } known
            ? known
            : A(c.NodeParam(n, "address_space", "espacio de direcciones, por ejemplo 10.0.0.0/16."));
        c.Get(n, "addressSpace");
        var dns = DnsServers(c, n);
        var encryption = c.Flag(n, "encryption");
        var ddosLink = c.Ix.LinksOf(n, LinkKind.Association).FirstOrDefault(l => Other(c, l, n) is { Service: "ddosProtection" });
        var ddos = ddosLink is null ? null : c.Id(Other(c, ddosLink, n)!);
        if (ddosLink is not null)
            c.Done(ddosLink);
        var subnets = c.Ix.Of("subnet").Where(s => c.Ix.Vnet(s) == n).ToList();
        if (c.Bicep)
        {
            c.Arm(
                n,
                null,
                "Microsoft.Network/virtualNetworks" + Net,
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("addressSpace", O(("addressPrefixes", space))),
                            ("dhcpOptions", Opt(("dnsServers", dns))),
                            ("encryption", encryption is null ? null : O(("enabled", encryption), ("enforcement", "AllowUnencrypted"))),
                            ("enableDdosProtection", ddos is null ? null : true),
                            ("ddosProtectionPlan", ddos is null ? null : O(("id", ddos))),
                            ("subnets", subnets.Select(s => SubnetArm(c, s)).ToArray())
                        )
                    )
                )
            );
            return;
        }
        c.Tf(
            n,
            null,
            "azurerm_virtual_network",
            c.Base(n)
                .Add("address_space", space)
                .Add("dns_servers", dns)
                .Add("encryption", encryption == true ? B(("enforcement", "AllowUnencrypted")) : null)
                .Add("ddos_protection_plan", ddos is null ? null : B(("id", ddos), ("enable", true)))
        );
        foreach (var s in subnets)
            SubnetTf(c, s, n);
    }

    private static object SubnetPrefix(IacContext c, Node s)
    {
        c.Get(s, "prefix");
        return c.Ix.Prefix(s)?.ToString() ?? (object)c.NodeParam(s, "prefix", "prefijo de la subnet, por ejemplo 10.0.1.0/24.");
    }

    private static Expr? Attached(IacContext c, Node subnet, string service)
    {
        var links = c.Ix.LinksOf(subnet, LinkKind.Association).Where(l => Other(c, l, subnet) is { } o && o.Service == service && c.Has(o)).ToList();
        if (links.Count == 0)
            return null;
        c.Done(links[0]);
        return c.Id(Other(c, links[0], subnet)!);
    }

    private static string[] ServiceEndpoints(IacContext c, Node s) =>
        (c.Get(s, "serviceEndpoints") ?? "").Split([',', ';', '\n', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? EndpointPolicies(IacContext c, Node s) =>
        Pick(
            c.Get(s, "privateEndpointPolicies"),
            ("disabled", "Disabled"),
            ("nsg", "NetworkSecurityGroupEnabled"),
            ("routeTable", "RouteTableEnabled"),
            ("enabled", "Enabled")
        );

    /// <summary>La subnet de un Private Link Service tiene que desactivar sus políticas de red.</summary>
    private static bool Publishes(IacContext c, Node s) => c.Ix.Children(s).Any(n => n.Service == "privateLinkService");

    private static Obj SubnetArm(IacContext c, Node s)
    {
        static Obj? Ref(Expr? id) => id is null ? null : O(("id", id));
        var endpoints = ServiceEndpoints(c, s);
        var outbound = c.Get(s, "defaultOutboundAccess");
        return O(
            ("name", c.Name(s)),
            (
                "properties",
                O(
                    ("addressPrefix", SubnetPrefix(c, s)),
                    ("networkSecurityGroup", Ref(Attached(c, s, "nsg"))),
                    ("routeTable", Ref(Attached(c, s, "routeTable"))),
                    ("natGateway", Ref(Attached(c, s, "natGateway"))),
                    ("delegations", c.Get(s, "delegation") is { } d ? A(O(("name", "delegacion"), ("properties", O(("serviceName", d))))) : null),
                    ("serviceEndpoints", OptA(endpoints.Select(e => O(("service", e))))),
                    ("privateEndpointNetworkPolicies", EndpointPolicies(c, s)),
                    ("privateLinkServiceNetworkPolicies", Publishes(c, s) ? "Disabled" : null),
                    ("defaultOutboundAccess", outbound is null ? null : outbound == "enabled")
                )
            )
        );
    }

    private static void SubnetTf(IacContext c, Node s, Node vnet)
    {
        var outbound = c.Get(s, "defaultOutboundAccess");
        c.Tf(
            s,
            null,
            "azurerm_subnet",
            O(
                ("name", c.Name(s)),
                ("resource_group_name", c.GroupName(c.GroupOf(vnet))),
                ("virtual_network_name", c.P(c.Sym(vnet), "name", "name")),
                ("address_prefixes", A(SubnetPrefix(c, s))),
                ("private_endpoint_network_policies", EndpointPolicies(c, s)),
                ("private_link_service_network_policies_enabled", Publishes(c, s) ? false : null),
                ("default_outbound_access_enabled", outbound is null ? null : outbound == "enabled"),
                ("delegation", c.Get(s, "delegation") is { } d ? B(("name", "delegacion"), ("service_delegation", B(("name", d)))) : null),
                ("service_endpoint", Many(ServiceEndpoints(c, s).Select(e => O(("service", e)))))
            )
        );
        foreach (var (service, type, key) in SubnetLinks)
            if (Attached(c, s, service) is { } id)
                c.Tf(s, service.ToLowerInvariant(), type, O(("subnet_id", c.Id(s)), (key, id)));
    }

    private static readonly (string Service, string Type, string Key)[] SubnetLinks =
    [
        ("nsg", "azurerm_subnet_network_security_group_association", "network_security_group_id"),
        ("routeTable", "azurerm_subnet_route_table_association", "route_table_id"),
        ("natGateway", "azurerm_subnet_nat_gateway_association", "nat_gateway_id"),
    ];

    private static void AzureFirewall(IacContext c, Node n)
    {
        var hub = HubOf(c, n);
        var subnet = hub is null ? SubnetOf(c, n) : null;
        if (hub is null && subnet is null)
            return;
        var sku = c.Need(n, "sku", "SKU del firewall.", "Basic", "Standard", "Premium");
        var zones = c.Zones(n);
        if (hub is null && c.Flag(n, "publicIp") != true)
            c.Partial(n, "Se crea con una IP pública: Azure Firewall la necesita aunque no publique nada.");
        c.Ignore(n, "publicIp");
        var threat = Pick(c.Get(n, "threatIntel"), ("deny", "Deny"), ("alert", "Alert"), ("off", "Off"));
        var idps = Pick(c.Get(n, "idps"), ("deny", "Deny"), ("alert", "Alert"), ("off", "Off"));
        if (idps is not null && sku is string and not "Premium")
        {
            c.Partial(n, "IDPS solo existe en el SKU Premium.");
            idps = null;
        }
        var proxy = c.Flag(n, "dnsProxy");
        var pip = hub is null ? Pip(c, n, "pip", zones) : null;

        // El SKU Basic separa el tráfico de gestión.
        Node? management = null;
        string? managementIp = null;
        if (sku is "Basic" && hub is null)
        {
            management = c.Ix.Of("subnet").FirstOrDefault(s => s.Name == "AzureFirewallManagementSubnet" && c.Ix.Vnet(s) == c.Ix.Vnet(n));
            if (management is null)
                c.Partial(n, "El SKU Basic exige una subnet «AzureFirewallManagementSubnet» en la misma VNet, y el diagrama no la tiene.");
            else
                managementIp = Pip(c, n, "pip_gestion", zones);
        }

        var collections = FirewallRules(c, n);
        if (c.Bicep)
        {
            var policy = c.Arm(
                n,
                "politica",
                "Microsoft.Network/firewallPolicies" + Net,
                c.Name(n, "afwp"),
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("sku", O(("tier", sku))),
                            ("threatIntelMode", threat),
                            ("dnsSettings", proxy is null ? null : O(("enableProxy", proxy))),
                            ("intrusionDetection", idps is null ? null : O(("mode", idps)))
                        )
                    )
                )
            );
            var rules =
                collections.Count == 0
                    ? null
                    : c.Arm(
                        n,
                        "reglas",
                        "Microsoft.Network/firewallPolicies/ruleCollectionGroups" + Net,
                        "reglas",
                        O(("properties", O(("priority", 200), ("ruleCollections", collections.ToArray())))),
                        parent: policy
                    );
            c.Arm(
                n,
                null,
                "Microsoft.Network/azureFirewalls" + Net,
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("zones", zones),
                    (
                        "properties",
                        O(
                            ("sku", O(("name", hub is null ? "AZFW_VNet" : "AZFW_Hub"), ("tier", sku))),
                            ("firewallPolicy", O(("id", c.Id(policy)))),
                            (
                                "ipConfigurations",
                                subnet is null
                                    ? null
                                    : A(
                                        O(
                                            ("name", "principal"),
                                            ("properties", O(("subnet", O(("id", c.Id(subnet)))), ("publicIPAddress", O(("id", c.Id(pip!))))))
                                        )
                                    )
                            ),
                            ("virtualHub", hub is null ? null : O(("id", c.Id(hub)))),
                            ("hubIPAddresses", hub is null ? null : O(("publicIPs", O(("count", 1))))),
                            (
                                "managementIpConfiguration",
                                management is null
                                    ? null
                                    : O(
                                        ("name", "gestion"),
                                        ("properties", O(("subnet", O(("id", c.Id(management)))), ("publicIPAddress", O(("id", c.Id(managementIp!))))))
                                    )
                            )
                        )
                    )
                ),
                // Mientras se actualiza la política, el firewall no admite cambios.
                after: rules is null ? null : [rules]
            );
            if (hub is not null)
                RoutingIntent(c, hub, n);
            return;
        }
        var tfPolicy = c.Tf(
            n,
            "politica",
            "azurerm_firewall_policy",
            c.Base(n, c.Name(n, "afwp"))
                .Add("sku", sku)
                .Add("threat_intelligence_mode", threat)
                .Add("dns", proxy is null ? null : B(("proxy_enabled", proxy)))
                .Add("intrusion_detection", idps is null ? null : B(("mode", idps)))
        );
        if (collections.Count > 0)
            c.Tf(
                n,
                "reglas",
                "azurerm_firewall_policy_rule_collection_group",
                O(
                    ("name", "reglas"),
                    ("firewall_policy_id", c.Id(tfPolicy)),
                    ("priority", 200),
                    ("network_rule_collection", Many(collections.Where(x => (string)x[0].Key == "red").Select(x => (Obj)x[0].Value!))),
                    ("application_rule_collection", Many(collections.Where(x => (string)x[0].Key == "aplicacion").Select(x => (Obj)x[0].Value!)))
                )
            );
        c.Tf(
            n,
            null,
            "azurerm_firewall",
            c.Base(n)
                .Add("sku_name", hub is null ? "AZFW_VNet" : "AZFW_Hub")
                .Add("sku_tier", sku)
                .Add("firewall_policy_id", c.Id(tfPolicy))
                .Add("zones", zones)
                .Add("ip_configuration", subnet is null ? null : B(("name", "principal"), ("subnet_id", c.Id(subnet)), ("public_ip_address_id", c.Id(pip!))))
                .Add("virtual_hub", hub is null ? null : B(("virtual_hub_id", c.Id(hub)), ("public_ip_count", 1)))
                .Add(
                    "management_ip_configuration",
                    management is null ? null : B(("name", "gestion"), ("subnet_id", c.Id(management)), ("public_ip_address_id", c.Id(managementIp!)))
                )
        );
        if (hub is not null)
            RoutingIntent(c, hub, n);
    }

    /// <summary>Las reglas seguidas con la misma acción van en una colección. Azure evalúa siempre las de red antes que las de aplicación, igual que el simulador.</summary>
    private static List<Obj> FirewallRules(IacContext c, Node n)
    {
        var (rules, bad) = RuleText.Firewall(c.Get(n, "rules"));
        Bad(c, n, bad);
        var names = new RuleNames(c.Ix);
        var result = new List<Obj>();
        var priority = 100;
        foreach (var application in new[] { false, true })
        {
            var group = new List<(bool Allow, List<Obj> Items)>();
            foreach (var r in rules.Where(r => r.IsApplication == application))
            {
                var name = $"regla-{(rules.IndexOf(r) + 1).ToString(CultureInfo.InvariantCulture)}";
                // Lo que sale por su nombre no pasa por aquí como dirección: una regla de aplicación solo admite FQDN.
                if (Addresses(c, n, names, r.Source, r.Text) is not { } from || Addresses(c, n, names, r.Destination, r.Text, true) is not { } to)
                    continue;
                if ((application ? ApplicationRule(c, r, name, from, to) : NetworkRule(c, r, name, from, to)) is not { } rule)
                {
                    c.Partial(n, $"Regla sin equivalente en Azure Firewall: «{r.Text}». Las de aplicación necesitan un FQDN de destino y puertos concretos.");
                    continue;
                }
                if (group.Count == 0 || group[^1].Allow != r.Allow)
                    group.Add((r.Allow, []));
                group[^1].Items.Add(rule);
            }
            foreach (var (allow, items) in group)
            {
                var kind = application ? "aplicacion" : "red";
                var name = $"{kind}-{priority.ToString(CultureInfo.InvariantCulture)}";
                var action = allow ? "Allow" : "Deny";
                result.Add(
                    c.Bicep
                        ? O(
                            ("ruleCollectionType", "FirewallPolicyFilterRuleCollection"),
                            ("name", name),
                            ("priority", priority),
                            ("action", O(("type", action))),
                            ("rules", items.ToArray())
                        )
                        : O((kind, O(("name", name), ("priority", priority), ("action", action), ("rule", Many(items)))))
                );
                priority += 100;
            }
        }
        return result;
    }

    private static object[] Items(string text) => [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries)];

    private static Obj NetworkRule(IacContext c, FwRule r, string name, object[] sources, object[] destinations)
    {
        var protocol = Pick(r.Protocol.ToLowerInvariant(), ("tcp", "TCP"), ("udp", "UDP")) ?? "Any";
        // Un nombre con puntos que no es una IP es un FQDN; sin puntos, una etiqueta de servicio.
        var fqdn = destinations.All(d => d is string t && !Cidr.TryParse(t, out _) && t.Contains('.') && !t.Contains('*'));
        return c.Bicep
            ? O(
                ("ruleType", "NetworkRule"),
                ("name", name),
                ("ipProtocols", A(protocol)),
                ("sourceAddresses", sources),
                ("destinationAddresses", fqdn ? null : destinations),
                ("destinationFqdns", fqdn ? destinations : null),
                ("destinationPorts", Items(r.Ports))
            )
            : O(
                ("name", name),
                ("protocols", A(protocol)),
                ("source_addresses", sources),
                ("destination_addresses", fqdn ? null : destinations),
                ("destination_fqdns", fqdn ? destinations : null),
                ("destination_ports", Items(r.Ports))
            );
    }

    private static Obj? ApplicationRule(IacContext c, FwRule r, string name, object[] sources, object[] destinations)
    {
        var ports = r.Ports.Split(',').Select(p => int.TryParse(p, out var i) ? i : 0).ToList();
        if (ports.Contains(0) || destinations.Any(d => d is not string t || Cidr.TryParse(t, out _)))
            return null;
        var type = Pick(r.Protocol.ToLowerInvariant(), ("http", "Http"), ("https", "Https"), ("mssql", "Mssql"));
        return c.Bicep
            ? O(
                ("ruleType", "ApplicationRule"),
                ("name", name),
                ("protocols", ports.Select(p => O(("protocolType", type), ("port", p))).ToArray()),
                ("sourceAddresses", sources),
                ("targetFqdns", destinations)
            )
            : O(
                ("name", name),
                ("source_addresses", sources),
                ("destination_fqdns", destinations),
                ("protocols", Many(ports.Select(p => O(("type", type), ("port", p)))))
            );
    }

    private static void Bastion(IacContext c, Node n)
    {
        if (SubnetOf(c, n) is not { } subnet)
            return;
        var sku = c.Need(n, "sku", "SKU de Bastion.", "Basic", "Standard", "Premium");
        var zones = c.Zones(n);
        if (c.Flag(n, "publicIp") == false)
            c.Partial(n, "Se crea con una IP pública. Bastion solo puede prescindir de ella en el SKU Premium con despliegue privado.");
        c.Ignore(n, "publicIp");
        var pip = Pip(c, n, "pip", zones);
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.Network/bastionHosts" + Net,
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("sku", O(("name", sku))),
                    ("zones", zones),
                    (
                        "properties",
                        O(
                            (
                                "ipConfigurations",
                                A(O(("name", "principal"), ("properties", O(("subnet", O(("id", c.Id(subnet)))), ("publicIPAddress", O(("id", c.Id(pip))))))))
                            )
                        )
                    )
                )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_bastion_host",
                c.Base(n)
                    .Add("sku", sku)
                    .Add("zones", zones)
                    .Add("ip_configuration", B(("name", "principal"), ("subnet_id", c.Id(subnet)), ("public_ip_address_id", c.Id(pip))))
            );
    }

    private static void Gateway(IacContext c, Node n)
    {
        if (HubOf(c, n) is { } hub)
        {
            HubGateway(c, n, hub);
            return;
        }
        if (SubnetOf(c, n) is not { } subnet)
            return;
        var vpn = n.Service == "vpnGateway";
        var sku = c.Need(n, "sku", vpn ? "SKU, por ejemplo VpnGw2AZ." : "SKU, por ejemplo ErGw1AZ.");
        var zones = c.Zones(n);
        if (zones is not null && sku is string s && !s.EndsWith("AZ", StringComparison.OrdinalIgnoreCase))
            c.Partial(n, $"La redundancia de zona necesita un SKU terminado en AZ, y se ha declarado «{s}».");
        var both = vpn ? c.Flag(n, "activeActive") : null;
        var pips = new List<string> { Pip(c, n, "pip", zones) };
        if (both == true)
            pips.Add(Pip(c, n, "pip_2", zones));
        var type = vpn ? "Vpn" : "ExpressRoute";
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.Network/virtualNetworkGateways" + Net,
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("gatewayType", type),
                            ("vpnType", vpn ? "RouteBased" : null),
                            ("sku", O(("name", sku), ("tier", sku))),
                            ("activeActive", both),
                            (
                                "ipConfigurations",
                                pips.Select(
                                        (p, i) =>
                                            O(
                                                ("name", $"ip-{(i + 1).ToString(CultureInfo.InvariantCulture)}"),
                                                ("properties", O(("subnet", O(("id", c.Id(subnet)))), ("publicIPAddress", O(("id", c.Id(p))))))
                                            )
                                    )
                                    .ToArray()
                            )
                        )
                    )
                )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_virtual_network_gateway",
                c.Base(n)
                    .Add("type", type)
                    .Add("vpn_type", vpn ? "RouteBased" : null)
                    .Add("sku", sku)
                    .Add("active_active", both)
                    .Add(
                        "ip_configuration",
                        Many(
                            pips.Select(
                                (p, i) =>
                                    O(
                                        ("name", $"ip-{(i + 1).ToString(CultureInfo.InvariantCulture)}"),
                                        ("subnet_id", c.Id(subnet)),
                                        ("public_ip_address_id", c.Id(p))
                                    )
                            )
                        )
                    )
            );
    }

    private static void DnsResolver(IacContext c, Node n)
    {
        if (SubnetOf(c, n) is not { } subnet)
            return;
        var ip = c.Get(n, "ip");
        var vnet = c.Id(c.Ix.Vnet(n)!);
        if (c.Bicep)
        {
            c.Arm(
                n,
                null,
                "Microsoft.Network/dnsResolvers@2022-07-01",
                c.Name(n),
                O(("location", c.Loc(n)), ("properties", O(("virtualNetwork", O(("id", vnet))))))
            );
            c.Arm(
                n,
                "entrada",
                "Microsoft.Network/dnsResolvers/inboundEndpoints@2022-07-01",
                "entrada",
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            (
                                "ipConfigurations",
                                A(
                                    O(
                                        ("subnet", O(("id", c.Id(subnet)))),
                                        ("privateIpAllocationMethod", ip is null ? "Dynamic" : "Static"),
                                        ("privateIpAddress", ip)
                                    )
                                )
                            )
                        )
                    )
                ),
                parent: c.Sym(n)
            );
            return;
        }
        c.Tf(n, null, "azurerm_private_dns_resolver", c.Base(n).Add("virtual_network_id", vnet));
        c.Tf(
            n,
            "entrada",
            "azurerm_private_dns_resolver_inbound_endpoint",
            O(
                ("name", "entrada"),
                ("private_dns_resolver_id", c.Id(n)),
                ("location", c.Loc(n)),
                (
                    "ip_configurations",
                    B(("subnet_id", c.Id(subnet)), ("private_ip_allocation_method", ip is null ? "Dynamic" : "Static"), ("private_ip_address", ip))
                )
            )
        );
    }

    private static void LoadBalancer(IacContext c, Node n)
    {
        if (SubnetOf(c, n) is not { } subnet)
            return;
        var sku = c.Need(n, "sku", "SKU del balanceador.", "Standard", "Basic");
        var zones = c.Zones(n);
        var isPublic = c.Flag(n, "publicIp") == true;
        var ip = isPublic ? null : c.Get(n, "ip");
        var pip = isPublic ? Pip(c, n, "pip", zones, sku as string ?? "Standard") : null;
        var ports = Targets(c, n)
            .Where(t => t.To.Service is "vm" or "vmss" && int.TryParse(t.Link.Get("port"), out _))
            .Select(t => (Protocol: t.Link.Get("protocol") == "Udp" ? "Udp" : "Tcp", Port: t.Port!.Value))
            .Distinct()
            .ToList();
        if (ports.Count == 0)
            c.Partial(n, "Sin reglas de balanceo: no hay conexiones de tráfico con puerto hacia máquinas.");
        static string Name(string kind, (string Protocol, int Port) p) =>
            $"{kind}-{p.Protocol.ToLowerInvariant()}-{p.Port.ToString(CultureInfo.InvariantCulture)}";
        if (c.Bicep)
        {
            Expr Part(string kind, string name) => c.Call("resourceId", $"Microsoft.Network/loadBalancers/{kind}", c.Name(n), name);
            c.Arm(
                n,
                null,
                "Microsoft.Network/loadBalancers" + Net,
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("sku", O(("name", sku))),
                    (
                        "properties",
                        O(
                            (
                                "frontendIPConfigurations",
                                A(
                                    O(
                                        ("name", "frontal"),
                                        ("zones", isPublic ? null : zones),
                                        (
                                            "properties",
                                            pip is not null
                                                ? O(("publicIPAddress", O(("id", c.Id(pip)))))
                                                : O(
                                                    ("subnet", O(("id", c.Id(subnet)))),
                                                    ("privateIPAllocationMethod", ip is null ? "Dynamic" : "Static"),
                                                    ("privateIPAddress", ip)
                                                )
                                        )
                                    )
                                )
                            ),
                            ("backendAddressPools", A(O(("name", "backend")))),
                            // Una sonda UDP no existe: se comprueba el mismo puerto por TCP.
                            ("probes", OptA(ports.Select(p => O(("name", Name("sonda", p)), ("properties", O(("protocol", "Tcp"), ("port", p.Port))))))),
                            (
                                "loadBalancingRules",
                                OptA(
                                    ports.Select(p =>
                                        O(
                                            ("name", Name("regla", p)),
                                            (
                                                "properties",
                                                O(
                                                    ("protocol", p.Protocol),
                                                    ("frontendPort", p.Port),
                                                    ("backendPort", p.Port),
                                                    ("disableOutboundSnat", isPublic ? true : null),
                                                    ("frontendIPConfiguration", O(("id", Part("frontendIPConfigurations", "frontal")))),
                                                    ("backendAddressPools", A(O(("id", Part("backendAddressPools", "backend"))))),
                                                    ("probe", O(("id", Part("probes", Name("sonda", p)))))
                                                )
                                            )
                                        )
                                    )
                                )
                            )
                        )
                    )
                )
            );
            return;
        }
        c.Tf(
            n,
            null,
            "azurerm_lb",
            c.Base(n)
                .Add("sku", sku)
                .Add(
                    "frontend_ip_configuration",
                    pip is not null
                        ? B(("name", "frontal"), ("public_ip_address_id", c.Id(pip)))
                        : B(
                            ("name", "frontal"),
                            ("subnet_id", c.Id(subnet)),
                            ("private_ip_address_allocation", ip is null ? "Dynamic" : "Static"),
                            ("private_ip_address", ip),
                            ("zones", zones)
                        )
                )
        );
        var pool = c.Tf(n, "backend", "azurerm_lb_backend_address_pool", O(("name", "backend"), ("loadbalancer_id", c.Id(n))));
        foreach (var p in ports)
        {
            var probe = c.Tf(
                n,
                Name("sonda", p).Replace('-', '_'),
                "azurerm_lb_probe",
                O(("name", Name("sonda", p)), ("loadbalancer_id", c.Id(n)), ("protocol", "Tcp"), ("port", p.Port))
            );
            c.Tf(
                n,
                Name("regla", p).Replace('-', '_'),
                "azurerm_lb_rule",
                O(
                    ("name", Name("regla", p)),
                    ("loadbalancer_id", c.Id(n)),
                    ("protocol", p.Protocol),
                    ("frontend_port", p.Port),
                    ("backend_port", p.Port),
                    ("frontend_ip_configuration_name", "frontal"),
                    ("backend_address_pool_ids", A(c.Id(pool))),
                    ("probe_id", c.Id(probe))
                )
            );
        }
    }

    /// <summary>Pools de los balanceadores que envían tráfico a estas máquinas.</summary>
    private static object[]? Pools(IacContext c, Node n, string balancer)
    {
        var from = c
            .Ix.LinksOf(n, LinkKind.Traffic)
            .Where(l => l.To == n.Id)
            .Select(l => c.Ix.Node(l.From)!)
            .Where(b => b.Service == balancer && c.Has(b))
            .Distinct();
        return OptA(
            from.Select(b =>
            {
                var id =
                    c.Bicep ? c.Cat(c.Id(b), "/backendAddressPools/backend")
                    : balancer == "loadBalancer" ? c.Id(c.Sym(b, "backend"))
                    : c.P(c.Sym(b), "", "backend_address_pool") is var pool ? pool with { Code = $"one({pool.Code}).id" }
                    : throw new InvalidOperationException();
                return c.Bicep ? (object)O(("id", id)) : id;
            })
        );
    }

    private static void ApplicationGateway(IacContext c, Node n)
    {
        if (SubnetOf(c, n) is not { } subnet)
            return;
        var sku = c.Need(n, "sku", "SKU del Application Gateway.", "WAF_v2", "Standard_v2");
        var zones = c.Zones(n);
        var min = c.NeedInt(n, "instances", "instancias mínimas.");
        var isPublic = c.Flag(n, "publicIp");
        var ip = c.Get(n, "ip");
        // La v2 siempre lleva IP pública, salvo con el despliegue solo privado, que hay que activar en la suscripción.
        var pip = isPublic == false ? null : Pip(c, n, "pip", zones);
        if (pip is null && ip is null)
            c.Partial(n, "Sin IP pública, Azure exige fijar la IP privada del frontal. Declárala en el diagrama.");
        if (pip is null)
            c.Partial(n, "El despliegue solo privado exige activar antes la característica EnableApplicationGatewayNetworkIsolation en la suscripción.");
        object frontIp = pip is null ? ip ?? (object)c.NodeParam(n, "ip", "IP privada libre de la subnet para el frontal.") : "";
        var tls = c.Get(n, "minTls");
        var tlsPolicy = Pick(tls, ("1.2", "AppGwSslPolicy20220101"), ("1.3", "AppGwSslPolicy20220101S"));
        if (tls is not null && tlsPolicy is null)
            c.Partial(n, $"TLS {tls}: no hay una política predefinida admitida para esa versión.");
        if (tls == "1.3")
            c.Partial(n, "La política predefinida estricta admite TLS 1.3 y también TLS 1.2.");
        var certificate = c.NodeParam(n, "certificate_url", "URL del secreto de Key Vault con el certificado del frontal HTTPS.");
        var identity = IdentityOf(c, n);
        if (c.Get(n, "identity") == "system" || identity is null)
        {
            c.Partial(n, "Para leer el certificado de Key Vault necesita una identidad de usuario. Conéctale una o indica la suya como parámetro.");
            var id = c.NodeParam(n, "identity_id", "identificador de una managed identity de usuario con acceso al certificado.");
            identity = c.Bicep
                ? O(("type", "UserAssigned"), ("userAssignedIdentities", new Obj { (c.Cat(id), new Obj()) }))
                : B(("type", "UserAssigned"), ("identity_ids", A(id)));
        }
        var targets = Targets(c, n).ToList();
        var hosts = targets.Where(t => t.To.Service != "vmss").Select(t => (t, Host: HostOf(c, t.To))).ToList();
        foreach (var (t, _) in hosts.Where(h => h.Host is null))
            c.Partial(n, $"No se puede añadir «{t.To.Name}» como destino.");
        var known = hosts.Where(h => h.Host is not null).ToList();
        var fqdns = known.Where(h => h.t.To.Service is not ("vm" or "loadBalancer")).Select(h => h.Host!).ToList();
        var ips = known.Where(h => h.t.To.Service is "vm" or "loadBalancer").Select(h => h.Host!).ToList();
        var port = targets.Select(t => t.Port).FirstOrDefault(p => p is not null) ?? 443;
        if (targets.Select(t => t.Port).Distinct().Count() > 1)
            c.Partial(n, $"Los destinos usan puertos distintos y todos comparten un pool: se usa el {port.ToString(CultureInfo.InvariantCulture)}.");
        var protocol = port == 80 ? "Http" : "Https";
        var mode = Pick(c.Get(n, "wafMode"), ("prevention", "Prevention"), ("detection", "Detection"));
        if (mode is not null && sku is "Standard_v2")
        {
            c.Partial(n, "El modo WAF necesita el SKU WAF_v2.");
            mode = null;
        }
        string? waf = null;
        if (mode is not null)
            waf = c.Bicep
                ? c.Arm(
                    n,
                    "waf",
                    "Microsoft.Network/ApplicationGatewayWebApplicationFirewallPolicies" + Net,
                    c.Name(n, "waf"),
                    O(
                        ("location", c.Loc(n)),
                        (
                            "properties",
                            O(
                                ("policySettings", O(("state", "Enabled"), ("mode", mode))),
                                ("managedRules", O(("managedRuleSets", A(O(("ruleSetType", "Microsoft_DefaultRuleSet"), ("ruleSetVersion", "2.1"))))))
                            )
                        )
                    )
                )
                : c.Tf(
                    n,
                    "waf",
                    "azurerm_web_application_firewall_policy",
                    c.Base(n, c.Name(n, "waf"))
                        .Add("policy_settings", B(("enabled", true), ("mode", mode)))
                        .Add("managed_rules", B(("managed_rule_set", B(("type", "Microsoft_DefaultRuleSet"), ("version", "2.1")))))
                );
        if (c.Bicep)
        {
            Obj Part(string kind, string name) => O(("id", c.Call("resourceId", $"Microsoft.Network/applicationGateways/{kind}", c.Name(n), name)));
            c.Arm(
                n,
                null,
                "Microsoft.Network/applicationGateways" + Net,
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("zones", zones),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            ("sku", O(("name", sku), ("tier", sku))),
                            ("autoscaleConfiguration", O(("minCapacity", min))),
                            ("firewallPolicy", waf is null ? null : O(("id", c.Id(waf)))),
                            ("sslPolicy", tlsPolicy is null ? null : O(("policyType", "Predefined"), ("policyName", tlsPolicy))),
                            ("gatewayIPConfigurations", A(O(("name", "gateway"), ("properties", O(("subnet", O(("id", c.Id(subnet))))))))),
                            (
                                "frontendIPConfigurations",
                                A(
                                    O(
                                        ("name", "frontal"),
                                        (
                                            "properties",
                                            pip is not null
                                                ? O(("publicIPAddress", O(("id", c.Id(pip)))))
                                                : O(("subnet", O(("id", c.Id(subnet)))), ("privateIPAllocationMethod", "Static"), ("privateIPAddress", frontIp))
                                        )
                                    )
                                )
                            ),
                            ("frontendPorts", A(O(("name", "https"), ("properties", O(("port", 443)))))),
                            ("sslCertificates", A(O(("name", "frontal"), ("properties", O(("keyVaultSecretId", certificate)))))),
                            (
                                "backendAddressPools",
                                A(
                                    O(
                                        ("name", "backend"),
                                        (
                                            "properties",
                                            O(("backendAddresses", OptA(fqdns.Select(f => O(("fqdn", f))).Concat(ips.Select(i => O(("ipAddress", i)))))))
                                        )
                                    )
                                )
                            ),
                            (
                                "backendHttpSettingsCollection",
                                A(
                                    O(
                                        ("name", "backend"),
                                        (
                                            "properties",
                                            O(("port", port), ("protocol", protocol), ("pickHostNameFromBackendAddress", fqdns.Count > 0 ? true : null))
                                        )
                                    )
                                )
                            ),
                            (
                                "httpListeners",
                                A(
                                    O(
                                        ("name", "https"),
                                        (
                                            "properties",
                                            O(
                                                ("protocol", "Https"),
                                                ("frontendIPConfiguration", Part("frontendIPConfigurations", "frontal")),
                                                ("frontendPort", Part("frontendPorts", "https")),
                                                ("sslCertificate", Part("sslCertificates", "frontal"))
                                            )
                                        )
                                    )
                                )
                            ),
                            (
                                "requestRoutingRules",
                                A(
                                    O(
                                        ("name", "principal"),
                                        (
                                            "properties",
                                            O(
                                                ("ruleType", "Basic"),
                                                ("priority", 100),
                                                ("httpListener", Part("httpListeners", "https")),
                                                ("backendAddressPool", Part("backendAddressPools", "backend")),
                                                ("backendHttpSettings", Part("backendHttpSettingsCollection", "backend"))
                                            )
                                        )
                                    )
                                )
                            )
                        )
                    )
                )
            );
            return;
        }
        c.Tf(
            n,
            null,
            "azurerm_application_gateway",
            c.Base(n)
                .Add("zones", zones)
                .Add("firewall_policy_id", waf is null ? null : c.Id(waf))
                .Add("sku", B(("name", sku), ("tier", sku)))
                .Add("autoscale_configuration", B(("min_capacity", min)))
                .Add("identity", identity)
                .Add("ssl_policy", tlsPolicy is null ? null : B(("policy_type", "Predefined"), ("policy_name", tlsPolicy)))
                .Add("gateway_ip_configuration", B(("name", "gateway"), ("subnet_id", c.Id(subnet))))
                .Add(
                    "frontend_ip_configuration",
                    pip is not null
                        ? B(("name", "frontal"), ("public_ip_address_id", c.Id(pip)))
                        : B(("name", "frontal"), ("subnet_id", c.Id(subnet)), ("private_ip_address_allocation", "Static"), ("private_ip_address", frontIp))
                )
                .Add("frontend_port", B(("name", "https"), ("port", 443)))
                .Add("ssl_certificate", B(("name", "frontal"), ("key_vault_secret_id", certificate)))
                .Add("backend_address_pool", B(("name", "backend"), ("fqdns", OptA(fqdns)), ("ip_addresses", OptA(ips))))
                .Add(
                    "backend_http_settings",
                    B(
                        ("name", "backend"),
                        ("port", port),
                        ("protocol", protocol),
                        ("cookie_based_affinity", "Disabled"),
                        ("pick_host_name_from_backend_address", fqdns.Count > 0 ? true : null)
                    )
                )
                .Add(
                    "http_listener",
                    B(
                        ("name", "https"),
                        ("frontend_ip_configuration_name", "frontal"),
                        ("frontend_port_name", "https"),
                        ("protocol", "Https"),
                        ("ssl_certificate_name", "frontal")
                    )
                )
                .Add(
                    "request_routing_rule",
                    B(
                        ("name", "principal"),
                        ("rule_type", "Basic"),
                        ("priority", 100),
                        ("http_listener_name", "https"),
                        ("backend_address_pool_name", "backend"),
                        ("backend_http_settings_name", "backend")
                    )
                )
        );
    }

    /// <summary>Destinos que Front Door alcanza por Private Link, con su subrecurso.</summary>
    private static string? OriginGroupId(Node n) =>
        n.Service switch
        {
            "appService" or "functionApp" or "logicApp" => "sites",
            "storage" => "blob",
            "containerApps" or "containerApp" => "managedEnvironments",
            "apim" or "aiGateway" => "Gateway",
            _ => null,
        };

    private static void FrontDoor(IacContext c, Node n)
    {
        const string cdn = "@2025-04-15";
        var sku = c.Need(n, "sku", "SKU de Front Door.", "Premium", "Standard");
        // El diagrama dice «Premium»; Azure, «Premium_AzureFrontDoor».
        object full = sku is string s ? $"{s}_AzureFrontDoor" : c.Cat(sku, "_AzureFrontDoor");
        var isPrivate = c.Flag(n, "privateOrigin") == true;
        if (isPrivate && sku is "Standard")
        {
            c.Partial(n, "Los orígenes con Private Link necesitan el SKU Premium: se conectan por Internet.");
            isPrivate = false;
        }
        if (c.Get(n, "minTls") is not null)
            c.Partial(n, "El TLS mínimo se configura en cada dominio propio, y el diagrama no tiene ninguno. El dominio azurefd.net ya exige TLS 1.2.");
        var origins = new List<(Node To, object Host, int? Port)>();
        foreach (var t in Targets(c, n))
            if (HostOf(c, t.To) is { } h && t.To.Service is not ("vm" or "loadBalancer"))
                origins.Add((t.To, h, t.Port));
            else
                c.Partial(n, $"No se puede añadir «{t.To.Name}» como origen.");
        if (isPrivate && origins.Any(o => o.To.Service == "staticWebApp"))
            c.Partial(n, "Front Door no admite Private Link hacia Static Web Apps: ese origen se conecta por Internet.");
        if (isPrivate && origins.Any(o => OriginGroupId(o.To) is not null))
            c.Partial(n, "Después de desplegar, aprueba en cada origen la conexión privada que pide Front Door. Hasta entonces no recibe tráfico.");
        var mode = Pick(c.Get(n, "wafMode"), ("prevention", "Prevention"), ("detection", "Detection"));
        var wafName = "waf" + string.Concat(n.Name.Where(char.IsAsciiLetterOrDigit));
        if (origins.Count == 0)
            c.Partial(n, "Sin orígenes: no hay conexiones de tráfico hacia servicios que se generen, así que no se crea la ruta.");
        // Las reglas administradas solo existen en Premium.
        var managed = sku is not "Standard";
        if (mode is not null && !managed)
            c.Partial(n, "El SKU Standard no incluye las reglas de WAF administradas por Microsoft: la política se crea vacía.");

        if (c.Bicep)
        {
            c.Arm(n, null, "Microsoft.Cdn/profiles" + cdn, c.Name(n), O(("location", "global"), ("sku", O(("name", full)))));
            var endpoint = c.Arm(
                n,
                "punto",
                "Microsoft.Cdn/profiles/afdEndpoints" + cdn,
                c.Name(n),
                O(("location", "global"), ("properties", O(("enabledState", "Enabled")))),
                parent: c.Sym(n)
            );
            if (origins.Count > 0)
            {
                var group = c.Arm(
                    n,
                    "origenes",
                    "Microsoft.Cdn/profiles/originGroups" + cdn,
                    "origenes",
                    O(
                        (
                            "properties",
                            O(("loadBalancingSettings", O(("sampleSize", 4), ("successfulSamplesRequired", 3), ("additionalLatencyInMilliseconds", 50))))
                        )
                    ),
                    parent: c.Sym(n)
                );
                var made = new List<string>();
                foreach (var (to, host, port) in origins)
                    made.Add(
                        c.Arm(
                            n,
                            "origen_" + c.Sym(to),
                            "Microsoft.Cdn/profiles/originGroups/origins" + cdn,
                            c.Name(to) is string x ? x : c.Sym(to).Replace('_', '-'),
                            O(
                                (
                                    "properties",
                                    O(
                                        ("hostName", host),
                                        ("originHostHeader", host),
                                        ("httpsPort", port is null or 80 ? 443 : port),
                                        ("enforceCertificateNameCheck", true),
                                        (
                                            "sharedPrivateLinkResource",
                                            isPrivate && OriginGroupId(to) is { } gid
                                                ? O(
                                                    ("privateLink", O(("id", c.Id(PrivateTarget(c, to))))),
                                                    ("groupId", gid),
                                                    ("privateLinkLocation", c.Loc(to)),
                                                    ("requestMessage", "Front Door")
                                                )
                                                : null
                                        )
                                    )
                                )
                            ),
                            parent: group
                        )
                    );
                c.Arm(
                    n,
                    "ruta",
                    "Microsoft.Cdn/profiles/afdEndpoints/routes" + cdn,
                    "principal",
                    O(
                        (
                            "properties",
                            O(
                                ("originGroup", O(("id", c.Id(group)))),
                                ("supportedProtocols", A("Http", "Https")),
                                ("patternsToMatch", A("/*")),
                                ("forwardingProtocol", "HttpsOnly"),
                                ("httpsRedirect", "Enabled"),
                                ("linkToDefaultDomain", "Enabled")
                            )
                        )
                    ),
                    parent: endpoint,
                    after: [.. made]
                );
            }
            if (mode is not null)
            {
                var waf = c.Arm(
                    n,
                    "waf",
                    "Microsoft.Network/FrontDoorWebApplicationFirewallPolicies@2024-02-01",
                    wafName,
                    O(
                        ("location", "global"),
                        ("sku", O(("name", full))),
                        (
                            "properties",
                            O(
                                ("policySettings", O(("enabledState", "Enabled"), ("mode", mode))),
                                (
                                    "managedRules",
                                    managed
                                        ? O(
                                            (
                                                "managedRuleSets",
                                                A(O(("ruleSetType", "Microsoft_DefaultRuleSet"), ("ruleSetVersion", "2.1"), ("ruleSetAction", "Block")))
                                            )
                                        )
                                        : null
                                )
                            )
                        )
                    )
                );
                c.Arm(
                    n,
                    "seguridad",
                    "Microsoft.Cdn/profiles/securityPolicies" + cdn,
                    "waf",
                    O(
                        (
                            "properties",
                            O(
                                (
                                    "parameters",
                                    O(
                                        ("type", "WebApplicationFirewall"),
                                        ("wafPolicy", O(("id", c.Id(waf)))),
                                        ("associations", A(O(("domains", A(O(("id", c.Id(endpoint))))), ("patternsToMatch", A("/*")))))
                                    )
                                )
                            )
                        )
                    ),
                    parent: c.Sym(n)
                );
            }
            return;
        }

        c.Tf(n, null, "azurerm_cdn_frontdoor_profile", c.Base(n, location: false).Add("sku_name", full));
        var tfEndpoint = c.Tf(n, "punto", "azurerm_cdn_frontdoor_endpoint", O(("name", c.Name(n)), ("cdn_frontdoor_profile_id", c.Id(n))));
        if (origins.Count > 0)
        {
            var group = c.Tf(
                n,
                "origenes",
                "azurerm_cdn_frontdoor_origin_group",
                O(("name", "origenes"), ("cdn_frontdoor_profile_id", c.Id(n)), ("load_balancing", new Blocks([new Obj()])))
            );
            var made = new List<string>();
            foreach (var (to, host, port) in origins)
                made.Add(
                    c.Tf(
                        n,
                        "origen_" + c.Sym(to),
                        "azurerm_cdn_frontdoor_origin",
                        O(
                            ("name", c.Name(to) is string x ? x : c.Sym(to).Replace('_', '-')),
                            ("cdn_frontdoor_origin_group_id", c.Id(group)),
                            ("enabled", true),
                            ("host_name", host),
                            ("origin_host_header", host),
                            ("https_port", port is null or 80 ? 443 : port),
                            ("certificate_name_check_enabled", true),
                            (
                                "private_link",
                                isPrivate && OriginGroupId(to) is { } gid
                                    ? B(
                                        ("private_link_target_id", c.Id(PrivateTarget(c, to))),
                                        ("target_type", gid),
                                        ("location", c.Loc(to)),
                                        ("request_message", "Front Door")
                                    )
                                    : null
                            )
                        )
                    )
                );
            c.Tf(
                n,
                "ruta",
                "azurerm_cdn_frontdoor_route",
                O(
                    ("name", "principal"),
                    ("cdn_frontdoor_endpoint_id", c.Id(tfEndpoint)),
                    ("cdn_frontdoor_origin_group_id", c.Id(group)),
                    ("cdn_frontdoor_origin_ids", made.Select(c.Id).ToArray()),
                    ("supported_protocols", A("Http", "Https")),
                    ("patterns_to_match", A("/*")),
                    ("forwarding_protocol", "HttpsOnly"),
                    ("https_redirect_enabled", true),
                    ("link_to_default_domain", true)
                )
            );
        }
        if (mode is null)
            return;
        var tfWaf = c.Tf(
            n,
            "waf",
            "azurerm_cdn_frontdoor_firewall_policy",
            c.Base(n, wafName, location: false)
                .Add("sku_name", full)
                .Add("mode", mode)
                .Add("managed_rule", managed ? B(("type", "Microsoft_DefaultRuleSet"), ("version", "2.1"), ("action", "Block")) : null)
        );
        c.Tf(
            n,
            "seguridad",
            "azurerm_cdn_frontdoor_security_policy",
            O(
                ("name", "waf"),
                ("cdn_frontdoor_profile_id", c.Id(n)),
                (
                    "security_policies",
                    B(
                        (
                            "firewall",
                            B(
                                ("cdn_frontdoor_firewall_policy_id", c.Id(tfWaf)),
                                ("association", B(("patterns_to_match", A("/*")), ("domain", B(("cdn_frontdoor_domain_id", c.Id(tfEndpoint))))))
                            )
                        )
                    )
                )
            )
        );
    }

    /// <summary>Recurso al que apunta Private Link. En Container Apps es el entorno.</summary>
    private static string PrivateTarget(IacContext c, Node n) =>
        n.Service == "containerApps" ? EnvironmentOf(c, n)
        : n.Service == "containerApp" ? EnvironmentOf(c, c.Ix.Host(n))
        : c.Sym(n);
}
