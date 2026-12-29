using System.Globalization;
using ArchSimulator.Core.Model;
using static ArchSimulator.Core.Iac.V;

namespace ArchSimulator.Core.Iac;

internal static partial class Emitters
{
    private static bool? Linux(IacContext c, Node n)
    {
        if (c.Get(n, "os") is { } os)
            return os == "linux";
        Skip(c, n, "Falta el sistema operativo: cambia el tipo de recurso. Indícalo en sus propiedades y vuelve a exportar.");
        return null;
    }

    private static (Expr User, Expr Secret) Admin(IacContext c, bool linux) =>
        (
            c.Param(new("admin_username", "Usuario administrador de las máquinas.")),
            linux
                ? c.Param(new("ssh_public_key", "Clave pública SSH para las máquinas Linux."))
                : c.Param(new("windows_admin_password", "Contraseña del administrador de las máquinas Windows.") { Secure = true })
        );

    /// <summary>Imagen como «publicador:oferta:sku:versión», igual que en la CLI de Azure.</summary>
    private static object Image(IacContext c, bool linux)
    {
        var p = c.Param(
            new(linux ? "linux_image" : "windows_image", $"Imagen de las máquinas {(linux ? "Linux" : "Windows")}, con la forma publicador:oferta:sku:versión.")
        );
        Expr Part(int i) =>
            p with
            {
                Code = c.Bicep
                    ? $"split({p.Code}, ':')[{i.ToString(CultureInfo.InvariantCulture)}]"
                    : $"split(\":\", {p.Code})[{i.ToString(CultureInfo.InvariantCulture)}]",
            };
        (string, object?)[] parts = [("publisher", Part(0)), ("offer", Part(1)), ("sku", Part(2)), ("version", Part(3))];
        return c.Bicep ? O(parts) : B(parts);
    }

    private static Expr DiskType(IacContext c, Node n) =>
        c.NodeParam(n, "os_disk_type", "tipo de disco del sistema.", "Standard_LRS", "StandardSSD_LRS", "StandardSSD_ZRS", "Premium_LRS", "Premium_ZRS");

    private static string Short(Node n, int max)
    {
        var s = string.Concat(n.Name.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-')).Trim('-');
        return s.Length == 0 ? "vm"
            : s.Length > max ? s[..max].TrimEnd('-')
            : s;
    }

    private static Obj LinuxProfile(Expr user, Expr key, Obj? patch) =>
        O(
            ("disablePasswordAuthentication", true),
            ("ssh", O(("publicKeys", A(O(("path", user with { Code = $"'/home/${{{user.Code}}}/.ssh/authorized_keys'", Inner = null }), ("keyData", key)))))),
            ("patchSettings", patch)
        );

    private static void Vm(IacContext c, Node n)
    {
        if (SubnetOf(c, n) is not { } subnet || Linux(c, n) is not { } linux)
            return;
        c.Ignore(n, "instances");
        var size = c.Need(n, "sku", "tamaño, por ejemplo Standard_D4s_v5.");
        var zones = c.Int(n, "zones");
        var zone = n.Get("\u0001zone") ?? (zones > 0 ? "1" : null);
        if (zones > 1 && !(int.TryParse(n.Get("instances"), out var copies) && copies > 1))
            c.Partial(n, "Una sola máquina ocupa una sola zona. Declara más instancias para repartirlas.");
        var ip = c.Get(n, "ip");
        var pip = c.Flag(n, "publicIp") == true ? Pip(c, n, "pip", zone is null ? null : A(zone)) : null;
        var forwarding = c.Flag(n, "ipForwarding");
        var encryption = c.Flag(n, "diskEncryption");
        bool? trusted = c.Flag(n, "trustedLaunch") == true ? true : null;
        var auto = c.Get(n, "patching") is { } p ? p == "automatic" : (bool?)null;
        var identity = IdentityOf(c, n);
        var (user, secret) = Admin(c, linux);
        var disk = DiskType(c, n);
        var image = Image(c, linux);
        var pools = Pools(c, n, "loadBalancer");
        var mode =
            auto is null ? null
            : auto.Value ? "AutomaticByPlatform"
            : linux ? "ImageDefault"
            : "Manual";
        c.Ignore(n, "listenPorts");
        if (c.Bicep)
        {
            var nic = c.Arm(
                n,
                "nic",
                "Microsoft.Network/networkInterfaces" + Net,
                c.Name(n, "nic"),
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("enableIPForwarding", forwarding),
                            (
                                "ipConfigurations",
                                A(
                                    O(
                                        ("name", "principal"),
                                        (
                                            "properties",
                                            O(
                                                ("subnet", O(("id", c.Id(subnet)))),
                                                ("privateIPAllocationMethod", ip is null ? "Dynamic" : "Static"),
                                                ("privateIPAddress", ip),
                                                ("publicIPAddress", pip is null ? null : O(("id", c.Id(pip)))),
                                                ("loadBalancerBackendAddressPools", pools)
                                            )
                                        )
                                    )
                                )
                            )
                        )
                    )
                )
            );
            var patch = mode is null ? null : O(("patchMode", mode));
            c.Arm(
                n,
                null,
                "Microsoft.Compute/virtualMachines@2024-11-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("zones", zone is null ? null : A(zone)),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            ("hardwareProfile", O(("vmSize", size))),
                            (
                                "storageProfile",
                                O(
                                    ("imageReference", image),
                                    ("osDisk", O(("createOption", "FromImage"), ("caching", "ReadWrite"), ("managedDisk", O(("storageAccountType", disk)))))
                                )
                            ),
                            (
                                "osProfile",
                                O(
                                    ("computerName", Short(n, linux ? 63 : 15)),
                                    ("adminUsername", user),
                                    ("adminPassword", linux ? null : secret),
                                    ("linuxConfiguration", linux ? LinuxProfile(user, secret, patch) : null),
                                    ("windowsConfiguration", linux || patch is null ? null : O(("enableAutomaticUpdates", auto), ("patchSettings", patch)))
                                )
                            ),
                            ("networkProfile", O(("networkInterfaces", A(O(("id", c.Id(nic))))))),
                            ("securityProfile", SecurityArm(encryption, trusted))
                        )
                    )
                )
            );
            return;
        }
        var tfNic = c.Tf(
            n,
            "nic",
            "azurerm_network_interface",
            c.Base(n, c.Name(n, "nic"))
                .Add("ip_forwarding_enabled", forwarding)
                .Add(
                    "ip_configuration",
                    B(
                        ("name", "principal"),
                        ("subnet_id", c.Id(subnet)),
                        ("private_ip_address_allocation", ip is null ? "Dynamic" : "Static"),
                        ("private_ip_address", ip),
                        ("public_ip_address_id", pip is null ? null : c.Id(pip))
                    )
                )
        );
        foreach (var (pool, i) in (pools ?? []).Select((x, i) => (x, i)))
            c.Tf(
                n,
                $"pool_{(i + 1).ToString(CultureInfo.InvariantCulture)}",
                "azurerm_network_interface_backend_address_pool_association",
                O(("network_interface_id", c.Id(tfNic)), ("ip_configuration_name", "principal"), ("backend_address_pool_id", pool))
            );
        c.Tf(
            n,
            null,
            linux ? "azurerm_linux_virtual_machine" : "azurerm_windows_virtual_machine",
            c.Base(n)
                .Add("size", size)
                .Add("zone", zone)
                .Add("computer_name", Short(n, linux ? 63 : 15))
                .Add("network_interface_ids", A(c.Id(tfNic)))
                .Add("admin_username", user)
                .Add("admin_password", linux ? null : secret)
                .Add("encryption_at_host_enabled", encryption)
                .Add("secure_boot_enabled", trusted)
                .Add("vtpm_enabled", trusted)
                .Add("patch_mode", mode)
                .Add("identity", identity)
                .Add("admin_ssh_key", linux ? B(("username", user), ("public_key", secret)) : null)
                .Add("os_disk", B(("caching", "ReadWrite"), ("storage_account_type", disk)))
                .Add("source_image_reference", image)
        );
    }

    private static Obj? SecurityArm(bool? encryption, bool? trusted) =>
        Opt(
            ("encryptionAtHost", encryption),
            ("securityType", trusted == true ? "TrustedLaunch" : null),
            ("uefiSettings", trusted == true ? O(("secureBootEnabled", true), ("vTpmEnabled", true)) : null)
        );

    private static void Vmss(IacContext c, Node n)
    {
        if (SubnetOf(c, n) is not { } subnet || Linux(c, n) is not { } linux)
            return;
        var size = c.Need(n, "sku", "tamaño, por ejemplo Standard_D4s_v5.");
        var zones = c.Zones(n, "zones");
        var count = c.NeedInt(n, "instances", "número de instancias.");
        var encryption = c.Flag(n, "diskEncryption");
        var mode = c.Get(n, "patching") is { } p
            ? p == "automatic"
                ? "Automatic"
                : "Manual"
            : null;
        var isPublic = c.Flag(n, "publicIp") == true;
        var identity = IdentityOf(c, n);
        var (user, secret) = Admin(c, linux);
        var image = Image(c, linux);
        var disk = DiskType(c, n);
        var lb = Pools(c, n, "loadBalancer");
        var agw = Pools(c, n, "applicationGateway");
        if (c.Get(n, "ip") is not null)
            c.Partial(n, "Las máquinas de un conjunto reciben su IP de la subnet: no se puede fijar.");
        c.Ignore(n, "listenPorts", "ip");
        string set;
        if (c.Bicep)
            set = c.Arm(
                n,
                null,
                "Microsoft.Compute/virtualMachineScaleSets@2024-11-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("zones", zones),
                    ("sku", O(("name", size), ("tier", "Standard"), ("capacity", count))),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            ("orchestrationMode", "Uniform"),
                            ("upgradePolicy", O(("mode", mode ?? (object)UpgradeMode(c, n)))),
                            (
                                "virtualMachineProfile",
                                O(
                                    (
                                        "storageProfile",
                                        O(
                                            ("imageReference", image),
                                            (
                                                "osDisk",
                                                O(("createOption", "FromImage"), ("caching", "ReadWrite"), ("managedDisk", O(("storageAccountType", disk))))
                                            )
                                        )
                                    ),
                                    (
                                        "osProfile",
                                        O(
                                            ("computerNamePrefix", Short(n, 9)),
                                            ("adminUsername", user),
                                            ("adminPassword", linux ? null : secret),
                                            ("linuxConfiguration", linux ? LinuxProfile(user, secret, null) : null)
                                        )
                                    ),
                                    ("securityProfile", SecurityArm(encryption, null)),
                                    (
                                        "networkProfile",
                                        O(
                                            (
                                                "networkInterfaceConfigurations",
                                                A(
                                                    O(
                                                        ("name", "principal"),
                                                        (
                                                            "properties",
                                                            O(
                                                                ("primary", true),
                                                                (
                                                                    "ipConfigurations",
                                                                    A(
                                                                        O(
                                                                            ("name", "principal"),
                                                                            (
                                                                                "properties",
                                                                                O(
                                                                                    ("subnet", O(("id", c.Id(subnet)))),
                                                                                    ("publicIPAddressConfiguration", isPublic ? O(("name", "publica")) : null),
                                                                                    ("loadBalancerBackendAddressPools", lb),
                                                                                    ("applicationGatewayBackendAddressPools", agw)
                                                                                )
                                                                            )
                                                                        )
                                                                    )
                                                                )
                                                            )
                                                        )
                                                    )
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
        else
            set = c.Tf(
                n,
                null,
                linux ? "azurerm_linux_virtual_machine_scale_set" : "azurerm_windows_virtual_machine_scale_set",
                c.Base(n)
                    .Add("sku", size)
                    .Add("instances", count)
                    .Add("zones", zones)
                    .Add("computer_name_prefix", Short(n, 9))
                    .Add("admin_username", user)
                    .Add("admin_password", linux ? null : secret)
                    .Add("upgrade_mode", mode ?? (object)UpgradeMode(c, n))
                    .Add("encryption_at_host_enabled", encryption)
                    .Add("identity", identity)
                    .Add("admin_ssh_key", linux ? B(("username", user), ("public_key", secret)) : null)
                    .Add("os_disk", B(("caching", "ReadWrite"), ("storage_account_type", disk)))
                    .Add("source_image_reference", image)
                    .Add(
                        "network_interface",
                        B(
                            ("name", "principal"),
                            ("primary", true),
                            (
                                "ip_configuration",
                                B(
                                    ("name", "principal"),
                                    ("primary", true),
                                    ("subnet_id", c.Id(subnet)),
                                    ("load_balancer_backend_address_pool_ids", lb),
                                    ("application_gateway_backend_address_pool_ids", agw),
                                    ("public_ip_address", isPublic ? B(("name", "publica")) : null)
                                )
                            )
                        )
                    )
            );
        if (c.Flag(n, "autoscale") == true)
            Autoscale(c, n, set, count);
    }

    private static Expr UpgradeMode(IacContext c, Node n) => c.NodeParam(n, "patching", "cómo se actualizan las instancias.", "Automatic", "Manual");

    private static void Autoscale(IacContext c, Node n, string set, object min)
    {
        var max = c.Number(n, "max_instances", "número máximo de instancias.");
        var high = c.Number(n, "scale_out_cpu", "porcentaje de CPU a partir del cual se añade una instancia.");
        var low = c.Number(n, "scale_in_cpu", "porcentaje de CPU por debajo del cual se quita una instancia.");
        var name = c.Name(n, "autoscale");
        if (c.Bicep)
        {
            Obj Rule(bool grow) =>
                O(
                    (
                        "metricTrigger",
                        O(
                            ("metricName", "Percentage CPU"),
                            ("metricResourceUri", c.Id(set)),
                            ("operator", grow ? "GreaterThan" : "LessThan"),
                            ("statistic", "Average"),
                            ("threshold", grow ? high : low),
                            ("timeAggregation", "Average"),
                            ("timeGrain", "PT1M"),
                            ("timeWindow", "PT5M")
                        )
                    ),
                    ("scaleAction", O(("cooldown", "PT5M"), ("direction", grow ? "Increase" : "Decrease"), ("type", "ChangeCount"), ("value", "1")))
                );
            var text = min is int i ? (object)i.ToString(CultureInfo.InvariantCulture) : c.Call("string", min);
            c.Arm(
                n,
                "autoscale",
                "Microsoft.Insights/autoscaleSettings@2022-10-01",
                name,
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("enabled", true),
                            ("targetResourceUri", c.Id(set)),
                            (
                                "profiles",
                                A(
                                    O(
                                        ("name", "cpu"),
                                        ("capacity", O(("default", text), ("minimum", text), ("maximum", c.Call("string", max)))),
                                        ("rules", A(Rule(true), Rule(false)))
                                    )
                                )
                            )
                        )
                    )
                )
            );
            return;
        }
        Obj TfRule(bool grow) =>
            O(
                (
                    "metric_trigger",
                    B(
                        ("metric_name", "Percentage CPU"),
                        ("metric_resource_id", c.Id(set)),
                        ("operator", grow ? "GreaterThan" : "LessThan"),
                        ("statistic", "Average"),
                        ("threshold", grow ? high : low),
                        ("time_aggregation", "Average"),
                        ("time_grain", "PT1M"),
                        ("time_window", "PT5M")
                    )
                ),
                ("scale_action", B(("cooldown", "PT5M"), ("direction", grow ? "Increase" : "Decrease"), ("type", "ChangeCount"), ("value", 1)))
            );
        c.Tf(
            n,
            "autoscale",
            "azurerm_monitor_autoscale_setting",
            c.Base(n, name)
                .Add("target_resource_id", c.Id(set))
                .Add(
                    "profile",
                    B(
                        ("name", "cpu"),
                        ("capacity", B(("default", min), ("minimum", min), ("maximum", max))),
                        ("rule", new Blocks([TfRule(true), TfRule(false)]))
                    )
                )
        );
    }

    private static void Aks(IacContext c, Node n)
    {
        if (SubnetOf(c, n) is not { } subnet)
            return;
        var tier = c.Get(n, "sku");
        var zones = c.Zones(n, "zones");
        var count = c.NeedInt(n, "instances", "nodos del grupo de sistema.");
        var auto = c.Flag(n, "autoscale");
        var max = auto == true ? c.Number(n, "max_instances", "número máximo de nodos.") : null;
        var size = c.NodeParam(n, "node_size", "tamaño de los nodos, por ejemplo Standard_D4ds_v5.");
        var isPrivate = c.Flag(n, "privateCluster");
        var plugin = c.Get(n, "networkPlugin");
        var policy = c.Get(n, "networkPolicy");
        var workload = c.Flag(n, "workloadIdentity");
        var local = LocalAuth(c, n);
        var addon = c.Flag(n, "policyAddon");
        var identity = IdentityOf(c, n, always: true, single: true);
        c.Ignore(n, "publicIp", "ip");
        Expr? logs = null;
        if (c.Flag(n, "defenderEnabled") == true)
        {
            var workspace = c.Ix.Linked(n, LinkKind.Diagnostics, "logAnalytics").FirstOrDefault() ?? c.Ix.Of("logAnalytics").FirstOrDefault();
            logs = c.Has(workspace) ? c.Id(workspace!) : c.NodeParam(n, "defender_workspace_id", "área de Log Analytics para Defender for Containers.");
        }
        var dns = c.Name(n) is string ? Short(n, 40).ToLowerInvariant() : "aks";
        var azure = plugin is "cni" or "cni-overlay" ? "azure" : plugin;
        var overlay = plugin == "cni-overlay" ? "overlay" : null;
        if (policy is not null && plugin is null)
        {
            c.Partial(n, "La network policy necesita que se declare el plugin de red.");
            policy = null;
        }
        if (local == false)
            c.Partial(
                n,
                "Sin cuentas locales, el acceso usa roles de Azure. Asigna «Azure Kubernetes Service RBAC Cluster Admin» a quien administre el clúster."
            );
        if (c.Bicep)
        {
            c.Arm(
                n,
                null,
                "Microsoft.ContainerService/managedClusters@2025-05-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("sku", tier is null ? null : O(("name", "Base"), ("tier", tier))),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            ("dnsPrefix", dns),
                            ("supportPlan", tier == "Premium" ? "AKSLongTermSupport" : null),
                            (
                                "agentPoolProfiles",
                                A(
                                    O(
                                        ("name", "sistema"),
                                        ("mode", "System"),
                                        ("osType", "Linux"),
                                        ("vmSize", size),
                                        ("count", count),
                                        ("enableAutoScaling", auto),
                                        ("minCount", auto == true ? count : null),
                                        ("maxCount", max),
                                        ("availabilityZones", zones),
                                        ("vnetSubnetID", c.Id(subnet))
                                    )
                                )
                            ),
                            (
                                "networkProfile",
                                plugin is null
                                    ? null
                                    : O(
                                        ("networkPlugin", azure),
                                        ("networkPluginMode", overlay),
                                        ("networkPolicy", policy),
                                        ("networkDataplane", policy == "cilium" ? "cilium" : null)
                                    )
                            ),
                            ("apiServerAccessProfile", isPrivate is null ? null : O(("enablePrivateCluster", isPrivate))),
                            ("disableLocalAccounts", Not(local)),
                            ("aadProfile", local == false ? O(("managed", true), ("enableAzureRBAC", true)) : null),
                            ("oidcIssuerProfile", workload is null ? null : O(("enabled", workload))),
                            (
                                "securityProfile",
                                Opt(
                                    ("workloadIdentity", workload is null ? null : O(("enabled", workload))),
                                    (
                                        "defender",
                                        logs is null ? null : O(("logAnalyticsWorkspaceResourceId", logs), ("securityMonitoring", O(("enabled", true))))
                                    )
                                )
                            ),
                            ("addonProfiles", addon is null ? null : O(("azurepolicy", O(("enabled", addon)))))
                        )
                    )
                )
            );
            return;
        }
        c.Tf(
            n,
            null,
            "azurerm_kubernetes_cluster",
            c.Base(n)
                .Add("dns_prefix", dns)
                .Add("sku_tier", tier)
                .Add("support_plan", tier == "Premium" ? "AKSLongTermSupport" : null)
                .Add("private_cluster_enabled", isPrivate)
                .Add("local_account_disabled", Not(local))
                .Add("workload_identity_enabled", workload)
                .Add("oidc_issuer_enabled", workload)
                .Add("azure_policy_enabled", addon)
                .Add("identity", identity)
                .Add("node_provisioning_profile", B(("mode", "Manual")))
                .Add(
                    "default_node_pool",
                    B(
                        ("name", "sistema"),
                        ("vm_size", size),
                        ("node_count", count),
                        ("auto_scaling_enabled", auto),
                        ("min_count", auto == true ? count : null),
                        ("max_count", max),
                        ("zones", zones),
                        ("vnet_subnet_id", c.Id(subnet))
                    )
                )
                .Add(
                    "network_profile",
                    plugin is null
                        ? null
                        : B(
                            ("network_plugin", azure),
                            ("network_plugin_mode", overlay),
                            ("network_policy", policy == "none" ? null : policy),
                            ("network_data_plane", policy == "cilium" ? "cilium" : null)
                        )
                )
                .Add(
                    "azure_active_directory_role_based_access_control",
                    local == false ? B(("azure_rbac_enabled", true), ("tenant_id", IacContext.Raw("data.azurerm_client_config.actual.tenant_id"))) : null
                )
                .Add("microsoft_defender", logs is null ? null : B(("log_analytics_workspace_id", logs)))
        );
    }

    /// <summary>Application Insights conectado por un enlace de diagnóstico.</summary>
    private static Expr? InsightsOf(IacContext c, Node n)
    {
        if (
            c.Ix.LinksOf(n, LinkKind.Diagnostics).FirstOrDefault(l => l.From == n.Id && c.Ix.Node(l.To) is { Service: "appInsights" } a && c.Has(a))
            is not { } link
        )
            return null;
        c.Done(link);
        return c.P(c.Sym(c.Ix.Node(link.To)!), "properties.ConnectionString", "connection_string");
    }

    /// <summary>Reglas de acceso de App Service y Functions.</summary>
    private static object? SiteRules(IacContext c, (List<Node> Subnets, List<object> Ips)? net)
    {
        if (net is not { } x)
            return null;
        var priority = 100;
        var rules = new List<Obj>();
        foreach (var s in x.Subnets)
            rules.Add(
                c.Bicep
                    ? O(("name", $"red-{priority}"), ("priority", priority), ("action", "Allow"), ("vnetSubnetResourceId", c.Id(s)))
                    : O(("name", $"red-{priority}"), ("priority", priority), ("action", "Allow"), ("virtual_network_subnet_id", c.Id(s)))
            );
        foreach (var ip in x.Ips)
        {
            priority += 1;
            object range = ip is string t
                ? t.Contains('/')
                    ? t
                    : t + "/32"
                : c.Cat(ip, "/32");
            rules.Add(
                c.Bicep
                    ? O(("name", $"ip-{priority}"), ("priority", priority), ("action", "Allow"), ("ipAddress", range))
                    : O(("name", $"ip-{priority}"), ("priority", priority), ("action", "Allow"), ("ip_address", range))
            );
        }
        return c.Bicep ? OptA(rules) : Many(rules);
    }

    private static bool? RouteAll(IacContext c, Node n) =>
        c.Ix.LinksOf(n, LinkKind.VnetIntegration).FirstOrDefault()?.Get("routeAll") is { } v ? v == "true" : null;

    private static void AppService(IacContext c, Node n)
    {
        if (Linux(c, n) is not { } linux)
            return;
        var sku = c.Need(n, "sku", "plan, por ejemplo P1v4.");
        var zones = c.Flag(n, "zoneRedundant");
        var count = c.Int(n, "instances");
        if (zones == true && count is null or < 2)
            c.Partial(n, "La redundancia de zona necesita al menos dos instancias.");
        var auto = c.Flag(n, "autoscale");
        var max = auto == true ? c.Number(n, "max_instances", "número máximo de instancias del plan.") : null;
        var access = Public(c, n);
        var net = Selected(c, n);
        var tls = c.Get(n, "minTls");
        var https = c.Flag(n, "httpsOnly");
        var basic = c.Flag(n, "basicAuthPublishing");
        var health = c.Flag(n, "healthCheck") == true ? c.NodeParam(n, "health_path", "ruta de la comprobación de estado, por ejemplo /health.") : null;
        var routeAll = RouteAll(c, n);
        var subnet = OptionalSubnet(c, n);
        var identity = IdentityOf(c, n);
        var insights = InsightsOf(c, n);
        var slots = c.Flag(n, "deploymentSlots") == true;
        c.Partial(n, "El lenguaje y la versión de la aplicación no están en el diagrama: configúralos al publicar.");
        if (c.Bicep)
        {
            var plan = c.Arm(
                n,
                "plan",
                "Microsoft.Web/serverfarms@2024-11-01",
                c.Name(n, "asp", 40),
                O(
                    ("location", c.Loc(n)),
                    ("kind", linux ? "linux" : null),
                    ("sku", O(("name", sku), ("capacity", count))),
                    ("properties", O(("reserved", linux), ("zoneRedundant", zones), ("elasticScaleEnabled", auto), ("maximumElasticWorkerCount", max)))
                )
            );
            Obj Site() =>
                O(
                    ("location", c.Loc(n)),
                    ("kind", linux ? "app,linux" : "app"),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            ("serverFarmId", c.Id(plan)),
                            ("httpsOnly", https),
                            ("publicNetworkAccess", EnabledText(access)),
                            ("virtualNetworkSubnetId", subnet is null ? null : c.Id(subnet)),
                            (
                                "siteConfig",
                                Opt(
                                    ("minTlsVersion", tls),
                                    ("healthCheckPath", health),
                                    ("vnetRouteAllEnabled", routeAll),
                                    ("ipSecurityRestrictionsDefaultAction", net is null ? null : "Deny"),
                                    ("ipSecurityRestrictions", SiteRules(c, net)),
                                    ("appSettings", insights is null ? null : A(O(("name", "APPLICATIONINSIGHTS_CONNECTION_STRING"), ("value", insights))))
                                )
                            )
                        )
                    )
                );
            c.Arm(n, null, "Microsoft.Web/sites@2024-11-01", c.Name(n), Site());
            if (slots)
                c.Arm(n, "slot", "Microsoft.Web/sites/slots@2024-11-01", "staging", Site(), parent: c.Sym(n));
            if (basic is not null)
                foreach (var kind in new[] { "scm", "ftp" })
                    c.Arm(
                        n,
                        kind,
                        "Microsoft.Web/sites/basicPublishingCredentialsPolicies@2024-11-01",
                        kind,
                        O(("properties", O(("allow", basic)))),
                        parent: c.Sym(n)
                    );
            return;
        }
        var tfPlan = c.Tf(
            n,
            "plan",
            "azurerm_service_plan",
            c.Base(n, c.Name(n, "asp", 40))
                .Add("os_type", linux ? "Linux" : "Windows")
                .Add("sku_name", sku)
                .Add("worker_count", count)
                .Add("zone_balancing_enabled", zones)
                .Add("premium_plan_auto_scale_enabled", auto)
                .Add("maximum_elastic_worker_count", max)
        );
        Obj Common(Obj o) =>
            o.Add("https_only", https)
                .Add("public_network_access_enabled", access)
                .Add("virtual_network_subnet_id", subnet is null ? null : c.Id(subnet))
                .Add("webdeploy_publish_basic_authentication_enabled", basic)
                .Add("ftp_publish_basic_authentication_enabled", basic)
                .Add("app_settings", insights is null ? null : O(("APPLICATIONINSIGHTS_CONNECTION_STRING", insights)))
                .Add("identity", identity)
                .Add(
                    "site_config",
                    B(
                        ("minimum_tls_version", tls),
                        ("health_check_path", health),
                        ("health_check_eviction_time_in_min", health is null ? null : 10),
                        ("vnet_route_all_enabled", routeAll),
                        ("ip_restriction_default_action", net is null ? null : "Deny"),
                        ("ip_restriction", SiteRules(c, net))
                    )
                );
        c.Tf(n, null, linux ? "azurerm_linux_web_app" : "azurerm_windows_web_app", Common(c.Base(n).Add("service_plan_id", c.Id(tfPlan))));
        if (slots)
            c.Tf(n, "slot", linux ? "azurerm_linux_web_app_slot" : "azurerm_windows_web_app_slot", Common(O(("name", "staging"), ("app_service_id", c.Id(n)))));
    }

    private static void FunctionApp(IacContext c, Node n)
    {
        if (Linux(c, n) is not { } linux)
            return;
        var kind = c.Get(n, "sku");
        if (kind is null)
        {
            Skip(c, n, "Falta el plan de Functions: cambia el tipo de recurso. Indícalo en sus propiedades y vuelve a exportar.");
            return;
        }
        var flex = kind == "FlexConsumption";
        if (flex && !linux)
        {
            Skip(c, n, "El plan Flex Consumption solo existe en Linux.");
            return;
        }
        object sku = kind switch
        {
            "FlexConsumption" => "FC1",
            "Consumption" => "Y1",
            "Premium" => c.NodeParam(n, "plan_sku", "tamaño del plan Premium.", "EP1", "EP2", "EP3"),
            _ => c.NodeParam(n, "plan_sku", "tamaño del plan dedicado, por ejemplo P1v4."),
        };
        var zones = c.Flag(n, "zoneRedundant");
        var access = Public(c, n);
        var net = Selected(c, n);
        var tls = c.Get(n, "minTls");
        var https = c.Flag(n, "httpsOnly");
        var routeAll = RouteAll(c, n);
        var subnet = OptionalSubnet(c, n);
        if (subnet is not null && kind == "Consumption")
        {
            c.Partial(n, "El plan Consumption no admite integración con VNet.");
            subnet = null;
        }
        var identity = IdentityOf(c, n);
        var insights = InsightsOf(c, n);
        if (identity is null)
            c.Partial(n, "Functions guarda su estado en una cuenta de almacenamiento. Sin managed identity no podrá acceder a ella.");
        var account = Targets(c, n).Select(t => t.To).FirstOrDefault(t => t.Service == "storage" && c.Has(t));
        object accountName = account is not null
            ? c.P(c.Sym(account), "name", "name")
            : c.NodeParam(n, "storage_account_name", "cuenta de almacenamiento que usa Functions.");
        c.Partial(n, "Da a su identidad el rol «Storage Blob Data Owner» en la cuenta de almacenamiento que usa Functions.");
        Expr? container = null,
            runtime = null,
            version = null;
        if (flex)
        {
            container = c.NodeParam(n, "deployment_container_url", "URL del contenedor de blobs donde se publica el código.");
            runtime = c.NodeParam(n, "runtime_name", "entorno de ejecución.", "dotnet-isolated", "node", "python", "java", "powershell", "custom");
            version = c.NodeParam(n, "runtime_version", "versión del entorno de ejecución.");
        }
        else
            c.Partial(n, "El lenguaje y la versión de las funciones no están en el diagrama: configúralos al publicar.");
        if (c.Bicep)
        {
            var plan = c.Arm(
                n,
                "plan",
                "Microsoft.Web/serverfarms@2024-11-01",
                c.Name(n, "asp", 40),
                O(
                    ("location", c.Loc(n)),
                    ("kind", linux ? "linux" : null),
                    (
                        "sku",
                        O(
                            ("name", sku),
                            (
                                "tier",
                                flex ? "FlexConsumption"
                                : kind == "Consumption" ? "Dynamic"
                                : null
                            )
                        )
                    ),
                    ("properties", O(("reserved", linux), ("zoneRedundant", zones)))
                )
            );
            var settings = new List<Obj> { O(("name", "AzureWebJobsStorage__accountName"), ("value", accountName)) };
            if (!flex)
                settings.Add(O(("name", "FUNCTIONS_EXTENSION_VERSION"), ("value", "~4")));
            if (insights is not null)
                settings.Add(O(("name", "APPLICATIONINSIGHTS_CONNECTION_STRING"), ("value", insights)));
            c.Arm(
                n,
                null,
                "Microsoft.Web/sites@2024-11-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("kind", linux ? "functionapp,linux" : "functionapp"),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            ("serverFarmId", c.Id(plan)),
                            ("httpsOnly", https),
                            ("publicNetworkAccess", EnabledText(access)),
                            ("virtualNetworkSubnetId", subnet is null ? null : c.Id(subnet)),
                            (
                                "siteConfig",
                                O(
                                    ("minTlsVersion", tls),
                                    ("vnetRouteAllEnabled", flex ? null : routeAll),
                                    ("ipSecurityRestrictionsDefaultAction", net is null ? null : "Deny"),
                                    ("ipSecurityRestrictions", SiteRules(c, net)),
                                    ("appSettings", settings.ToArray())
                                )
                            ),
                            (
                                "functionAppConfig",
                                flex
                                    ? O(
                                        ("deployment", O(("storage", O(("type", "blobContainer"), ("value", container), ("authentication", FlexAuth(c, n)))))),
                                        // Los valores predeterminados de Azure, que la API obliga a escribir.
                                        ("scaleAndConcurrency", O(("instanceMemoryMB", 2048), ("maximumInstanceCount", 100))),
                                        ("runtime", O(("name", runtime), ("version", version)))
                                    )
                                    : null
                            )
                        )
                    )
                )
            );
            return;
        }
        var tfPlan = c.Tf(
            n,
            "plan",
            "azurerm_service_plan",
            c.Base(n, c.Name(n, "asp", 40)).Add("os_type", linux ? "Linux" : "Windows").Add("sku_name", sku).Add("zone_balancing_enabled", flex ? null : zones)
        );
        if (flex && zones == true)
            c.Partial(n, "AzureRM todavía no permite activar la redundancia de zona en Flex Consumption: actívala después.");
        var app = c.Base(n)
            .Add("service_plan_id", c.Id(tfPlan))
            .Add("https_only", https)
            .Add("public_network_access_enabled", access)
            .Add("virtual_network_subnet_id", subnet is null ? null : c.Id(subnet))
            .Add("identity", identity)
            .Add(
                "site_config",
                B(
                    ("minimum_tls_version", tls),
                    ("vnet_route_all_enabled", flex ? null : routeAll),
                    ("application_insights_connection_string", insights),
                    ("ip_restriction_default_action", net is null ? null : "Deny"),
                    ("ip_restriction", SiteRules(c, net))
                )
            );
        if (flex)
        {
            var user = UserIdentity(c, n);
            c.Tf(
                n,
                null,
                "azurerm_function_app_flex_consumption",
                app.Add("storage_container_type", "blobContainer")
                    .Add("storage_container_endpoint", container)
                    .Add("storage_authentication_type", user is null ? "SystemAssignedIdentity" : "UserAssignedIdentity")
                    .Add("storage_user_assigned_identity_id", user)
                    .Add("runtime_name", runtime)
                    .Add("runtime_version", version)
                    .Add("app_settings", O(("AzureWebJobsStorage__accountName", accountName)))
            );
        }
        else
            c.Tf(
                n,
                null,
                linux ? "azurerm_linux_function_app" : "azurerm_windows_function_app",
                app.Add("storage_account_name", accountName).Add("storage_uses_managed_identity", true)
            );
    }

    /// <summary>Identidad de usuario conectada, solo si el elemento no tiene la de sistema.</summary>
    private static Expr? UserIdentity(IacContext c, Node n) =>
        c.Get(n, "identity") == "user" && c.Ix.Linked(n, LinkKind.Association, "managedIdentity").FirstOrDefault(c.Has) is { } m ? c.Id(m) : null;

    private static Obj FlexAuth(IacContext c, Node n) =>
        UserIdentity(c, n) is { } id ? O(("type", "UserAssignedIdentity"), ("userAssignedIdentityResourceId", id)) : O(("type", "SystemAssignedIdentity"));

    private static void ContainerApps(IacContext c, Node n)
    {
        var zones = c.Flag(n, "zoneRedundant");
        var access = c.Get(n, "publicNetworkAccess");
        if (access == "selected")
            c.Partial(n, "Las redes permitidas se configuran en la entrada de cada aplicación: sin generar.");
        c.Ignore(n, "allowedNetworks");
        var subnet = OptionalSubnet(c, n);
        var closed = c.Flag(n, "publicIp") == false || access == "disabled";
        c.Ignore(n, "ip");
        if (zones == true && subnet is null)
            c.Partial(n, "La redundancia de zona de Container Apps necesita una subnet.");
        var image = c.NodeParam(n, "image", "imagen del contenedor, con su registro y etiqueta.");
        var port = c.Number(n, "target_port", "puerto en el que escucha el contenedor.");
        var cpu = c.NodeParam(n, "cpu", "núcleos por réplica, por ejemplo 0.5.");
        var memory = c.NodeParam(n, "memory", "memoria por réplica, por ejemplo 1Gi.");
        var min = c.Int(n, "instances");
        var https = c.Flag(n, "httpsOnly");
        var health = c.Flag(n, "healthCheck") == true ? c.NodeParam(n, "health_path", "ruta de la sonda de estado, por ejemplo /health.") : null;
        var identity = IdentityOf(c, n);
        var name = c.Name(n);
        if (c.Bicep)
        {
            var env = c.Arm(
                n,
                "entorno",
                "Microsoft.App/managedEnvironments@2025-07-01",
                c.Name(n, "cae", 60),
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("zoneRedundant", subnet is null ? null : zones),
                            (
                                "publicNetworkAccess",
                                access is null ? null
                                : access == "disabled" ? "Disabled"
                                : "Enabled"
                            ),
                            ("vnetConfiguration", subnet is null ? null : O(("infrastructureSubnetId", c.Id(subnet)), ("internal", closed))),
                            ("workloadProfiles", A(O(("name", "Consumption"), ("workloadProfileType", "Consumption"))))
                        )
                    )
                )
            );
            c.Arm(
                n,
                null,
                "Microsoft.App/containerApps@2025-07-01",
                name,
                O(
                    ("location", c.Loc(n)),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            ("environmentId", c.Id(env)),
                            ("workloadProfileName", "Consumption"),
                            ("configuration", O(("ingress", O(("external", true), ("targetPort", port), ("allowInsecure", Not(https)))))),
                            (
                                "template",
                                O(
                                    (
                                        "containers",
                                        A(
                                            O(
                                                ("name", "principal"),
                                                ("image", image),
                                                ("resources", O(("cpu", c.Call("json", cpu)), ("memory", memory))),
                                                (
                                                    "probes",
                                                    health is null
                                                        ? null
                                                        : A(
                                                            O(("type", "Liveness"), ("httpGet", O(("path", health), ("port", port)))),
                                                            O(("type", "Readiness"), ("httpGet", O(("path", health), ("port", port))))
                                                        )
                                                )
                                            )
                                        )
                                    ),
                                    ("scale", min is null ? null : O(("minReplicas", min)))
                                )
                            )
                        )
                    )
                )
            );
            return;
        }
        var tfEnv = c.Tf(
            n,
            "entorno",
            "azurerm_container_app_environment",
            c.Base(n, c.Name(n, "cae", 60))
                .Add("infrastructure_subnet_id", subnet is null ? null : c.Id(subnet))
                .Add("internal_load_balancer_enabled", subnet is null ? null : closed)
                .Add("zone_redundancy_enabled", subnet is null ? null : zones)
                .Add(
                    "public_network_access",
                    access is null ? null
                        : access == "disabled" ? "Disabled"
                        : "Enabled"
                )
                .Add("workload_profile", B(("name", "Consumption"), ("workload_profile_type", "Consumption")))
        );
        Blocks? Probe() => health is null ? null : B(("transport", "HTTP"), ("path", health), ("port", port));
        c.Tf(
            n,
            null,
            "azurerm_container_app",
            c.Base(n, name, location: false)
                .Add("container_app_environment_id", c.Id(tfEnv))
                .Add("workload_profile_name", "Consumption")
                .Add("revision_mode", "Single")
                .Add("identity", identity)
                .Add(
                    "ingress",
                    B(
                        ("external_enabled", true),
                        ("target_port", port),
                        ("allow_insecure_connections", Not(https)),
                        ("traffic_weight", B(("latest_revision", true), ("percentage", 100)))
                    )
                )
                .Add(
                    "template",
                    B(
                        ("min_replicas", min),
                        (
                            "container",
                            B(
                                ("name", "principal"),
                                ("image", image),
                                ("cpu", c.Call("tonumber", cpu)),
                                ("memory", memory),
                                ("liveness_probe", Probe()),
                                ("readiness_probe", Probe())
                            )
                        )
                    )
                )
        );
    }

    /// <summary>Regiones donde se puede crear Static Web Apps. El contenido se distribuye por todo el mundo.</summary>
    private static readonly string[] StaticWebAppRegions = ["westeurope", "eastus2", "centralus", "westus2", "eastasia"];

    private static void StaticWebApp(IacContext c, Node n)
    {
        const string web = "@2024-11-01";
        var sku = c.Need(n, "sku", "plan de Static Web Apps.", "Standard", "Free");
        var free = sku is "Free";
        var region = c.Ix.Region(n)?.Replace(" ", "");
        object location = c.Loc(n);
        if (region is null || !StaticWebAppRegions.Contains(region))
        {
            location = c.NodeParam(n, "location", $"región de Static Web Apps. Disponible en {string.Join(", ", StaticWebAppRegions)}.");
            c.Partial(
                n,
                $"Static Web Apps solo se crea en algunas regiones{(region is null ? "" : $" y «{region}» no es una de ellas")}: indica cuál en los parámetros."
            );
        }
        var access = Public(c, n);
        var previews = c.Flag(n, "previewEnvironments");
        if (c.Get(n, "publicNetworkAccess") == "selected" && c.Get(n, "allowedNetworks") is { } nets)
            c.Partial(n, $"Las redes permitidas ({nets}) se configuran en «networking.allowedIpRanges» de staticwebapp.config.json, no en el recurso.");
        c.Ignore(n, "allowedNetworks");
        if (c.Ix.LinksOf(n, LinkKind.Traffic).Any(l => c.Ix.Node(l.From)?.Service == "frontDoor"))
            c.Partial(
                n,
                "Exige la cabecera X-Azure-FDID de tu Front Door en «forwardingGateway» de staticwebapp.config.json, para que no se pueda entrar por otro."
            );
        if (c.Ix.PrivateEndpointsOf(n).Any())
            c.Partial(
                n,
                free
                    ? "El plan Free no admite private endpoints: cambia a Standard."
                    : "Azure asigna el número de su dominio al crear la aplicación. Comprueba que la zona DNS privada lleva el mismo: privatelink.<número>.azurestaticapps.net."
            );
        var identity = IdentityOf(c, n);
        if (free && identity is not null)
        {
            c.Partial(n, "El plan Free no admite managed identity: se queda sin ella.");
            identity = null;
        }

        var apis = Targets(c, n).Select(t => t.To).Where(t => ArchIndex.StaticWebAppApis.Contains(t.Service) && c.Has(t)).Distinct().ToList();
        var api = apis.FirstOrDefault();
        if (apis.Count > 1)
            c.Partial(n, $"Solo puede enlazar una API: se usa «{api!.Name}».");
        if (free && api is not null)
        {
            c.Partial(n, $"El plan Free no puede enlazar «{api.Name}» como API: cambia a Standard.");
            api = null;
        }
        if (!c.Bicep && api is not null and not { Service: "functionApp" })
        {
            c.Partial(n, $"AzureRM solo enlaza API de Functions. Enlaza «{api.Name}» en el portal o con «az staticwebapp backends link».");
            api = null;
        }
        // Solo la usan las funciones administradas: una API enlazada tiene su propia configuración.
        var insights = InsightsOf(c, n);
        if (apis.Count > 0 && insights is not null)
        {
            c.Partial(n, "Con una API enlazada, la telemetría se configura en la propia API.");
            insights = null;
        }
        c.Partial(n, "El contenido se publica aparte, con GitHub Actions, Azure DevOps o la CLI de Static Web Apps.");

        if (c.Bicep)
        {
            c.Arm(
                n,
                null,
                "Microsoft.Web/staticSites" + web,
                c.Name(n),
                O(
                    ("location", location),
                    ("sku", O(("name", sku), ("tier", sku))),
                    ("identity", identity),
                    ("properties", O(("publicNetworkAccess", EnabledText(access)), ("stagingEnvironmentPolicy", EnabledText(previews))))
                )
            );
            if (insights is not null)
                c.Arm(
                    n,
                    "ajustes",
                    "Microsoft.Web/staticSites/config" + web,
                    "appsettings",
                    O(("properties", O(("APPLICATIONINSIGHTS_CONNECTION_STRING", insights)))),
                    parent: c.Sym(n)
                );
            if (api is not null)
                c.Arm(
                    n,
                    "api",
                    "Microsoft.Web/staticSites/linkedBackends" + web,
                    "api",
                    O(("properties", O(("backendResourceId", c.Id(api)), ("region", c.Loc(api))))),
                    parent: c.Sym(n)
                );
            return;
        }
        c.Tf(
            n,
            null,
            "azurerm_static_web_app",
            c.Base(n, location: false)
                .Add("location", location)
                .Add("sku_tier", sku)
                .Add("sku_size", sku)
                .Add("public_network_access_enabled", access)
                .Add("preview_environments_enabled", previews)
                .Add("app_settings", insights is null ? null : O(("APPLICATIONINSIGHTS_CONNECTION_STRING", insights)))
                .Add("identity", identity)
        );
        if (api is not null)
            c.Tf(n, "api", "azurerm_static_web_app_function_app_registration", O(("static_web_app_id", c.Id(n)), ("function_app_id", c.Id(api))));
    }
}
