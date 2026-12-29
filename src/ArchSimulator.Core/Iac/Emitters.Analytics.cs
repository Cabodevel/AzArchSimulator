using System.Text.RegularExpressions;
using ArchSimulator.Core.Model;
using static ArchSimulator.Core.Iac.V;

namespace ArchSimulator.Core.Iac;

// Analítica, bases de datos administradas, archivos e integración en tiempo real.
internal static partial class Emitters
{
    [GeneratedRegex(@"^(GP|BC)_\w+$")]
    private static partial Regex InstanceSku();

    private static void SqlManagedInstance(IacContext c, Node n)
    {
        if (SubnetOf(c, n) is not { } subnet)
            return;
        var sku = ExactSku(c, n, InstanceSku(), "SKU exacto, por ejemplo GP_Gen5 o BC_Gen5.");
        var cores = c.NeedInt(n, "vcores", "núcleos virtuales.");
        var storage = c.NeedInt(n, "storageGb", "almacenamiento en GB, en múltiplos de 32.");
        var license = c.NodeParam(n, "license_type", "licencia: incluida o propia (Azure Hybrid Benefit).", "LicenseIncluded", "BasePrice");
        var zones = c.Flag(n, "zoneRedundant");
        var isPublic = c.Flag(n, "publicEndpoint");
        var local = LocalAuth(c, n);
        var tls = Tls(c, n, "1.2");
        var identity = IdentityOf(c, n);
        NoCmk(c, n);
        NoGeo(c, n, "Crea otra instancia en la otra región y un grupo de conmutación por error.");
        if (c.Flag(n, "backup") == true)
            c.Partial(n, "La retención de las copias se configura en cada base de datos, y el diagrama no las tiene.");
        if (c.Flag(n, "auditing") == true)
            c.Partial(n, "Auditoría: sin generar. Se define con T-SQL y una configuración de diagnóstico.");
        if (c.Flag(n, "defenderEnabled") == true)
            c.Partial(n, "Defender for SQL se activa con el plan SqlServers de la suscripción: añade Defender for Cloud al diagrama.");
        c.Ignore(n, "ip");
        var adminName = c.NodeParam(n, "entra_admin_name", "nombre del grupo o usuario de Entra que administra la instancia.");
        var adminId = c.NodeParam(n, "entra_admin_object_id", "identificador de objeto de ese grupo o usuario.");
        var adminType = c.NodeParam(n, "entra_admin_type", "tipo de ese administrador.", "User", "Group", "Application");
        Expr? login = null,
            password = null;
        if (local != false)
        {
            login = c.NodeParam(n, "admin_login", "usuario administrador de SQL.");
            password = c.Secret(n, "admin_password", "contraseña del administrador de SQL.");
        }
        if (c.Bicep)
        {
            c.Arm(
                n,
                null,
                "Microsoft.Sql/managedInstances@2023-08-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("identity", identity),
                    ("sku", O(("name", sku))),
                    (
                        "properties",
                        O(
                            ("subnetId", c.Id(subnet)),
                            ("licenseType", license),
                            ("vCores", cores),
                            ("storageSizeInGB", storage),
                            ("zoneRedundant", zones),
                            ("publicDataEndpointEnabled", isPublic),
                            ("minimalTlsVersion", tls),
                            ("administratorLogin", login),
                            ("administratorLoginPassword", password),
                            (
                                "administrators",
                                O(
                                    ("administratorType", "ActiveDirectory"),
                                    ("login", adminName),
                                    ("sid", adminId),
                                    ("principalType", adminType),
                                    ("tenantId", IacContext.Raw("tenant().tenantId")),
                                    ("azureADOnlyAuthentication", Not(local))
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
            "azurerm_mssql_managed_instance",
            c.Base(n)
                .Add("subnet_id", c.Id(subnet))
                .Add("license_type", license)
                .Add("sku_name", sku)
                .Add("vcores", cores)
                .Add("storage_size_in_gb", storage)
                .Add("zone_redundant_enabled", zones)
                .Add("public_data_endpoint_enabled", isPublic)
                .Add("minimum_tls_version", tls)
                .Add("administrator_login", login)
                .Add("administrator_login_password", password)
                .Add("identity", identity)
                .Add(
                    "azure_active_directory_administrator",
                    B(
                        ("login_username", adminName),
                        ("object_id", adminId),
                        ("principal_type", adminType),
                        ("tenant_id", IacContext.Raw("data.azurerm_client_config.actual.tenant_id")),
                        ("azuread_authentication_only_enabled", Not(local))
                    )
                ),
            // La instancia no se crea si su subnet todavía no tiene NSG y tabla de rutas.
            after:
            [
                .. SubnetLinks
                    .Select(s => s.Service)
                    .Where(s => s is "nsg" or "routeTable" && Attached(c, subnet, s) is not null)
                    .Select(s => c.Sym(subnet, s.ToLowerInvariant())),
            ]
        );
    }

    /// <summary>Tamaños que acepta AzureRM. No coinciden con los de PostgreSQL.</summary>
    [GeneratedRegex(@"^(B_Standard_B\d+m?s|GP_Standard_D\d+(ds_v4|ads_v5)|MO_Standard_E\d+(i?ds_v4|ads_v5|ds_v5))$")]
    private static partial Regex MySqlSku();

    private static void MySql(IacContext c, Node n)
    {
        var sku = ExactSku(c, n, MySqlSku(), "SKU exacto, por ejemplo GP_Standard_D4ads_v5.");
        var version = c.NodeParam(n, "version", "versión de MySQL, por ejemplo 8.4.");
        var zones = c.Flag(n, "zoneRedundant");
        var access = Public(c, n);
        var net = Selected(c, n, subnets: false);
        if (LocalAuth(c, n) == false)
            c.Partial(n, "Solo con Entra ID: sin generar. Asigna un administrador de Entra y cambia el parámetro aad_auth_only del servidor.");
        if (c.Get(n, "minTls") is { } tls)
            c.Partial(n, $"TLS mínimo {tls}: sin generar. Es un parámetro del servidor (tls_version).");
        c.Ignore(n, "minTls", "ip");
        var days = c.Flag(n, "backup") == true ? c.Number(n, "backup_days", "días de retención de las copias, de 1 a 35.") : null;
        NoCmk(c, n);
        NoGeo(c, n, "Se hace con una réplica de lectura en la otra región.");
        var subnet = c.Ix.Subnet(n) is { } own && c.Has(own) ? own : null;
        Expr? zone = null;
        if (subnet is not null)
        {
            zone = ServerZone(c, n, "mysql.database.azure.com");
            access = null;
            c.Ignore(n, "publicNetworkAccess");
        }
        var login = c.NodeParam(n, "admin_login", "usuario administrador.");
        var password = c.Secret(n, "admin_password", "contraseña del administrador.");
        if (c.Bicep)
        {
            const string api = "@2023-12-30";
            var (name, tier) = SplitSku(sku);
            c.Arm(
                n,
                null,
                "Microsoft.DBforMySQL/flexibleServers" + api,
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("sku", O(("name", name), ("tier", tier))),
                    (
                        "properties",
                        O(
                            ("version", version),
                            ("administratorLogin", login),
                            ("administratorLoginPassword", password),
                            ("backup", days is null ? null : O(("backupRetentionDays", days))),
                            ("highAvailability", zones is null ? null : O(("mode", zones.Value ? "ZoneRedundant" : "Disabled"))),
                            (
                                "network",
                                subnet is not null ? O(("delegatedSubnetResourceId", c.Id(subnet)), ("privateDnsZoneResourceId", zone))
                                : access is null ? null
                                : O(("publicNetworkAccess", EnabledText(access)))
                            )
                        )
                    )
                )
            );
            foreach (var (from, to, i) in Ranges(c, n, net?.Ips))
                c.Arm(
                    n,
                    $"ip_{i}",
                    "Microsoft.DBforMySQL/flexibleServers/firewallRules" + api,
                    $"ip-{i}",
                    O(("properties", O(("startIpAddress", from), ("endIpAddress", to)))),
                    parent: c.Sym(n)
                );
            return;
        }
        c.Tf(
            n,
            null,
            "azurerm_mysql_flexible_server",
            c.Base(n)
                .Add("sku_name", sku)
                .Add("version", version)
                .Add("administrator_login", login)
                .Add("administrator_password", password)
                .Add("backup_retention_days", days)
                .Add("delegated_subnet_id", subnet is null ? null : c.Id(subnet))
                .Add("private_dns_zone_id", zone)
                .Add("public_network_access", EnabledText(access))
                .Add("high_availability", zones == true ? B(("mode", "ZoneRedundant")) : null)
        );
        foreach (var (from, to, i) in Ranges(c, n, net?.Ips))
            c.Tf(
                n,
                $"ip_{i}",
                "azurerm_mysql_flexible_server_firewall_rule",
                O(
                    ("name", $"ip-{i}"),
                    ("resource_group_name", c.GroupName(c.GroupOf(n))),
                    ("server_name", c.P(c.Sym(n), "name", "name")),
                    ("start_ip_address", from),
                    ("end_ip_address", to)
                )
            );
    }

    /// <summary>Zona DNS privada de un servidor dentro de una subnet: la conectada, la que coincide o un parámetro.</summary>
    private static Expr ServerZone(IacContext c, Node n, string suffix)
    {
        var link = c
            .Ix.LinksOf(n, LinkKind.DnsLink)
            .Concat(c.Ix.LinksOf(n, LinkKind.Association))
            .FirstOrDefault(l => Other(c, l, n) is { Service: "privateDnsZone" });
        var node = link is null
            ? c.Ix.Of("privateDnsZone").FirstOrDefault(z => z.Get("zoneName")?.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) == true)
            : Other(c, link, n);
        if (link is not null)
            c.Done(link);
        return node is null ? c.NodeParam(n, "private_dns_zone_id", "identificador de la zona DNS privada del servidor.") : c.Id(node);
    }

    /// <summary>«GP_Standard_D4ds_v5» son dos datos en la API de Azure: tamaño y nivel.</summary>
    private static (object Name, object Tier) SplitSku(object sku)
    {
        if (sku is string s)
        {
            var parts = s.Split('_', 2);
            return (parts[1], Pick(parts[0], ("B", "Burstable"), ("GP", "GeneralPurpose"), ("MO", "MemoryOptimized"))!);
        }
        var e = (Expr)sku;
        return (
            e with
            {
                Code = $"substring({e.Code}, indexOf({e.Code}, '_') + 1)",
                Inner = null,
            },
            e with
            {
                Code = $"{{ B: 'Burstable', GP: 'GeneralPurpose', MO: 'MemoryOptimized' }}[split({e.Code}, '_')[0]]",
                Inner = null,
            }
        );
    }

    private static void AzureFiles(IacContext c, Node n)
    {
        var tier = c.Need(n, "tier", "rendimiento de la cuenta.", "Standard", "Premium");
        var sku = c.Need(n, "sku", "redundancia de la cuenta.", "LRS", "ZRS", "GRS", "GZRS");
        if (tier is "Premium" && sku is "GRS" or "GZRS")
            c.Partial(n, $"El nivel Premium solo admite LRS y ZRS, y se ha declarado {sku}.");
        var protocol = c.Need(n, "protocol", "protocolo del recurso compartido.", "SMB", "NFS");
        if (protocol is "NFS" && tier is "Standard")
            c.Partial(n, "NFS necesita el nivel Premium.");
        var quota = c.NeedInt(n, "quotaGb", "tamaño del recurso compartido en GB.");
        var access = Public(c, n);
        var net = Selected(c, n);
        var local = LocalAuth(c, n);
        var tls = Tls(c, n, "TLS1_2");
        var days = c.Flag(n, "softDelete") == true ? c.Number(n, "soft_delete_days", "días que se conservan los recursos compartidos borrados.") : null;
        if (c.Flag(n, "backup") == true)
            c.Partial(n, "Copia de seguridad: sin generar. Protege el recurso compartido con una directiva de Recovery Services vault.");
        NoCmk(c, n);
        // NFS cifra por otra vía y no funciona si la cuenta exige HTTPS.
        var https = protocol is not "NFS";
        object kind = tier is string t ? (t == "Premium" ? "FileStorage" : "StorageV2") : Either(c, (Expr)tier, "Premium", "FileStorage", "StorageV2");
        const string share = "compartido";
        if (c.Bicep)
        {
            const string api = "@2024-01-01";
            c.Arm(
                n,
                null,
                "Microsoft.Storage/storageAccounts" + api,
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("kind", kind),
                    ("sku", O(("name", c.Cat(tier, "_", sku)))),
                    (
                        "properties",
                        O(
                            ("supportsHttpsTrafficOnly", https),
                            ("minimumTlsVersion", tls),
                            ("allowSharedKeyAccess", local),
                            ("publicNetworkAccess", EnabledText(access)),
                            (
                                "networkAcls",
                                net is { } x
                                    ? O(
                                        ("defaultAction", "Deny"),
                                        ("bypass", "None"),
                                        ("virtualNetworkRules", x.Subnets.Select(q => O(("id", c.Id(q)))).ToArray()),
                                        ("ipRules", x.Ips.Select(i => O(("value", i))).ToArray())
                                    )
                                    : null
                            )
                        )
                    )
                )
            );
            var files = c.Arm(
                n,
                "archivos",
                "Microsoft.Storage/storageAccounts/fileServices" + api,
                "default",
                O(("properties", O(("shareDeleteRetentionPolicy", days is null ? null : O(("enabled", true), ("days", days)))))),
                parent: c.Sym(n)
            );
            c.Arm(
                n,
                share,
                "Microsoft.Storage/storageAccounts/fileServices/shares" + api,
                "datos",
                O(("properties", O(("shareQuota", quota), ("enabledProtocols", protocol)))),
                parent: files
            );
            return;
        }
        c.Tf(
            n,
            null,
            "azurerm_storage_account",
            c.Base(n)
                .Add("account_kind", kind)
                .Add("account_tier", tier)
                .Add("account_replication_type", sku)
                .Add("https_traffic_only_enabled", https)
                .Add("min_tls_version", tls)
                .Add("shared_access_key_enabled", local)
                .Add("public_network_access", EnabledText(access))
                .Add("share_properties", days is null ? null : B(("retention_policy", B(("days", days)))))
                .Add(
                    "network_rules",
                    net is { } y
                        ? B(
                            ("default_action", "Deny"),
                            ("bypass", A("None")),
                            ("virtual_network_subnet_ids", OptA(SubnetIds(c, y.Subnets))),
                            ("ip_rules", OptA(y.Ips))
                        )
                        : null
                )
        );
        c.Tf(n, share, "azurerm_storage_share", O(("name", "datos"), ("storage_account_id", c.Id(n)), ("quota", quota), ("enabled_protocol", protocol)));
    }

    private static Expr Either(IacContext c, Expr e, string value, string yes, string no) =>
        e with
        {
            Code = $"{e.Code} == {c.Quote(value)} ? {c.Quote(yes)} : {c.Quote(no)}",
            Inner = null,
        };

    /// <summary>La API de Azure mide en bytes lo que el diagrama dice en GB o TB.</summary>
    private static object Bytes(object amount, long unit) =>
        amount is int i ? i * unit
        : amount is Expr e ? e with { Code = $"{e.Code} * {unit}", Inner = null }
        : amount;

    private static void NetAppFiles(IacContext c, Node n)
    {
        if (SubnetOf(c, n) is not { } subnet)
            return;
        var level = c.Need(n, "serviceLevel", "nivel de servicio.", "Standard", "Premium", "Ultra");
        var protocol = c.Need(n, "protocol", "protocolo del volumen.", "NFSv3", "NFSv4.1", "SMB");
        // Azure sigue llamando CIFS a SMB.
        object kind = protocol switch
        {
            "SMB" => "CIFS",
            string s => s,
            _ => Either(c, (Expr)protocol, "SMB", "CIFS", "NFSv4.1"),
        };
        if (protocol is "SMB")
            c.Partial(n, "SMB necesita unir la cuenta a un dominio de Active Directory, y sus datos no están en el diagrama.");
        var pool = c.NeedInt(n, "poolTb", "tamaño del grupo de capacidad en TB.");
        var quota = c.NeedInt(n, "quotaGb", "tamaño del volumen en GB.");
        if (c.Flag(n, "backup") == true)
            c.Partial(n, "Instantáneas y copias: sin generar. Hay que elegir su calendario y retención.");
        NoGeo(c, n, "Necesita otra cuenta y otro volumen en la región de destino.");
        c.Ignore(n, "ip");
        const string volume = "datos";
        if (c.Bicep)
        {
            const string api = "@2024-07-01";
            c.Arm(n, null, "Microsoft.NetApp/netAppAccounts" + api, c.Name(n), O(("location", c.Loc(n)), ("properties", new Obj())));
            var tfPool = c.Arm(
                n,
                "grupo",
                "Microsoft.NetApp/netAppAccounts/capacityPools" + api,
                "grupo",
                O(("location", c.Loc(n)), ("properties", O(("serviceLevel", level), ("size", Bytes(pool, 1L << 40))))),
                parent: c.Sym(n)
            );
            c.Arm(
                n,
                "volumen",
                "Microsoft.NetApp/netAppAccounts/capacityPools/volumes" + api,
                volume,
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("creationToken", volume),
                            ("serviceLevel", level),
                            ("subnetId", c.Id(subnet)),
                            ("protocolTypes", A(kind)),
                            ("usageThreshold", Bytes(quota, 1L << 30))
                        )
                    )
                ),
                parent: tfPool
            );
            return;
        }
        c.Tf(n, null, "azurerm_netapp_account", c.Base(n));
        var account = c.P(c.Sym(n), "name", "name");
        var group = c.Tf(
            n,
            "grupo",
            "azurerm_netapp_pool",
            c.Base(n, "grupo").Add("account_name", account).Add("service_level", level).Add("size_in_tb", pool)
        );
        c.Tf(
            n,
            "volumen",
            "azurerm_netapp_volume",
            c.Base(n, volume)
                .Add("account_name", account)
                .Add("pool_name", c.P(group, "name", "name"))
                .Add("volume_path", volume)
                .Add("service_level", level)
                .Add("subnet_id", c.Id(subnet))
                .Add("protocols", A(kind))
                .Add("storage_quota_in_gb", quota)
        );
    }

    private static void Databricks(IacContext c, Node n)
    {
        var sku = c.Need(n, "sku", "plan de Databricks.", "Premium", "Standard");
        if (sku is "Standard")
            c.Partial(n, "Databricks está retirando el plan Standard: usa Premium.");
        var access = Public(c, n);
        var hidden = c.Flag(n, "noPublicIp");
        NoCmk(c, n);
        var links = c.Ix.LinksOf(n, LinkKind.VnetIntegration).Where(l => c.Ix.Node(l.To) is { } s && c.Has(s)).ToList();
        Node? host = null,
            container = null;
        if (links.Count == 2 && c.Ix.Vnet(c.Ix.Node(links[0].To)!) == c.Ix.Vnet(c.Ix.Node(links[1].To)!))
        {
            foreach (var l in links)
                c.Done(l);
            (host, container) = (c.Ix.Node(links[0].To), c.Ix.Node(links[1].To));
        }
        else if (links.Count > 0)
            c.Partial(n, "Para usar tu VNet, Databricks necesita dos subnets de la misma VNet: una de hosts y otra de contenedores. Se crea en su propia red.");
        // Con acceso solo privado, el plano de control también llega por Private Link.
        var rules =
            access is not false ? null
            : host is null ? "AllRules"
            : "NoAzureDatabricksRules";
        if (c.Bicep)
        {
            static Obj? Value(object? v) => v is null ? null : O(("value", v));
            c.Arm(
                n,
                null,
                "Microsoft.Databricks/workspaces@2024-05-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("sku", O(("name", sku))),
                    (
                        "properties",
                        O(
                            ("managedResourceGroupId", c.Call("subscriptionResourceId", "Microsoft.Resources/resourceGroups", c.Name(n, "databricks", 90))),
                            ("publicNetworkAccess", EnabledText(access)),
                            ("requiredNsgRules", rules),
                            (
                                "parameters",
                                Opt(
                                    ("customVirtualNetworkId", Value(host is null ? null : c.Id(c.Ix.Vnet(host)!))),
                                    ("customPublicSubnetName", Value(host is null ? null : c.Name(host))),
                                    ("customPrivateSubnetName", Value(container is null ? null : c.Name(container))),
                                    ("enableNoPublicIp", Value(hidden))
                                )
                            )
                        )
                    )
                )
            );
            return;
        }
        Expr? Guard(Node? s)
        {
            if (s is null)
                return null;
            if (Attached(c, s, "nsg") is not null)
                return c.Id(c.Sym(s, "nsg"));
            c.Partial(n, $"La subnet «{s.Name}» necesita un NSG para alojar Databricks.");
            return c.NodeParam(s, "nsg_association_id", "identificador de la asociación de su NSG.");
        }
        c.Tf(
            n,
            null,
            "azurerm_databricks_workspace",
            c.Base(n)
                .Add("sku", sku is string t ? t.ToLowerInvariant() : c.Call("lower", sku))
                .Add("public_network_access_enabled", access)
                .Add("network_security_group_rules_required", rules)
                .Add(
                    "custom_parameters",
                    OptB(
                        ("no_public_ip", hidden),
                        ("virtual_network_id", host is null ? null : c.Id(c.Ix.Vnet(host)!)),
                        ("public_subnet_name", host is null ? null : c.P(c.Sym(host), "name", "name")),
                        ("private_subnet_name", container is null ? null : c.P(c.Sym(container), "name", "name")),
                        ("public_subnet_network_security_group_association_id", Guard(host)),
                        ("private_subnet_network_security_group_association_id", Guard(container))
                    )
                )
        );
    }

    [GeneratedRegex(@"^F\d+$")]
    private static partial Regex FabricSku();

    private static void Fabric(IacContext c, Node n)
    {
        var sku = ExactSku(c, n, FabricSku(), "capacidad, por ejemplo F64.");
        var admins = A(c.NodeParam(n, "administrator", "correo de quien administra la capacidad."));
        if (c.Get(n, "publicNetworkAccess") is { } access and not "enabled")
            c.Partial(n, $"Acceso público «{access}»: se configura en el tenant o en cada área de trabajo de Fabric, no en la capacidad.");
        c.Partial(n, "Se crea la capacidad. Las áreas de trabajo y su contenido se crean desde Fabric.");
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.Fabric/capacities@2023-11-01",
                c.Name(n),
                O(("location", c.Loc(n)), ("sku", O(("name", sku), ("tier", "Fabric"))), ("properties", O(("administration", O(("members", admins))))))
            );
        else
            c.Tf(n, null, "azurerm_fabric_capacity", c.Base(n).Add("administration_members", admins).Add("sku", B(("name", sku), ("tier", "Fabric"))));
    }

    [GeneratedRegex(@"^(Standard_\w+(\+\w+)?|Dev\(No SLA\)_Standard_\w+)$")]
    private static partial Regex KustoSku();

    private static void DataExplorer(IacContext c, Node n)
    {
        var sku = ExactSku(c, n, KustoSku(), "tamaño exacto, por ejemplo Standard_E8ads_v5.");
        var zones = c.Zones(n, "zones");
        var min = c.NeedInt(n, "instances", "número de instancias.");
        var max = c.Flag(n, "autoscale") == true ? c.Number(n, "max_instances", "número máximo de instancias.") : null;
        var access = Public(c, n);
        var net = Selected(c, n, subnets: false);
        var identity = IdentityOf(c, n);
        NoCmk(c, n);
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.Kusto/clusters@2024-04-13",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("zones", zones),
                    ("identity", identity),
                    (
                        "sku",
                        O(("name", sku), ("tier", sku is string s && s.StartsWith("Dev", StringComparison.Ordinal) ? "Basic" : "Standard"), ("capacity", min))
                    ),
                    (
                        "properties",
                        O(
                            ("publicNetworkAccess", EnabledText(access)),
                            ("allowedIpRangeList", net is { } x ? OptA(x.Ips) : null),
                            ("optimizedAutoscale", max is null ? null : O(("isEnabled", true), ("version", 1), ("minimum", min), ("maximum", max)))
                        )
                    )
                )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_kusto_cluster",
                c.Base(n)
                    .Add("zones", zones)
                    .Add("public_network_access_enabled", access)
                    .Add("allowed_ip_ranges", net is { } y ? OptA(y.Ips) : null)
                    .Add("identity", identity)
                    // Con autoescalado, el número de instancias lo decide Azure.
                    .Add("sku", B(("name", sku), ("capacity", max is null ? min : null)))
                    .Add("optimized_auto_scale", max is null ? null : B(("minimum_instances", min), ("maximum_instances", max)))
            );
    }

    private static void DataFactory(IacContext c, Node n)
    {
        var access = Public(c, n);
        var managed = c.Flag(n, "managedVnet");
        var identity = IdentityOf(c, n);
        NoCmk(c, n);
        c.Partial(n, "Se crea sin canalizaciones ni conexiones: se publican desde Data Factory Studio o su repositorio Git.");
        if (c.Bicep)
        {
            c.Arm(
                n,
                null,
                "Microsoft.DataFactory/factories@2018-06-01",
                c.Name(n),
                O(("location", c.Loc(n)), ("identity", identity), ("properties", O(("publicNetworkAccess", EnabledText(access)))))
            );
            if (managed == true)
                c.Arm(n, "red", "Microsoft.DataFactory/factories/managedVirtualNetworks@2018-06-01", "default", O(("properties", new Obj())), parent: c.Sym(n));
        }
        else
            c.Tf(
                n,
                null,
                "azurerm_data_factory",
                c.Base(n).Add("public_network_enabled", access).Add("managed_virtual_network_enabled", managed).Add("identity", identity)
            );
    }

    private static void LogicApp(IacContext c, Node n)
    {
        var plan = c.Get(n, "sku");
        if (plan is not ("Standard" or "Consumption"))
        {
            Skip(c, n, "Falta el plan de Logic Apps: cambia el tipo de recurso. Indícalo en sus propiedades y vuelve a exportar.");
            return;
        }
        var identity = IdentityOf(c, n, single: plan == "Consumption");
        c.Partial(n, "Se crea vacía: los flujos de trabajo se publican aparte.");
        if (plan == "Consumption")
        {
            if (n.Get("publicNetworkAccess") is "disabled" or "selected" || c.Ix.LinksOf(n, LinkKind.VnetIntegration).Any())
                c.Partial(n, "El plan Consumption no se integra con una VNet ni permite cerrar el acceso público: usa Standard.");
            c.Ignore(n, "zoneRedundant", "publicNetworkAccess", "allowedNetworks", "secrets", "minTls", "httpsOnly");
            if (c.Bicep)
                c.Arm(
                    n,
                    null,
                    "Microsoft.Logic/workflows@2019-05-01",
                    c.Name(n),
                    O(
                        ("location", c.Loc(n)),
                        ("identity", identity),
                        (
                            "properties",
                            O(
                                ("state", "Enabled"),
                                (
                                    "definition",
                                    O(
                                        (
                                            "$schema",
                                            "https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#"
                                        ),
                                        ("contentVersion", "1.0.0.0"),
                                        ("triggers", new Obj()),
                                        ("actions", new Obj())
                                    )
                                )
                            )
                        )
                    )
                );
            else
                c.Tf(n, null, "azurerm_logic_app_workflow", c.Base(n).Add("identity", identity));
            return;
        }
        var zones = c.Flag(n, "zoneRedundant");
        var access = Public(c, n);
        var net = Selected(c, n);
        var tls = Tls(c, n, "1.3");
        var https = c.Flag(n, "httpsOnly");
        var routeAll = RouteAll(c, n);
        var subnet = OptionalSubnet(c, n);
        var size = c.NodeParam(n, "plan_sku", "tamaño del plan.", "WS1", "WS2", "WS3");
        var account = c.NodeParam(n, "storage_account_name", "cuenta de almacenamiento que guarda su estado.");
        var key = c.Secret(n, "storage_account_key", "clave de esa cuenta de almacenamiento.");
        if (c.Bicep)
        {
            var server = c.Arm(
                n,
                "plan",
                "Microsoft.Web/serverfarms@2024-11-01",
                c.Name(n, "asp", 40),
                O(
                    ("location", c.Loc(n)),
                    ("kind", "elastic"),
                    ("sku", O(("name", size), ("tier", "WorkflowStandard"))),
                    ("properties", O(("zoneRedundant", zones)))
                )
            );
            Obj Setting(string name, object value) => O(("name", name), ("value", value));
            var connection = c.Cat(
                "DefaultEndpointsProtocol=https;AccountName=",
                account,
                ";AccountKey=",
                key,
                ";EndpointSuffix=",
                IacContext.Raw("environment().suffixes.storage")
            );
            c.Arm(
                n,
                null,
                "Microsoft.Web/sites@2024-11-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("kind", "functionapp,workflowapp"),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            ("serverFarmId", c.Id(server)),
                            ("httpsOnly", https),
                            ("publicNetworkAccess", EnabledText(access)),
                            ("virtualNetworkSubnetId", subnet is null ? null : c.Id(subnet)),
                            (
                                "siteConfig",
                                O(
                                    ("minTlsVersion", tls),
                                    ("vnetRouteAllEnabled", routeAll),
                                    ("ipSecurityRestrictionsDefaultAction", net is null ? null : "Deny"),
                                    ("ipSecurityRestrictions", SiteRules(c, net)),
                                    (
                                        "appSettings",
                                        A(
                                            Setting("APP_KIND", "workflowApp"),
                                            Setting("AzureWebJobsStorage", connection),
                                            Setting("FUNCTIONS_EXTENSION_VERSION", "~4"),
                                            Setting("FUNCTIONS_WORKER_RUNTIME", "dotnet")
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
        var tfPlan = c.Tf(
            n,
            "plan",
            "azurerm_service_plan",
            c.Base(n, c.Name(n, "asp", 40)).Add("os_type", "Windows").Add("sku_name", size).Add("zone_balancing_enabled", zones)
        );
        c.Tf(
            n,
            null,
            "azurerm_logic_app_standard",
            c.Base(n)
                .Add("app_service_plan_id", c.Id(tfPlan))
                .Add("storage_account_name", account)
                .Add("storage_account_access_key", key)
                .Add("version", "~4")
                .Add("https_only", https)
                .Add("public_network_access", EnabledText(access))
                .Add("virtual_network_subnet_id", subnet is null ? null : c.Id(subnet))
                .Add("identity", identity)
                .Add(
                    "site_config",
                    B(
                        ("min_tls_version", tls),
                        ("vnet_route_all_enabled", routeAll),
                        ("ip_restriction_default_action", net is null ? null : "Deny"),
                        ("ip_restriction", SiteRules(c, net))
                    )
                )
        );
    }

    /// <summary>SignalR y Web PubSub comparten forma.</summary>
    private static void RealTime(IacContext c, Node n)
    {
        var signal = n.Service == "signalR";
        object sku = Pick(c.Get(n, "sku"), ("Free", "Free_F1"), ("Standard", "Standard_S1"), ("Premium", "Premium_P1"))
            ?? (object)c.NodeParam(n, "sku", "SKU del servicio.", "Free_F1", "Standard_S1", "Premium_P1");
        var units = c.NeedInt(n, "units", "número de unidades.");
        var zones = c.Flag(n, "zoneRedundant");
        if (zones is { } z && z != (sku is "Premium_P1"))
            c.Partial(n, z ? "La redundancia de zona solo existe en el SKU Premium." : "En el SKU Premium la redundancia de zona es automática.");
        var access = Public(c, n);
        if (c.Get(n, "publicNetworkAccess") == "selected")
            c.Partial(n, "Limitar el acceso público a algunas redes se hace con sus reglas de red: sin generar.");
        if (sku is "Free_F1" && access == false)
            c.Partial(n, "El SKU Free no admite private endpoints ni cerrar el acceso público.");
        var local = LocalAuth(c, n);
        var identity = IdentityOf(c, n, single: true);
        if (c.Bicep)
            c.Arm(
                n,
                null,
                signal ? "Microsoft.SignalRService/signalR@2024-03-01" : "Microsoft.SignalRService/webPubSub@2024-03-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("kind", signal ? "SignalR" : "WebPubSub"),
                    ("sku", O(("name", sku), ("capacity", units))),
                    ("identity", identity),
                    ("properties", O(("publicNetworkAccess", EnabledText(access)), ("disableLocalAuth", Not(local))))
                )
            );
        else
        {
            var body = c.Base(n).Add("public_network_access_enabled", access).Add("local_auth_enabled", local).Add("identity", identity);
            c.Tf(
                n,
                null,
                signal ? "azurerm_signalr_service" : "azurerm_web_pubsub",
                signal ? body.Add("sku", B(("name", sku), ("capacity", units))) : body.Add("sku", sku).Add("capacity", units)
            );
        }
    }

    private static void IotHub(IacContext c, Node n)
    {
        var sku = c.Need(n, "sku", "SKU del hub.", "F1", "B1", "B2", "B3", "S1", "S2", "S3");
        var units = c.NeedInt(n, "units", "número de unidades.");
        var access = Public(c, n);
        var net = Selected(c, n, subnets: false);
        var local = LocalAuth(c, n);
        var tls = Tls(c, n, "1.2");
        var identity = IdentityOf(c, n);
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.Devices/IotHubs@2023-06-30",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("sku", O(("name", sku), ("capacity", units))),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            ("publicNetworkAccess", EnabledText(access)),
                            ("disableLocalAuth", Not(local)),
                            ("minTlsVersion", tls),
                            (
                                "networkRuleSets",
                                net is { } x
                                    ? O(
                                        ("defaultAction", "Deny"),
                                        ("applyToBuiltInEventHubEndpoint", true),
                                        ("ipRules", x.Ips.Select((ip, i) => O(("filterName", $"ip-{i + 1}"), ("action", "Allow"), ("ipMask", ip))).ToArray())
                                    )
                                    : null
                            )
                        )
                    )
                )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_iothub",
                c.Base(n)
                    .Add("public_network_access_enabled", access)
                    .Add("local_authentication_enabled", local)
                    .Add("min_tls_version", tls)
                    .Add("identity", identity)
                    .Add("sku", B(("name", sku), ("capacity", units)))
                    .Add(
                        "network_rule_set",
                        net is { } y
                            ? B(
                                ("default_action", "Deny"),
                                ("apply_to_builtin_eventhub_endpoint", true),
                                ("ip_rule", Many(y.Ips.Select((ip, i) => O(("name", $"ip-{i + 1}"), ("ip_mask", ip), ("action", "Allow")))))
                            )
                            : null
                    )
            );
    }
}
