using ArchSimulator.Core.Model;
using ArchSimulator.Core.Trace;
using static ArchSimulator.Core.Model.LinkKind;

namespace ArchSimulator.Tests;

public class TraceTests
{
    /// <summary>Hub con firewall y dos spokes con una VM cada uno. Sin peering entre spokes.</summary>
    private static ArchBuilder Spokes(
        string fwRules = "Allow Tcp 10.1.0.0/16 10.2.0.0/16 443",
        bool udr1 = true,
        bool udr2 = true,
        string forwarded = "allowForwardedTraffic=true"
    )
    {
        var b = new ArchBuilder("t")
            .Node("hub", "vnet", null, null, "addressSpace=10.0.0.0/16")
            .Node("sfw", "subnet", "hub", "AzureFirewallSubnet", "prefix=10.0.0.0/26")
            .Node("fw", "azureFirewall", "sfw", null, "rules=" + fwRules)
            .Node("v1", "vnet", null, null, "addressSpace=10.1.0.0/16")
            .Node("s1", "subnet", "v1", null, "prefix=10.1.0.0/24")
            .Node("a", "vm", "s1", null, "listenPorts=443")
            .Node("v2", "vnet", null, null, "addressSpace=10.2.0.0/16")
            .Node("s2", "subnet", "v2", null, "prefix=10.2.0.0/24")
            .Node("b", "vm", "s2", null, "listenPorts=443")
            .Link(Peering, "hub", "v1", forwarded)
            .Link(Peering, "hub", "v2", forwarded);
        if (udr1)
            b.Node("rt1", "routeTable", null, null, "routes=0.0.0.0/0 VirtualAppliance 10.0.0.4").Link(Association, "rt1", "s1");
        if (udr2)
            b.Node("rt2", "routeTable", null, null, "routes=0.0.0.0/0 VirtualAppliance 10.0.0.4").Link(Association, "rt2", "s2");
        return b;
    }

    /// <summary>VM y SQL con private endpoint en la misma VNet.</summary>
    private static ArchBuilder Pe(bool zoneToVnet = true, bool peToZone = true, bool zone = true)
    {
        var b = new ArchBuilder("t")
            .Node("v", "vnet", null, null, "addressSpace=10.0.0.0/16")
            .Node("s", "subnet", "v", null, "prefix=10.0.1.0/24", "defaultOutboundAccess=enabled")
            .Node("sp", "subnet", "v", null, "prefix=10.0.2.0/24")
            .Node("vm", "vm", "s", null, "identity=system")
            .Node("pe", "privateEndpoint", "sp")
            .Node("sql", "sqlDatabase", null, null, "publicNetworkAccess=disabled", "localAuth=disabled")
            .Link(PrivateEndpoint, "pe", "sql")
            .Link(Traffic, "vm", "sql", "port=1433", "auth=managedIdentity")
            .Link(Rbac, "vm", "sql", "role=db_datareader");
        if (!zone)
            return b;
        b.Node("z", "privateDnsZone", null, null, "zoneName=privatelink.database.windows.net");
        if (zoneToVnet)
            b.Link(DnsLink, "z", "v");
        if (peToZone)
            b.Link(DnsLink, "pe", "z");
        return b;
    }

    private static TraceResult Run(ArchBuilder b, string from, string to, int port = 443, string proto = "Tcp") =>
        new TraceEngine(b.Arch).Trace(new(from, to, proto, port));

    private static void Stops(TraceResult r, HopStatus s, string stage, string text)
    {
        var last = r.Hops[^1];
        Assert.True(
            last.Status == s && last.Stage == stage && (last.Title + last.Detail).Contains(text, StringComparison.OrdinalIgnoreCase),
            string.Join("\n", r.Hops)
        );
    }

    private static void Passes(TraceResult r) => Assert.True(r.Outcome == TraceOutcome.Allowed, string.Join("\n", r.Hops));

    [Fact]
    public void Spoke_a_spoke_por_firewall()
    {
        var r = Run(Spokes(), "a", "b");
        Passes(r);
        Assert.Equal(["a", "fw", "b"], r.Path);
    }

    [Fact]
    public void Peering_no_es_transitivo() => Stops(Run(Spokes(udr1: false), "a", "b"), HopStatus.Fail, "Ruta", "no es transitivo");

    [Fact]
    public void Firewall_deniega_por_defecto() =>
        Stops(Run(Spokes("Allow Tcp 10.1.0.0/16 10.2.0.0/16 1433"), "a", "b"), HopStatus.Fail, "Firewall", "denegación por defecto");

    [Fact]
    public void Firewall_sin_reglas_declaradas_es_desconocido()
    {
        var b = Spokes();
        b.Arch.Find("fw")!.Props.Clear();
        var r = Run(b, "a", "b");
        Stops(r, HopStatus.Unknown, "Firewall", "reglas");
        Assert.Equal("fw.rules", r.Hops[^1].Missing);
    }

    [Fact]
    public void Retorno_sin_UDR_no_llega() => Stops(Run(Spokes(udr2: false), "a", "b"), HopStatus.Fail, "Retorno", "asimétrico");

    [Fact]
    public void Peering_sin_trafico_reenviado() =>
        Stops(Run(Spokes(forwarded: "allowForwardedTraffic=false"), "a", "b"), HopStatus.Fail, "Peering", "reenviado");

    [Fact]
    public void Peering_sin_declarar() => Stops(Run(Spokes(forwarded: "x=1"), "a", "b"), HopStatus.Unknown, "Peering", "sin declarar");

    [Fact]
    public void Udr_a_ip_inexistente()
    {
        var b = Spokes();
        b.Arch.Find("rt1")!.Props["routes"] = "0.0.0.0/0 VirtualAppliance 10.0.0.9";
        Stops(Run(b, "a", "b"), HopStatus.Fail, "Ruta", "10.0.0.9");
    }

    [Fact]
    public void Private_endpoint_completo()
    {
        var r = Run(Pe(), "vm", "sql", 1433);
        Passes(r);
        Assert.Equal(["vm", "pe", "sql"], r.Path);
    }

    [Fact]
    public void Zona_sin_enlazar_resuelve_publico_y_falla()
    {
        var r = Run(Pe(zoneToVnet: false), "vm", "sql", 1433);
        Stops(r, HopStatus.Fail, "Firewall del servicio", "resolución DNS");
        Assert.Contains(r.Hops, h => h.Stage == "DNS" && h.Status == HopStatus.Info);
    }

    [Fact]
    public void Zona_enlazada_sin_registro_da_nxdomain() => Stops(Run(Pe(peToZone: false), "vm", "sql", 1433), HopStatus.Fail, "DNS", "NXDOMAIN");

    [Fact]
    public void Puerto_incorrecto() => Stops(Run(Pe(), "vm", "sql", 443), HopStatus.Fail, "Protocolo", "1433");

    [Fact]
    public void Falta_rol()
    {
        var b = Pe();
        b.Arch.Links.RemoveAll(l => l.Kind == Rbac);
        Stops(Run(b, "vm", "sql", 1433), HopStatus.Fail, "Identidad", "db_datareader");
    }

    [Fact]
    public void Rol_de_gestion_no_da_datos()
    {
        var b = Pe();
        b.Arch.Links.First(l => l.Kind == Rbac).Props["role"] = "Contributor";
        Stops(Run(b, "vm", "sql", 1433), HopStatus.Fail, "Identidad", "no da acceso");
    }

    [Fact]
    public void Clave_con_auth_local_deshabilitada()
    {
        var b = Pe();
        b.Arch.Links.First(l => l.Kind == Traffic).Props["auth"] = "password";
        Stops(Run(b, "vm", "sql", 1433), HopStatus.Fail, "Identidad", "rechaza claves");
    }

    [Fact]
    public void Autenticacion_sin_declarar()
    {
        var b = Pe();
        b.Arch.Links.First(l => l.Kind == Traffic).Props.Remove("auth");
        Stops(Run(b, "vm", "sql", 1433), HopStatus.Unknown, "Identidad", "sin declarar");
    }

    [Theory]
    [InlineData(null, "0.0.0.0/0", false)] // sin network policies manda la /32
    [InlineData("enabled", "0.0.0.0/0", false)] // demasiado amplia
    [InlineData(null, "10.0.2.0/24", false)]
    [InlineData("enabled", "10.0.2.0/24", true)]
    [InlineData("routeTable", "10.0.0.0/16", true)]
    [InlineData("nsg", "10.0.2.0/24", false)]
    public void Ruta_32_del_private_endpoint_frente_a_UDR(string? policies, string prefix, bool viaFirewall)
    {
        var b = Pe()
            .Node("sfw", "subnet", "v", "AzureFirewallSubnet", "prefix=10.0.0.0/26")
            .Node("fw", "azureFirewall", "sfw", null, "rules=Allow Mssql * *.database.windows.net 1433")
            .Node("rt", "routeTable", null, null, $"routes={prefix} VirtualAppliance 10.0.0.4")
            .Link(Association, "rt", "s");
        if (policies is not null)
            b.Arch.Find("sp")!.Props["privateEndpointPolicies"] = policies;
        var r = Run(b, "vm", "sql", 1433);
        Passes(r);
        Assert.Equal(viaFirewall, r.Path.Contains("fw"));
    }

    [Theory]
    [InlineData("100 Allow Inbound Tcp * * 443\n200 Deny Inbound * * * *", true)]
    [InlineData("100 Deny Inbound * * * *\n200 Allow Inbound Tcp * * 443", false)]
    [InlineData("200 Allow Inbound Tcp * * 443\n100 Deny Inbound Tcp 10.0.1.0/24 * 400-500", false)]
    [InlineData("100 Allow Inbound Udp * * 443\n200 Deny Inbound * * * *", false)]
    [InlineData("100 Deny Inbound Tcp Internet * *", true)]
    [InlineData("", true)]
    public void Nsg_por_prioridad(string rules, bool ok)
    {
        var b = new ArchBuilder("t")
            .Node("v", "vnet", null, null, "addressSpace=10.0.0.0/16")
            .Node("s1", "subnet", "v", null, "prefix=10.0.1.0/24")
            .Node("s2", "subnet", "v", null, "prefix=10.0.2.0/24")
            .Node("a", "vm", "s1")
            .Node("b", "vm", "s2")
            .Node("n", "nsg", null, null, "rules=" + rules)
            .Link(Association, "n", "s2");
        Assert.Equal(ok ? TraceOutcome.Allowed : TraceOutcome.Blocked, Run(b, "a", "b").Outcome);
    }

    [Theory]
    [InlineData("disabled", null, HopStatus.Fail)]
    [InlineData(null, null, HopStatus.Unknown)]
    [InlineData("enabled", null, null)]
    [InlineData("disabled", "nat", null)]
    public void Salida_a_Internet(string? defaultOutbound, string? nat, HopStatus? stop)
    {
        var b = new ArchBuilder("t")
            .Node("i", "internet")
            .Node("v", "vnet", null, null, "addressSpace=10.0.0.0/16")
            .Node("s", "subnet", "v", null, "prefix=10.0.1.0/24")
            .Node("a", "vm", "s", null, "publicIp=false");
        if (defaultOutbound is not null)
            b.Arch.Find("s")!.Props["defaultOutboundAccess"] = defaultOutbound;
        if (nat is not null)
            b.Node("nat", "natGateway").Link(Association, "nat", "s");
        var r = Run(b, "a", "i");
        if (stop is null)
            Passes(r);
        else
            Stops(r, stop.Value, "Ruta", "");
    }

    [Fact]
    public void Internet_no_alcanza_ip_privada()
    {
        var b = Pe().Node("i", "internet");
        b.Arch.Find("vm")!.Props["publicIp"] = "false";
        Stops(Run(b, "i", "vm"), HopStatus.Fail, "DNS", "IP privada");
    }

    [Fact]
    public void Service_endpoint_y_firewall_del_servicio()
    {
        var b = Pe(zone: false);
        b.Arch.Links.RemoveAll(l => l.Kind == PrivateEndpoint);
        b.Arch.Find("s")!.Props["serviceEndpoints"] = "Microsoft.Sql";
        var sql = b.Arch.Find("sql")!;
        sql.Props["publicNetworkAccess"] = "selected";
        sql.Props["allowedNetworks"] = "s";
        Passes(Run(b, "vm", "sql", 1433));
        sql.Props["allowedNetworks"] = "otra";
        Stops(Run(b, "vm", "sql", 1433), HopStatus.Fail, "Firewall del servicio", "no permitida");
    }

    [Fact]
    public void Hibrido_sin_compartir_gateway()
    {
        var a = Templates.HubSpoke();
        Assert.Equal(TraceOutcome.Allowed, new TraceEngine(a).Trace(new("onprem", "web")).Outcome);
        foreach (var l in a.Links.Where(l => l.Kind == Peering))
            l.Props["gatewayTransit"] = "false";
        Assert.Equal(TraceOutcome.Blocked, new TraceEngine(a).Trace(new("onprem", "web")).Outcome);
    }

    [Fact]
    public void Cadena_a_traves_de_front_door()
    {
        var a = Templates.WebPaas();
        var legs = new TraceEngine(a).TraceChain(new("users", "app"));
        Assert.Equal([("users", "afd"), ("afd", "app")], legs.Select(l => (l.Request.From, l.Request.To)));
        Assert.All(legs, l => Assert.Equal(TraceOutcome.Allowed, l.Outcome));
        a.Find("afd")!.Props["privateOrigin"] = "false";
        Assert.Equal(TraceOutcome.Blocked, new TraceEngine(a).TraceChain(new("users", "app"))[^1].Outcome);
    }

    [Theory]
    [InlineData("disabled", null, "no admite Private Link")]
    [InlineData("selected", "10.0.0.0/8", "solo admite")]
    [InlineData("selected", "AzureFrontDoor.Backend", null)]
    public void Front_door_llega_a_static_web_apps_por_internet(string access, string? nets, string? error)
    {
        var b = new ArchBuilder("t")
            .Node("fd", "frontDoor", null, null, "sku=Premium", "privateOrigin=true")
            .Node("s", "staticWebApp", null, null, "publicNetworkAccess=" + access)
            .Link(Traffic, "fd", "s", "port=443");
        if (nets is not null)
            b.Arch.Find("s")!.Props["allowedNetworks"] = nets;
        var r = Run(b, "fd", "s");
        if (error is null)
            Assert.Equal(TraceOutcome.Allowed, r.Outcome);
        else
            Stops(r, HopStatus.Fail, "Firewall del servicio", error);
    }

    [Fact]
    public void Static_web_app_no_alcanza_una_api_aislada_por_red()
    {
        var b = new ArchBuilder("t")
            .Node("s", "staticWebApp")
            .Node("f", "functionApp", null, null, "publicNetworkAccess=disabled")
            .Link(Traffic, "s", "f", "port=443");
        Stops(Run(b, "s", "f"), HopStatus.Fail, "Firewall del servicio", "aisladas por red");
    }

    [Fact]
    public void Static_web_app_con_private_endpoint_se_alcanza_desde_la_vnet()
    {
        var b = new ArchBuilder("t")
            .Node("v", "vnet", null, null, "addressSpace=10.0.0.0/16")
            .Node("sn", "subnet", "v", null, "prefix=10.0.1.0/24")
            .Node("vm", "vm", "sn")
            .Node("pe", "privateEndpoint", "sn")
            .Node("s", "staticWebApp", null, null, "publicNetworkAccess=disabled", "sku=Standard")
            .Node("z", "privateDnsZone", null, null, "zoneName=privatelink.5.azurestaticapps.net")
            .Link(PrivateEndpoint, "pe", "s")
            .Link(DnsLink, "z", "v")
            .Link(DnsLink, "pe", "z")
            .Link(Traffic, "vm", "s", "port=443");
        Assert.Equal(TraceOutcome.Allowed, Run(b, "vm", "s").Outcome);
    }

    /// <summary>Dos VNets y una sede unidas por una Virtual WAN de dos hubs.</summary>
    private static ArchBuilder Wan(string sku = "Standard", string? intent = null, string rules = "Allow Tcp 10.1.0.0/16 10.2.0.0/16 443")
    {
        var b = new ArchBuilder("t")
            .Node("w", "virtualWan", null, null, "sku=" + sku)
            .Node("h1", "virtualHub", "w", null, "addressPrefix=10.100.0.0/23", "routingIntent=" + (intent ?? "none"))
            .Node("h2", "virtualHub", "w", null, "addressPrefix=10.101.0.0/23", "routingIntent=" + (intent ?? "none"))
            .Node("gw", "vpnGateway", "h2")
            .Node("sede", "onPremises", null, null, "cidr=192.168.0.0/16")
            .Node("v1", "vnet", null, null, "addressSpace=10.1.0.0/16")
            .Node("s1", "subnet", "v1", null, "prefix=10.1.0.0/24", "defaultOutboundAccess=disabled")
            .Node("a", "vm", "s1", null, "listenPorts=443")
            .Node("v2", "vnet", null, null, "addressSpace=10.2.0.0/16")
            .Node("s2", "subnet", "v2", null, "prefix=10.2.0.0/24")
            .Node("b", "vm", "s2", null, "listenPorts=443")
            .Node("web", "externalApi")
            .Link(Peering, "v1", "h1")
            .Link(Peering, "h2", "v2")
            .Link(Traffic, "sede", "gw");
        if (intent is not null)
            b.Node("f1", "azureFirewall", "h1", null, "rules=" + rules).Node("f2", "azureFirewall", "h2", null, "rules=" + rules);
        return b;
    }

    [Fact]
    public void Virtual_wan_une_vnets_de_hubs_distintos()
    {
        var r = Run(Wan(), "a", "b");
        Passes(r);
        Assert.Equal(["a", "h1", "h2", "b"], r.Path);
        Passes(Run(Wan(), "b", "a"));
    }

    [Fact]
    public void Virtual_wan_basic_no_une_vnets() => Assert.NotEqual(TraceOutcome.Allowed, Run(Wan("Basic"), "a", "b").Outcome);

    [Fact]
    public void Virtual_wan_llega_a_la_sede()
    {
        Passes(Run(Wan(), "a", "sede"));
        Passes(Run(Wan(), "sede", "a"));
        Passes(Run(Wan(), "sede", "gw"));
    }

    [Fact]
    public void Una_sede_sin_conectar_con_el_mismo_rango_no_se_alcanza() =>
        Stops(Run(Wan().Node("otra", "onPremises", null, null, "cidr=192.168.0.0/16"), "a", "otra"), HopStatus.Fail, "Ruta", "ninguna red");

    [Fact]
    public void Routing_intent_pasa_por_los_firewalls()
    {
        var r = Run(Wan(intent: "private"), "a", "b");
        Passes(r);
        Assert.Equal(["a", "h1", "f1", "h2", "f2", "b"], r.Path);
        Stops(Run(Wan(intent: "private", rules: "Allow Tcp 10.1.0.0/16 10.2.0.0/16 22"), "a", "b"), HopStatus.Fail, "Firewall", "denegación por defecto");
    }

    [Fact]
    public void Routing_intent_de_internet_da_salida_por_el_hub()
    {
        var r = Run(Wan(intent: "both", rules: "Allow Https * * 443"), "a", "web");
        Assert.Contains("f1", r.Path);
        Assert.DoesNotContain("f2", r.Path);
    }

    /// <summary>Clúster con dos pods, junto a una VM de la misma VNet.</summary>
    private static ArchBuilder Pods(string? exposure = "clusterIP", string ports = "listenPorts=443") =>
        new ArchBuilder("t")
            .Node("i", "internet")
            .Node("v", "vnet", null, null, "addressSpace=10.0.0.0/16")
            .Node("s", "subnet", "v", null, "prefix=10.0.1.0/24", "defaultOutboundAccess=enabled")
            .Node("vm", "vm", "s", null, "listenPorts=443")
            .Node("k", "aks", "s")
            .Node("p1", "pod", "k")
            .Node("p2", "pod", "k", null, exposure is null ? [ports] : ["exposure=" + exposure, ports]);

    [Fact]
    public void Entre_pods_el_trafico_no_sale_del_cluster()
    {
        var r = Run(Pods(), "p1", "p2");
        Passes(r);
        Assert.Equal(["p1", "k", "p2"], r.Path);
        Assert.Equal(TraceOutcome.Blocked, Run(Pods(ports: "listenPorts=8080"), "p1", "p2").Outcome);
    }

    [Theory]
    [InlineData("clusterIP", "vm", TraceOutcome.Blocked)]
    [InlineData("internalLoadBalancer", "vm", TraceOutcome.Allowed)]
    [InlineData("internalLoadBalancer", "i", TraceOutcome.Blocked)]
    [InlineData("public", "i", TraceOutcome.Allowed)]
    [InlineData(null, "vm", TraceOutcome.Indeterminate)]
    public void La_publicacion_de_un_pod_decide_quien_llega(string? exposure, string from, TraceOutcome expected)
    {
        var r = Run(Pods(exposure), from, "p2");
        Assert.True(r.Outcome == expected, string.Join("\n", r.Hops));
    }

    [Fact]
    public void Un_pod_sale_con_la_red_de_su_cluster()
    {
        var r = Run(Pods(), "p1", "vm");
        Passes(r);
        Assert.Equal(TraceOutcome.Blocked, Run(new ArchBuilder("t").Node("p", "pod").Node("i", "internet"), "i", "p").Outcome);
    }

    [Theory]
    [InlineData("external", TraceOutcome.Allowed)]
    [InlineData("internal", TraceOutcome.Blocked)]
    [InlineData("none", TraceOutcome.Blocked)]
    public void La_entrada_de_una_container_app_decide_quien_llega(string exposure, TraceOutcome expected)
    {
        var b = new ArchBuilder("t")
            .Node("i", "internet")
            .Node("e", "containerApps", null, null, "publicNetworkAccess=enabled")
            .Node("a", "containerApp", "e", null, "exposure=" + exposure);
        var r = Run(b, "i", "a");
        Assert.True(r.Outcome == expected, string.Join("\n", r.Hops));
    }

    [Fact]
    public void Private_link_service_se_alcanza_por_private_endpoint()
    {
        ArchBuilder Pls(bool endpoint, bool balancer)
        {
            var b = new ArchBuilder("t")
                .Node("v", "vnet", null, null, "addressSpace=10.0.0.0/16")
                .Node("s", "subnet", "v", null, "prefix=10.0.1.0/24")
                .Node("vm", "vm", "s")
                .Node("pe", "privateEndpoint", "s")
                .Node("w", "vnet", null, null, "addressSpace=10.0.0.0/16")
                .Node("t", "subnet", "w", null, "prefix=10.0.1.0/24")
                .Node("pls", "privateLinkService", "t")
                .Node("lb", "loadBalancer", "t", null, "sku=Standard");
            if (endpoint)
                b.Link(PrivateEndpoint, "pe", "pls");
            return balancer ? b.Link(Association, "pls", "lb") : b;
        }
        // Las dos redes comparten rango a propósito: Private Link no las une.
        Passes(Run(Pls(true, true), "vm", "pls"));
        Stops(Run(Pls(false, true), "vm", "pls"), HopStatus.Fail, "DNS", "private endpoint");
        Stops(Run(Pls(true, false), "vm", "pls"), HopStatus.Fail, "Private Link Service", "Load Balancer");
    }

    [Fact]
    public void Traffic_manager_solo_responde_dns()
    {
        var b = new ArchBuilder("t").Node("i", "internet").Node("t", "trafficManager").Node("a", "appService", null, null, "publicNetworkAccess=enabled");
        Assert.Equal(TraceOutcome.Blocked, Run(b, "i", "t").Outcome);
        b.Link(Traffic, "t", "a");
        Passes(Run(b, "i", "t"));
        Passes(Run(b, "t", "a"));
    }

    [Theory]
    [InlineData("true", "storage", TraceOutcome.Allowed)]
    [InlineData("false", "storage", TraceOutcome.Blocked)]
    [InlineData("true", "otra", TraceOutcome.Blocked)]
    public void Data_factory_llega_por_managed_private_endpoint(string managed, string list, TraceOutcome expected)
    {
        var b = new ArchBuilder("t")
            .Node("df", "dataFactory", null, null, "managedVnet=" + managed, "managedPrivateEndpoints=" + list)
            .Node("st", "storage", null, "storage", "publicNetworkAccess=disabled");
        var r = new TraceEngine(b.Arch).Trace(new("df", "st", CheckIdentity: false));
        Assert.True(r.Outcome == expected, string.Join("\n", r.Hops));
    }
}
