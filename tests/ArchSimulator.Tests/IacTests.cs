using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Iac;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Tests;

public class IacTests
{
    private static readonly IacFormat[] Formats = [IacFormat.Bicep, IacFormat.Terraform];

    private static string All(IacResult r) => string.Join("\n", r.Files.Select(f => f.Content));

    private static string Code(IacResult r) => string.Join("\n", r.Files.Where(f => f.Path != "PENDIENTE.md").Select(f => f.Content));

    private static Node Add(Architecture a, string service, string? parent, string name, params string[] props)
    {
        var n = new Node
        {
            Id = a.NewId(service),
            Service = service,
            Name = name,
            Parent = parent,
            Props = props.Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]),
        };
        a.Nodes.Add(n);
        return n;
    }

    private static void Join(Architecture a, LinkKind kind, Node from, Node to, params string[] props) =>
        a.Links.Add(
            new Link
            {
                Id = a.NewId("link"),
                Kind = kind,
                From = from.Id,
                To = to.Id,
                Props = props.Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]),
            }
        );

    /// <summary>Todo el catálogo en dos suscripciones, con lo declarado en su valor «i» de cada lista.</summary>
    private static Architecture Everything(int i, bool declared = true)
    {
        var a = new Architecture { Name = $"Catálogo {i}" };
        a.Meta.PrimaryRegion = "spaincentral";
        a.Meta.SecondaryRegion = "swedencentral";
        var s1 = Add(a, "subscription", null, "sub-uno", "budget=true", "purpose=workload");
        var s2 = Add(a, "subscription", null, "sub-dos", "budget=true");
        var g1 = Add(a, "resourceGroup", s1.Id, "rg-uno", "deleteLock=true", "tags=owner=equipo, centro de coste=42");
        var g2 = Add(a, "resourceGroup", s2.Id, "rg-dos", "region=swedencentral");
        var v1 = Add(a, "vnet", g1.Id, "vnet-uno", "addressSpace=10.0.0.0/16", "dnsServers=resolver, 10.0.0.9", "encryption=true");
        var v2 = Add(a, "vnet", g2.Id, "vnet-dos", "addressSpace=10.1.0.0/16");
        Join(a, LinkKind.Peering, v1, v2, "allowForwardedTraffic=true", "gatewayTransit=true");
        string Value(PropDef p, ServiceDefinition d) =>
            p.Key switch
            {
                "rules" when d.Id == "nsg" => "100 Allow Inbound Tcp 10.0.0.0/8,Internet * 443,8000-8010\n200 Deny Outbound * * * *\nesto no vale",
                "rules" =>
                    "Allow Https 10.0.0.0/8 *.microsoft.com 443\nAllow Tcp 10.0.0.0/8 10.1.0.0/16 443\nDeny Udp * 10.0.0.1 53\nAllow Tcp * login.microsoftonline.com 443\nAllow Https * 10.0.0.1 443",
                "routes" => "0.0.0.0/0 VirtualAppliance 10.0.0.4\n10.9.0.0/16 None",
                "allowedNetworks" => "s-pe, nat, 203.0.113.0/24, 203.0.113.9, nada",
                "zoneName" => $"zona{i}.example.com",
                "model" => i % 2 == 0 ? "gpt-5 2025-08-07" : "(indica modelo)",
                "sku" when p.Type == PropType.Text => d.Id switch
                {
                    "vpnGateway" => "VpnGw2AZ",
                    "expressRouteGateway" => "ErGw1AZ",
                    "sqlDatabase" => i % 2 == 0 ? "BC_Gen5_4" : "BusinessCritical",
                    "postgres" => i % 2 == 0 ? "GP_Standard_D4ds_v5" : "General",
                    "mysql" => i % 2 == 0 ? "GP_Standard_D4ads_v5" : "General",
                    "sqlManagedInstance" => i % 2 == 0 ? "GP_Gen5" : "General Purpose",
                    "fabric" => i % 2 == 0 ? "F64" : "grande",
                    "dataExplorer" => i % 2 == 0 ? "Standard_E8ads_v5" : "mediano",
                    "redis" => i % 2 == 0 ? "Balanced_B5" : "B5",
                    "appService" => "P1v4",
                    "aiSearch" => $"S{i + 1}",
                    _ => "Standard_D4s_v5",
                },
                "retentionDays" => "90",
                "addressPrefix" => "10.100.0.0/23",
                "listenPorts" => i == 2 ? "443, 8000-8010" : "443,8080",
                "managedPrivateEndpoints" => "Mi storage ñ, Mi sqlDatabase ñ, Mi containerApps ñ",
                "namespace" => "tienda",
                "serviceAccount" => "pedidos",
                "vcores" => "8",
                "storageGb" => "256",
                "quotaGb" => "100",
                "poolTb" => "2",
                "initiatives" => "Benchmark, Diagnósticos",
                _ => p.Type switch
                {
                    PropType.Bool => i == 1 ? "false" : "true",
                    PropType.Enum => p.Options![i % p.Options.Length],
                    PropType.Int => "2",
                    _ => "",
                },
            };
        var made = new Dictionary<string, Node>();
        var k = 0;
        foreach (
            var d in ServiceCatalog.All.Where(d => a.Nodes.All(n => n.Service != d.Id) && d.Id is not ("subnet" or "region" or "tenant" or "managementGroup"))
        )
        {
            string? parent = d.Category == Category.Externo ? null : (k++ % 2 == 0 ? g1 : g2).Id;
            if (d.Parents.Contains("subnet") || d.CanInject && i == 2)
                parent = Add(
                    a,
                    "subnet",
                    k % 2 == 0 ? v1.Id : v2.Id,
                    d.SubnetName ?? "s-" + d.Id,
                    $"prefix=10.{(k % 2 == 0 ? 0 : 1)}.{k}.0/24",
                    "privateEndpointPolicies=nsg",
                    "serviceEndpoints=Microsoft.Storage, Microsoft.Sql",
                    $"delegation={NetworkProfiles.All.GetValueOrDefault(d.Id, []).Select(m => m.Delegation).FirstOrDefault(x => x is not null) ?? "Microsoft.Web/serverFarms"}"
                ).Id;
            foreach (var host in new[] { "foundryAccount", "aks", "containerApps", "virtualWan" })
                // En el segundo diseño, el entorno de Container Apps no contiene aplicaciones.
                if (d.Parents.Contains(host) && !(host == "containerApps" && i == 1))
                    parent = made[host].Id;
            made[d.Id] = Add(
                a,
                d.Id,
                parent,
                d.Id == "natGateway" ? "nat"
                    : d.Id == "dnsResolver" ? "resolver"
                    : $"Mi {d.Id} ñ",
                []
            );
            if (declared)
                foreach (var p in d.Props)
                    if (Value(p, d) is { Length: > 0 } v)
                        made[d.Id].Props[p.Key] = v;
        }
        foreach (var os in new[] { "vm", "vmss", "appService", "functionApp", "containerInstance" })
            made[os].Props["os"] = i % 2 == 0 ? "linux" : "windows";
        if (!declared)
            made["functionApp"].Props["sku"] = "Premium";
        var pe = Add(a, "subnet", v1.Id, "s-pe", "prefix=10.0.200.0/24");
        var user = made["managedIdentity"];
        foreach (var n in made.Values.ToList())
        {
            var d = ServiceCatalog.Get(n.Service);
            if (d.PrivateDnsZones.Length > 0)
            {
                var e = Add(a, "privateEndpoint", pe.Id, $"pe-{d.Id}", i == 1 ? "approval=pending" : "approval=approved");
                Join(a, LinkKind.PrivateEndpoint, e, n);
                Join(a, LinkKind.DnsLink, e, made["privateDnsZone"]);
            }
            foreach (var role in d.DataRoles)
                Join(a, LinkKind.Rbac, made["appService"], n, $"role={role}");
            if (d.CanIntegrate && !(d.CanInject && i == 2))
                Join(a, LinkKind.VnetIntegration, n, pe, "routeAll=true");
            if (d.Prop("identity") is not null)
                Join(a, LinkKind.Association, user, n);
            if (n != made["logAnalytics"])
                Join(a, LinkKind.Diagnostics, n, i == 1 ? made["storage"] : made["logAnalytics"]);
            foreach (var lb in new[] { "loadBalancer", "applicationGateway", "frontDoor" })
                if (d.Ports.Length > 0 || d.Id is "vm" or "vmss")
                    Join(a, LinkKind.Traffic, made[lb], n, "port=443", "protocol=Tcp");
        }
        // Un segundo hub con firewall y gateways dentro, y otra VNet conectada a él.
        var hub = Add(a, "virtualHub", made["virtualWan"].Id, "hub-dos", "addressPrefix=10.102.0.0/23", $"routingIntent={(i == 1 ? "private" : "both")}");
        Add(a, "azureFirewall", hub.Id, "fw-hub", "sku=Premium", "zones=3", "rules=Allow Tcp * * 443");
        Add(a, "vpnGateway", hub.Id, "vpn-hub");
        Add(a, "expressRouteGateway", hub.Id, "er-hub");
        Join(a, LinkKind.Peering, v1, hub);
        Join(a, LinkKind.Peering, hub, v2);
        Join(a, LinkKind.Association, made["privateLinkService"], made["loadBalancer"]);
        Join(a, LinkKind.PrivateEndpoint, Add(a, "privateEndpoint", pe.Id, "pe-pls"), made["privateLinkService"]);
        Join(a, LinkKind.Association, made["pod"], user);
        Join(a, LinkKind.Rbac, made["pod"], made["storage"], "role=Storage Blob Data Reader");
        foreach (var x in new[] { "appService", "applicationGateway", "containerApp", "staticWebApp", "vm" })
            Join(a, LinkKind.Traffic, made["trafficManager"], made[x], "port=443");
        if (i == 0)
            Join(
                a,
                LinkKind.VnetIntegration,
                made["databricks"],
                Add(a, "subnet", v1.Id, "s-databricks", "prefix=10.0.201.0/24", "delegation=Microsoft.Databricks/workspaces")
            );
        Join(a, LinkKind.Diagnostics, made["appService"], made["appInsights"]);
        Join(a, LinkKind.Diagnostics, made["staticWebApp"], made["appInsights"]);
        Join(a, LinkKind.Traffic, made["staticWebApp"], made[i == 2 ? "containerApps" : "functionApp"], "port=443");
        Join(a, LinkKind.PrivateEndpoint, made["privateEndpoint"], made["keyVault"]);
        Join(a, LinkKind.Association, made["nsg"], pe);
        Join(a, LinkKind.Association, made["routeTable"], pe);
        Join(a, LinkKind.Association, made["natGateway"], pe);
        Join(a, LinkKind.Association, made["ddosProtection"], v1);
        Join(a, LinkKind.DnsLink, made["privateDnsZone"], v2);
        Join(a, LinkKind.Association, made["sentinel"], made["logAnalytics"]);
        Join(a, LinkKind.Rbac, user, g1, "role=Reader");
        Join(a, LinkKind.Rbac, user, made["storage"], "role=Rol propio");
        return a;
    }

    private const string Evil = "x' ${evil()} \" %{ if true }\n} */ // \\ ''' @{a} \u0001\u0002";

    /// <summary>Texto que intenta salirse de la cadena en todos los sitios donde el usuario puede escribir.</summary>
    private static Architecture Hostile()
    {
        var a = new Architecture { Name = Evil };
        a.Meta.PrimaryRegion = Evil;
        a.Meta.SecondaryRegion = Evil;
        var s = Add(a, "subscription", null, Evil);
        var g = Add(a, "resourceGroup", s.Id, Evil, "deleteLock=true", $"tags=a{Evil}={Evil}");
        var v = Add(a, "vnet", g.Id, Evil, "addressSpace=" + Evil, "dnsServers=" + Evil, "region=" + Evil);
        var n = Add(a, "subnet", v.Id, Evil, "prefix=" + Evil, "delegation=" + Evil, "serviceEndpoints=" + Evil);
        var nsg = Add(a, "nsg", g.Id, Evil, "rules=100 Allow Inbound Tcp ${evil()}'\" * 443\n" + Evil);
        Join(a, LinkKind.Association, nsg, n);
        Add(a, "azureFirewall", n.Id, Evil, "sku=" + Evil, "rules=Allow Https ${evil()}' x\"${evil()}.com 443");
        Add(a, "vm", n.Id, Evil, "os=linux", "sku=" + Evil, "ip=" + Evil, "instances=2");
        Add(a, "appService", g.Id, Evil, "os=windows", "sku=" + Evil, "minTls=" + Evil);
        Add(a, "storage", g.Id, Evil, "sku=" + Evil);
        var user = Add(a, "managedIdentity", g.Id, Evil);
        Join(a, LinkKind.Rbac, user, g, "role=" + Evil);
        Add(a, "policy", null, Evil, "initiatives=" + Evil);
        var f = Add(a, "foundryAccount", g.Id, Evil);
        Add(a, "foundryModel", f.Id, Evil, "model=" + Evil);
        return a;
    }

    /// <summary>Un trozo al azar del catálogo, siempre el mismo para cada número.</summary>
    private static Architecture Piece(int i)
    {
        var random = new Random(i);
        var a = Everything(i % 3, declared: i % 2 == 0);
        var keep = random.NextDouble();
        a.Nodes.RemoveAll(_ => random.NextDouble() > keep);
        var ids = a.Nodes.Select(n => n.Id).ToHashSet();
        foreach (var n in a.Nodes)
            if (n.Parent is { } p && !ids.Contains(p))
                n.Parent = null;
        a.Links.RemoveAll(l => !ids.Contains(l.From) || !ids.Contains(l.To) || random.NextDouble() > .7);
        return a;
    }

    /// <summary>Sin resource groups, sin región y con lo justo: como sale un diagrama recién empezado.</summary>
    private static Architecture Loose()
    {
        var a = new Architecture();
        var s = Add(a, "subnet", Add(a, "vnet", null, "vnet-1").Id, "subnet-1");
        Add(a, "vm", null, "vm-suelta", "os=linux");
        Add(a, "vm", s.Id, "vm-1", "os=windows");
        Add(a, "storage", null, "storage-1");
        return a;
    }

    public static IEnumerable<(string Name, Architecture Arch)> Designs() =>
        [
            .. Templates.All.Select(t => (t.Id, t.Create())),
            .. Enumerable.Range(0, 3).Select(i => ($"catalogo-{i}", Everything(i))),
            ("catalogo-vacio", Everything(0, declared: false)),
            ("hostil", Hostile()),
            ("vacio", new Architecture()),
            ("suelto", Loose()),
            .. Enumerable.Range(0, 8).Select(i => ($"trozo-{i}", Piece(i))),
        ];

    /// <summary>Con IAC_OUT, deja los proyectos en disco para compilarlos con las herramientas reales.</summary>
    [Fact]
    public void Escribe_los_proyectos_para_los_compiladores()
    {
        var root = Environment.GetEnvironmentVariable("IAC_OUT");
        foreach (var (name, arch) in Designs())
        foreach (var format in Formats)
        foreach (var single in new[] { false, true })
        {
            var r = IacExporter.Export(arch, new(format, single));
            Assert.NotEmpty(r.Files);
            if (root is null)
                continue;
            foreach (var f in r.Files)
            {
                var path = Path.Join(root, $"{format}-{name}{(single ? "-prueba" : "")}".ToLowerInvariant(), f.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, f.Content);
            }
        }
    }

    [Fact]
    public void Todo_servicio_tiene_decidido_como_se_exporta()
    {
        foreach (var d in ServiceCatalog.All)
            Assert.True(Emitters.Knows(d.Id), $"Falta decidir cómo se exporta «{d.Id}»: añádelo a Emitters.");
    }

    [Fact]
    public void Con_todo_declarado_solo_falta_lo_que_no_es_de_Azure()
    {
        foreach (var format in Formats)
        {
            var a = Everything(0);
            var left = IacExporter.Export(a, new(format)).Of(IacNoteKind.NotGenerated).Select(n => a.Find(n.ElementId)!.Service).Order();
            Assert.Equal(["agentService", "entraId", "externalApi", "internet", "mcpServer", "onPremises", "pod"], left);
        }
    }

    [Fact]
    public void El_mismo_diagrama_da_el_mismo_codigo()
    {
        foreach (var format in Formats)
            Assert.Equal(All(IacExporter.Export(Everything(0), new(format))), All(IacExporter.Export(Everything(0), new(format))));
    }

    [Fact]
    public void Exportar_no_cambia_el_diagrama()
    {
        var a = Everything(0);
        var before = ArchJson.Serialize(a);
        IacExporter.Export(a, new(IacFormat.Bicep));
        Assert.Equal(before, ArchJson.Serialize(a));
    }

    [Fact]
    public void El_texto_del_usuario_no_se_convierte_en_codigo()
    {
        foreach (var format in Formats)
        {
            var lines = Code(IacExporter.Export(Hostile(), new(format))).Split('\n').Select(l => l.TrimStart());
            // En los comentarios no hay nada que interpolar: basta con que ocupen una línea.
            var code = string.Join('\n', lines.Where(l => !l.StartsWith("//", StringComparison.Ordinal) && !l.StartsWith('#')));
            Assert.Contains("evil()", code);
            // Toda interpolación del usuario queda escapada: \\${ en Bicep y $${ en Terraform.
            for (var i = code.IndexOf("${evil", StringComparison.Ordinal); i >= 0; i = code.IndexOf("${evil", i + 1, StringComparison.Ordinal))
                Assert.Equal(format == IacFormat.Bicep ? '\\' : '$', code[i - 1]);
            if (format == IacFormat.Terraform)
                for (var i = code.IndexOf("%{ if", StringComparison.Ordinal); i >= 0; i = code.IndexOf("%{ if", i + 1, StringComparison.Ordinal))
                    Assert.Equal('%', code[i - 1]);
            Assert.DoesNotContain('\u0001', code);
            Assert.DoesNotContain('\u0002', code);
        }
    }

    [Fact]
    public void El_dato_que_falta_es_un_parametro_sin_valor()
    {
        var a = new Architecture();
        var g = Add(a, "resourceGroup", null, "rg");
        var v = Add(a, "vnet", g.Id, "red");
        var s = Add(a, "subnet", v.Id, "sub");
        Add(a, "vm", s.Id, "maquina", "os=linux");
        Add(a, "storage", g.Id, "datos");
        foreach (var format in Formats)
        {
            var r = IacExporter.Export(a, new(format));
            foreach (
                var p in new[]
                {
                    "location",
                    "red_vnet_address_space",
                    "sub_subnet_prefix",
                    "maquina_vm_sku",
                    "datos_storage_sku",
                    "ssh_public_key",
                    "linux_image",
                }
            )
                Assert.True(r.Params.Single(x => x.Name == p).Required, p);
            // Lo opcional no se rellena por su cuenta: se omite y se avisa.
            Assert.DoesNotContain("minimumTlsVersion", Code(r));
            Assert.DoesNotContain("min_tls_version", Code(r));
            Assert.Contains(r.Of(IacNoteKind.Undeclared), n => n.Element == "datos" && n.Text.Contains("TLS mínimo"));
        }
    }

    [Fact]
    public void Sin_sistema_operativo_la_maquina_queda_pendiente()
    {
        var a = Everything(0);
        a.Nodes.Single(n => n.Service == "vm").Props.Remove("os");
        foreach (var format in Formats)
            Assert.Contains(IacExporter.Export(a, new(format)).Of(IacNoteKind.NotGenerated), n => n.Text.Contains("sistema operativo"));
    }

    [Fact]
    public void Los_secretos_no_se_escriben()
    {
        foreach (var format in Formats)
        {
            var r = IacExporter.Export(Everything(1), new(format));
            var secrets = r.Params.Where(p => p.Secure).ToList();
            Assert.NotEmpty(secrets);
            Assert.All(secrets, p => Assert.True(p.Required));
            var values = r.Files.Single(f => f.Path is "main.bicepparam" or "terraform.tfvars.example").Content;
            foreach (var p in secrets)
                Assert.DoesNotContain(values.Split('\n'), l =>
                    l.StartsWith(p.Name + " =", StringComparison.Ordinal) || l.StartsWith($"param {p.Name} = '", StringComparison.Ordinal)
                );
        }
    }

    [Fact]
    public void Las_reglas_de_red_son_las_declaradas()
    {
        var bicep = Code(IacExporter.Export(Templates.HubSpoke(), new(IacFormat.Bicep)));
        var tf = Code(IacExporter.Export(Templates.HubSpoke(), new(IacFormat.Terraform)));
        Assert.Contains("sourceAddressPrefix: '192.168.0.0/16'", bicep);
        Assert.Matches("priority +: 4000|priority: 4000", bicep);
        Assert.Contains("nextHopIpAddress: '10.0.0.4'", bicep);
        Assert.Contains("disableBgpRoutePropagation: true", bicep);
        Assert.Contains("'*.microsoft.com'", bicep);
        Assert.Matches("source_address_prefix += \"192.168.0.0/16\"", tf);
        Assert.Matches("next_hop_in_ip_address += \"10.0.0.4\"", tf);
        Assert.Matches("bgp_route_propagation_enabled += false", tf);
        // Las de red van antes que las de aplicación, como evalúa el simulador.
        Assert.True(bicep.IndexOf("'NetworkRule'", StringComparison.Ordinal) < bicep.IndexOf("'ApplicationRule'", StringComparison.Ordinal));
        // Solo el hub comparte su gateway.
        Assert.Equal(2, tf.Split("allow_gateway_transit").Length - 1);
        Assert.Equal(2, tf.Split("use_remote_gateways").Length - 1);
    }

    [Fact]
    public void Varias_instancias_son_varias_maquinas_con_sus_roles()
    {
        var a = new Architecture();
        a.Meta.PrimaryRegion = "spaincentral";
        var g = Add(a, "resourceGroup", null, "rg");
        var v = Add(a, "vnet", g.Id, "red", "addressSpace=10.0.0.0/16");
        var s = Add(a, "subnet", v.Id, "sub", "prefix=10.0.0.0/24");
        var vm = Add(a, "vm", s.Id, "web", "os=linux", "sku=Standard_D2s_v5", "instances=3", "zones=3", "identity=system");
        var kv = Add(a, "keyVault", g.Id, "secretos", "sku=standard", "authorization=rbac");
        Join(a, LinkKind.Rbac, vm, kv, "role=Key Vault Secrets User");
        var tf = Code(IacExporter.Export(a, new(IacFormat.Terraform)));
        Assert.Equal(3, tf.Split("resource \"azurerm_linux_virtual_machine\"").Length - 1);
        Assert.Equal(3, tf.Split("resource \"azurerm_role_assignment\"").Length - 1);
        foreach (var z in new[] { "1", "2", "3" })
            Assert.Matches($"zone += \"{z}\"", tf);
    }

    [Fact]
    public void Lo_declarado_y_no_generado_se_avisa()
    {
        foreach (var format in Formats)
        {
            var r = IacExporter.Export(Templates.WebPaas(), new(format));
            string[] expected = ["Clave gestionada por el cliente", "Réplica en otra región", "Auditoría", "Rotación automática", "Flow logs", "db_datawriter"];
            foreach (var text in expected)
                Assert.Contains(r.Of(IacNoteKind.Partial), n => n.Text.Contains(text));
            Assert.Contains("## Declarado en el diagrama y no generado", r.Files.Single(f => f.Path == "PENDIENTE.md").Content);
        }
    }

    [Fact]
    public void La_version_de_prueba_no_toca_la_suscripcion()
    {
        foreach (var (_, arch) in Designs())
        {
            var bicep = Code(IacExporter.Export(arch, new(IacFormat.Bicep, SingleGroup: true)));
            Assert.DoesNotContain("targetScope = 'subscription'", bicep);
            Assert.DoesNotContain("Microsoft.Resources/resourceGroups@", bicep);
            Assert.DoesNotContain("Microsoft.Authorization/locks", bicep);
            var tf = Code(IacExporter.Export(arch, new(IacFormat.Terraform, SingleGroup: true)));
            Assert.DoesNotContain("resource \"azurerm_resource_group\"", tf);
            Assert.DoesNotContain("azurerm_management_lock", tf);
            Assert.DoesNotContain("_subscription_", tf);
            Assert.Contains("resource_provider_registrations = \"none\"", tf);
        }
    }

    [Fact]
    public void Un_diseno_a_medias_tambien_se_exporta()
    {
        Parallel.For(0, 300, i =>
        {
            var a = Piece(i);
            foreach (var format in Formats)
            {
                IacExporter.Export(a, new(format));
                IacExporter.Export(a, new(format, SingleGroup: true));
            }
        });
    }

    [Fact]
    public void Cada_container_app_comparte_el_entorno()
    {
        var a = new Architecture();
        var g = Add(a, "resourceGroup", null, "rg");
        var e = Add(a, "containerApps", g.Id, "entorno");
        var user = Add(a, "managedIdentity", g.Id, "id-app");
        foreach (var name in new[] { "web", "api" })
            Join(a, LinkKind.Association, user, Add(a, "containerApp", e.Id, name, "exposure=" + (name == "web" ? "external" : "internal"), "identity=user"));
        var bicep = Code(IacExporter.Export(a, new(IacFormat.Bicep)));
        Assert.Equal(2, bicep.Split("Microsoft.App/managedEnvironments@").Length);
        Assert.Equal(3, bicep.Split("Microsoft.App/containerApps@").Length);
        var tf = Code(IacExporter.Export(a, new(IacFormat.Terraform)));
        Assert.Equal(2, tf.Split("\"azurerm_container_app_environment\"").Length);
        Assert.Equal(3, tf.Split("resource \"azurerm_container_app\"").Length);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void La_identidad_de_un_pod_es_una_credencial_federada(string workload, bool expected)
    {
        var a = new Architecture();
        var g = Add(a, "resourceGroup", null, "rg");
        var s = Add(a, "subnet", Add(a, "vnet", g.Id, "red").Id, "sub");
        var pod = Add(a, "pod", Add(a, "aks", s.Id, "cluster", "workloadIdentity=" + workload).Id, "tienda", "namespace=web", "serviceAccount=tienda");
        Join(a, LinkKind.Association, pod, Add(a, "managedIdentity", g.Id, "id-tienda"));
        foreach (var format in Formats)
        {
            var code = Code(IacExporter.Export(a, new(format)));
            Assert.Equal(expected, code.Contains("system:serviceaccount:web:tienda"));
        }
    }
}
