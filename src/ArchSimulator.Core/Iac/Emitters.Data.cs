using System.Text.RegularExpressions;
using ArchSimulator.Core.Model;
using static ArchSimulator.Core.Iac.V;

namespace ArchSimulator.Core.Iac;

// Datos, integración y secretos.
internal static partial class Emitters
{
    /// <summary>La clave del cliente exige una clave y permisos que el diagrama no describe.</summary>
    private static void NoCmk(IacContext c, Node n)
    {
        if (c.Flag(n, "customerManagedKey") == true)
            c.Partial(n, "Clave gestionada por el cliente: sin generar. Hace falta elegir la clave de Key Vault y dar permiso a la identidad del recurso.");
        c.Ignore(n, "customerManagedKey");
    }

    private static void NoGeo(IacContext c, Node n, string how)
    {
        if (c.Flag(n, "geoReplication") == true)
            c.Partial(n, $"Réplica en otra región: sin generar. {how}");
        c.Ignore(n, "geoReplication");
    }

    /// <summary>Región secundaria, si el elemento pide réplica.</summary>
    private static object? Secondary(IacContext c, Node n)
    {
        if (c.Flag(n, "geoReplication") != true)
            return null;
        return c.Arch.Meta.SecondaryRegion?.Trim().ToLowerInvariant() is { Length: > 0 } r
            ? r
            : c.Param(new("secondary_location", "Región secundaria para las réplicas."));
    }

    private static string? Tls(IacContext c, Node n, string style)
    {
        if (c.Get(n, "minTls") is not { } v)
            return null;
        if (v is "1.0" or "1.1")
        {
            c.Partial(n, $"Azure ha retirado TLS {v} en este servicio: se exige 1.2.");
            v = "1.2";
        }
        if (v == "1.3" && style != "1.3")
        {
            c.Partial(n, "Con este formato no se puede exigir TLS 1.3 como mínimo: se exige 1.2.");
            v = "1.2";
        }
        return style switch
        {
            "TLS1_2" => "TLS" + v.Replace('.', '_'),
            "Tls12" => "Tls" + v.Replace(".", "", StringComparison.Ordinal),
            _ => v,
        };
    }

    private static void Storage(IacContext c, Node n)
    {
        var sku = c.Need(n, "sku", "redundancia de la cuenta.", "LRS", "ZRS", "GRS", "RA-GRS", "GZRS", "RA-GZRS");
        object replication = sku is string s ? s.Replace("-", "", StringComparison.Ordinal) : c.Call("replace", sku, "-", "");
        var access = Public(c, n);
        var net = Selected(c, n);
        var local = LocalAuth(c, n);
        var tls = Tls(c, n, "TLS1_2");
        var anonymous = c.Flag(n, "anonymousAccess");
        var versioning = c.Flag(n, "versioning");
        var days = c.Flag(n, "softDelete") == true ? c.Number(n, "soft_delete_days", "días que se conservan los blobs borrados.") : null;
        NoCmk(c, n);
        if (c.Bicep)
        {
            var arm = sku is string t && t.StartsWith("RA-", StringComparison.Ordinal) ? "RA" + t[3..] : replication;
            c.Arm(
                n,
                null,
                "Microsoft.Storage/storageAccounts@2024-01-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("kind", "StorageV2"),
                    ("sku", O(("name", arm is string a ? "Standard_" + a : c.Cat("Standard_", arm)))),
                    (
                        "properties",
                        O(
                            ("supportsHttpsTrafficOnly", true),
                            ("minimumTlsVersion", tls),
                            ("allowSharedKeyAccess", local),
                            ("allowBlobPublicAccess", anonymous),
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
            if (versioning is not null || days is not null)
                c.Arm(
                    n,
                    "blobs",
                    "Microsoft.Storage/storageAccounts/blobServices@2024-01-01",
                    "default",
                    O(
                        (
                            "properties",
                            O(
                                ("isVersioningEnabled", versioning),
                                ("deleteRetentionPolicy", days is null ? null : O(("enabled", true), ("days", days))),
                                ("containerDeleteRetentionPolicy", days is null ? null : O(("enabled", true), ("days", days)))
                            )
                        )
                    ),
                    parent: c.Sym(n)
                );
            return;
        }
        c.Tf(
            n,
            null,
            "azurerm_storage_account",
            c.Base(n)
                .Add("account_kind", "StorageV2")
                .Add("account_tier", "Standard")
                .Add("account_replication_type", replication)
                .Add("https_traffic_only_enabled", true)
                .Add("min_tls_version", tls)
                .Add("shared_access_key_enabled", local)
                .Add("allow_nested_items_to_be_public", anonymous)
                .Add("public_network_access", EnabledText(access))
                .Add(
                    "blob_properties",
                    versioning is null && days is null
                        ? null
                        : B(
                            ("versioning_enabled", versioning),
                            ("delete_retention_policy", days is null ? null : B(("days", days))),
                            ("container_delete_retention_policy", days is null ? null : B(("days", days)))
                        )
                )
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
    }

    private static void KeyVault(IacContext c, Node n)
    {
        var sku = c.Need(n, "sku", "SKU del almacén.", "standard", "premium");
        var auth = c.Need(n, "authorization", "modelo de permisos.", "rbac", "accessPolicies");
        object rbac = auth is string s ? s == "rbac" : Equal((Expr)auth, "rbac", c);
        if (auth is "accessPolicies")
            c.Partial(n, "Las directivas de acceso no están en el diagrama: el almacén se crea sin ninguna.");
        // Azure no admite desactivar la protección: o se activa o no se indica.
        bool? purge = c.Flag(n, "purgeProtection") == true ? true : null;
        var net = Selected(c, n);
        var access = Public(c, n);
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.KeyVault/vaults@2024-11-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("tenantId", IacContext.Raw("tenant().tenantId")),
                            ("sku", O(("family", "A"), ("name", sku))),
                            ("enableRbacAuthorization", rbac),
                            ("accessPolicies", rbac is true ? null : A()),
                            ("enablePurgeProtection", purge),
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
        else
            c.Tf(
                n,
                null,
                "azurerm_key_vault",
                c.Base(n)
                    .Add("tenant_id", IacContext.Raw("data.azurerm_client_config.actual.tenant_id"))
                    .Add("sku_name", sku)
                    .Add("rbac_authorization_enabled", rbac)
                    .Add("purge_protection_enabled", purge)
                    .Add("public_network_access_enabled", access)
                    .Add(
                        "network_acls",
                        net is { } y
                            ? B(
                                ("default_action", "Deny"),
                                ("bypass", "None"),
                                ("virtual_network_subnet_ids", OptA(SubnetIds(c, y.Subnets))),
                                ("ip_rules", OptA(y.Ips))
                            )
                            : null
                    )
            );
    }

    private static Expr Equal(Expr e, string value, IacContext c) => e with { Code = $"{e.Code} == {c.Quote(value)}", Inner = null };

    private static void Acr(IacContext c, Node n)
    {
        var sku = c.Need(n, "sku", "SKU del registro.", "Basic", "Standard", "Premium");
        var zones = c.Flag(n, "zoneRedundant");
        var access = Public(c, n);
        var net = Selected(c, n, subnets: false);
        var local = LocalAuth(c, n);
        var second = Secondary(c, n);
        if (sku is "Basic" or "Standard" && (access is false || net is not null || second is not null))
            c.Partial(n, "Cerrar el acceso público, limitar redes y replicar necesitan el SKU Premium.");
        if (c.Bicep)
        {
            c.Arm(
                n,
                null,
                "Microsoft.ContainerRegistry/registries@2025-04-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("sku", O(("name", sku))),
                    (
                        "properties",
                        O(
                            ("adminUserEnabled", local),
                            ("zoneRedundancy", EnabledText(zones)),
                            ("publicNetworkAccess", EnabledText(access)),
                            (
                                "networkRuleSet",
                                net is { } x
                                    ? O(("defaultAction", "Deny"), ("ipRules", x.Ips.Select(i => O(("action", "Allow"), ("value", i))).ToArray()))
                                    : null
                            )
                        )
                    )
                )
            );
            if (second is not null)
                c.Arm(
                    n,
                    "replica",
                    "Microsoft.ContainerRegistry/registries/replications@2025-04-01",
                    second is string r ? r : second,
                    O(("location", second)),
                    parent: c.Sym(n)
                );
            return;
        }
        c.Tf(
            n,
            null,
            "azurerm_container_registry",
            c.Base(n)
                .Add("sku", sku)
                .Add("admin_enabled", local)
                .Add("zone_redundancy_enabled", zones)
                .Add("public_network_access_enabled", access)
                .Add(
                    "network_rule_set",
                    net is { } y ? A(O(("default_action", "Deny"), ("ip_rule", y.Ips.Select(i => O(("action", "Allow"), ("ip_range", i))).ToArray()))) : null
                )
                .Add("georeplications", second is null ? null : B(("location", second), ("global_endpoint_routing_enabled", true)))
        );
    }

    [GeneratedRegex(@"^((GP|BC|HS)_\w+|S\d+|P\d+|Basic|ElasticPool)$")]
    private static partial Regex SqlSku();

    /// <summary>El diagrama puede decir solo la familia («BusinessCritical»): hace falta el SKU exacto.</summary>
    private static object ExactSku(IacContext c, Node n, Regex valid, string description)
    {
        var v = c.Get(n, "sku");
        if (v is not null && valid.IsMatch(v))
            return v;
        return c.NodeParam(n, "sku_name", v is null ? description : $"{description} En el diagrama pone «{v}».");
    }

    private static void Sql(IacContext c, Node n)
    {
        var sku = ExactSku(c, n, SqlSku(), "SKU exacto, por ejemplo GP_Gen5_2 o BC_Gen5_4.");
        var zones = c.Flag(n, "zoneRedundant");
        var access = Public(c, n);
        var net = Selected(c, n);
        var local = LocalAuth(c, n);
        // AzureRM aún no admite exigir 1.3 en SQL; la API de Azure, sí.
        var tls = Tls(c, n, c.Bicep ? "1.3" : "1.2");
        var days = c.Flag(n, "backup") == true ? c.Number(n, "backup_days", "días de retención de las copias, de 1 a 35.") : null;
        var defender = c.Flag(n, "defenderEnabled");
        NoCmk(c, n);
        NoGeo(c, n, "Crea un servidor en la otra región y un grupo de conmutación por error.");
        if (c.Flag(n, "auditing") == true)
            c.Partial(n, "Auditoría: sin generar. Hay que decidir el destino y la retención de los registros.");
        c.Ignore(n, "auditing");
        var adminName = c.NodeParam(n, "entra_admin_name", "nombre del grupo o usuario de Entra que administra el servidor.");
        var adminId = c.NodeParam(n, "entra_admin_object_id", "identificador de objeto de ese grupo o usuario.");
        // Sin declarar o con claves permitidas, Azure exige también un administrador SQL.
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
                "Microsoft.Sql/servers@2023-08-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("version", "12.0"),
                            ("minimalTlsVersion", tls),
                            ("publicNetworkAccess", EnabledText(access)),
                            ("administratorLogin", login),
                            ("administratorLoginPassword", password),
                            (
                                "administrators",
                                O(
                                    ("administratorType", "ActiveDirectory"),
                                    ("login", adminName),
                                    ("sid", adminId),
                                    ("tenantId", IacContext.Raw("tenant().tenantId")),
                                    ("azureADOnlyAuthentication", Not(local))
                                )
                            )
                        )
                    )
                )
            );
            var db = c.Arm(
                n,
                "base",
                "Microsoft.Sql/servers/databases@2023-08-01",
                c.Name(n, "sqldb"),
                O(("location", c.Loc(n)), ("sku", O(("name", sku))), ("properties", O(("zoneRedundant", zones)))),
                parent: c.Sym(n)
            );
            if (days is not null)
                c.Arm(
                    n,
                    "retencion",
                    "Microsoft.Sql/servers/databases/backupShortTermRetentionPolicies@2023-08-01",
                    "default",
                    O(("properties", O(("retentionDays", days)))),
                    parent: db
                );
            if (defender is { } on)
                c.Arm(
                    n,
                    "amenazas",
                    "Microsoft.Sql/servers/advancedThreatProtectionSettings@2023-08-01",
                    "Default",
                    O(("properties", O(("state", on ? "Enabled" : "Disabled")))),
                    parent: c.Sym(n)
                );
            foreach (var (s, i) in (net?.Subnets ?? []).Select((s, i) => (s, i)))
                c.Arm(
                    n,
                    $"red_{i + 1}",
                    "Microsoft.Sql/servers/virtualNetworkRules@2023-08-01",
                    $"red-{i + 1}",
                    O(("properties", O(("virtualNetworkSubnetId", c.Id(s))))),
                    parent: c.Sym(n)
                );
            foreach (var (from, to, i) in Ranges(c, n, net?.Ips))
                c.Arm(
                    n,
                    $"ip_{i}",
                    "Microsoft.Sql/servers/firewallRules@2023-08-01",
                    $"ip-{i}",
                    O(("properties", O(("startIpAddress", from), ("endIpAddress", to)))),
                    parent: c.Sym(n)
                );
            return;
        }
        c.Tf(
            n,
            null,
            "azurerm_mssql_server",
            c.Base(n)
                .Add("version", "12.0")
                .Add("minimum_tls_version", tls)
                .Add("public_network_access_enabled", access)
                .Add("administrator_login", login)
                .Add("administrator_login_password", password)
                .Add("azuread_administrator", B(("login_username", adminName), ("object_id", adminId), ("azuread_authentication_only", Not(local))))
        );
        c.Tf(
            n,
            "base",
            "azurerm_mssql_database",
            O(
                ("name", c.Name(n, "sqldb")),
                ("server_id", c.Id(n)),
                ("sku_name", sku),
                ("zone_redundant", zones),
                ("short_term_retention_policy", days is null ? null : B(("retention_days", days)))
            )
        );
        if (defender is { } active)
            c.Tf(
                n,
                "amenazas",
                "azurerm_mssql_server_security_alert_policy",
                O(
                    ("server_name", c.P(c.Sym(n), "name", "name")),
                    ("resource_group_name", c.GroupName(c.GroupOf(n))),
                    ("state", active ? "Enabled" : "Disabled")
                )
            );
        foreach (var (s, i) in (net?.Subnets ?? []).Select((s, i) => (s, i)))
            c.Tf(n, $"red_{i + 1}", "azurerm_mssql_virtual_network_rule", O(("name", $"red-{i + 1}"), ("server_id", c.Id(n)), ("subnet_id", c.Id(s))));
        foreach (var (from, to, i) in Ranges(c, n, net?.Ips))
            c.Tf(
                n,
                $"ip_{i}",
                "azurerm_mssql_firewall_rule",
                O(("name", $"ip-{i}"), ("server_id", c.Id(n)), ("start_ip_address", from), ("end_ip_address", to))
            );
    }

    /// <summary>Las bases de datos piden la primera y la última IP en lugar de un prefijo.</summary>
    private static IEnumerable<(object From, object To, int Index)> Ranges(IacContext c, Node n, List<object>? ips)
    {
        var i = 0;
        foreach (var ip in ips ?? [])
        {
            i++;
            if (ip is string s && Net_Cidr(s) is { } r)
                yield return (r.From, r.To, i);
            else
                yield return (ip, ip, i);
        }
    }

    private static (string From, string To)? Net_Cidr(string s) =>
        ArchSimulator.Core.Net.Cidr.TryParse(s, out var x)
            ? (ArchSimulator.Core.Net.Cidr.Ip(x.Base), ArchSimulator.Core.Net.Cidr.Ip((uint)(x.Base + x.Size - 1)))
            : null;

    [GeneratedRegex(@"^(B|GP|MO)_Standard_\w+$")]
    private static partial Regex PostgresSku();

    private static void Postgres(IacContext c, Node n)
    {
        var sku = ExactSku(c, n, PostgresSku(), "SKU exacto, por ejemplo GP_Standard_D4ds_v5.");
        var version = c.NodeParam(n, "version", "versión de PostgreSQL, por ejemplo 17.");
        var zones = c.Flag(n, "zoneRedundant");
        var access = Public(c, n);
        var net = Selected(c, n, subnets: false);
        var local = LocalAuth(c, n);
        if (c.Get(n, "minTls") is { } tls)
            c.Partial(n, $"TLS mínimo {tls}: sin generar. Es un parámetro del servidor (ssl_min_protocol_version).");
        c.Ignore(n, "minTls");
        var days = c.Flag(n, "backup") == true ? c.Number(n, "backup_days", "días de retención de las copias, de 7 a 35.") : null;
        NoCmk(c, n);
        NoGeo(c, n, "Se hace con una réplica de lectura en la otra región.");
        var subnet = c.Ix.Subnet(n) is { } own && c.Has(own) ? own : null;
        Expr? zone = null;
        if (subnet is not null)
        {
            var link = c
                .Ix.LinksOf(n, LinkKind.DnsLink)
                .Concat(c.Ix.LinksOf(n, LinkKind.Association))
                .FirstOrDefault(l => Other(c, l, n) is { Service: "privateDnsZone" });
            var node = link is null
                ? c
                    .Ix.Of("privateDnsZone")
                    .FirstOrDefault(z => z.Get("zoneName")?.EndsWith("postgres.database.azure.com", StringComparison.OrdinalIgnoreCase) == true)
                : Other(c, link, n);
            if (link is not null)
                c.Done(link);
            zone = node is null ? c.NodeParam(n, "private_dns_zone_id", "identificador de la zona DNS privada del servidor.") : c.Id(node);
            access = null;
            c.Ignore(n, "publicNetworkAccess");
        }
        Expr? login = null,
            password = null;
        if (local != false)
        {
            login = c.NodeParam(n, "admin_login", "usuario administrador.");
            password = c.Secret(n, "admin_password", "contraseña del administrador.");
        }
        if (c.Bicep)
        {
            object name,
                tier;
            if (sku is string s)
            {
                var parts = s.Split('_', 2);
                name = parts[1];
                tier = Pick(parts[0], ("B", "Burstable"), ("GP", "GeneralPurpose"), ("MO", "MemoryOptimized"))!;
            }
            else
            {
                var e = (Expr)sku;
                name = e with { Code = $"substring({e.Code}, indexOf({e.Code}, '_') + 1)", Inner = null };
                tier = e with { Code = $"{{ B: 'Burstable', GP: 'GeneralPurpose', MO: 'MemoryOptimized' }}[split({e.Code}, '_')[0]]", Inner = null };
            }
            c.Arm(
                n,
                null,
                "Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01",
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
                            (
                                "authConfig",
                                local is null ? null : O(("activeDirectoryAuth", "Enabled"), ("passwordAuth", local.Value ? "Enabled" : "Disabled"))
                            ),
                            ("backup", days is null ? null : O(("backupRetentionDays", days))),
                            ("highAvailability", zones is null ? null : O(("mode", zones.Value ? "ZoneRedundant" : "Disabled"))),
                            (
                                "network",
                                subnet is not null ? O(("delegatedSubnetResourceId", c.Id(subnet)), ("privateDnsZoneArmResourceId", zone))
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
                    "Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2024-08-01",
                    $"ip-{i}",
                    O(("properties", O(("startIpAddress", from), ("endIpAddress", to)))),
                    parent: c.Sym(n)
                );
            return;
        }
        c.Tf(
            n,
            null,
            "azurerm_postgresql_flexible_server",
            c.Base(n)
                .Add("sku_name", sku)
                .Add("version", version)
                .Add("administrator_login", login)
                .Add("administrator_password", password)
                .Add("backup_retention_days", days)
                .Add("delegated_subnet_id", subnet is null ? null : c.Id(subnet))
                .Add("private_dns_zone_id", zone)
                .Add("public_network_access_enabled", subnet is not null ? false : access)
                .Add(
                    "authentication",
                    local is null
                        ? null
                        : B(
                            ("active_directory_auth_enabled", true),
                            ("password_auth_enabled", local),
                            ("tenant_id", IacContext.Raw("data.azurerm_client_config.actual.tenant_id"))
                        )
                )
                .Add("high_availability", zones == true ? B(("mode", "ZoneRedundant")) : null)
        );
        foreach (var (from, to, i) in Ranges(c, n, net?.Ips))
            c.Tf(
                n,
                $"ip_{i}",
                "azurerm_postgresql_flexible_server_firewall_rule",
                O(("name", $"ip-{i}"), ("server_id", c.Id(n)), ("start_ip_address", from), ("end_ip_address", to))
            );
    }

    private static void Cosmos(IacContext c, Node n)
    {
        var zones = c.Flag(n, "zoneRedundant");
        var access = Public(c, n);
        var net = Selected(c, n);
        var local = LocalAuth(c, n);
        var tls = Tls(c, n, "Tls12");
        var continuous = c.Flag(n, "backup") == true;
        var second = Secondary(c, n);
        NoCmk(c, n);
        if (c.Bicep)
        {
            var locations = new List<Obj> { O(("locationName", c.Loc(n)), ("failoverPriority", 0), ("isZoneRedundant", zones)) };
            if (second is not null)
                locations.Add(O(("locationName", second), ("failoverPriority", 1)));
            c.Arm(
                n,
                null,
                "Microsoft.DocumentDB/databaseAccounts@2024-11-15",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("kind", "GlobalDocumentDB"),
                    (
                        "properties",
                        O(
                            ("databaseAccountOfferType", "Standard"),
                            ("locations", locations.ToArray()),
                            ("disableLocalAuth", Not(local)),
                            ("minimalTlsVersion", tls),
                            ("publicNetworkAccess", EnabledText(access)),
                            ("backupPolicy", continuous ? O(("type", "Continuous")) : null),
                            ("isVirtualNetworkFilterEnabled", net is { Subnets.Count: > 0 } ? true : null),
                            ("virtualNetworkRules", net is { } x ? OptA(x.Subnets.Select(s => O(("id", c.Id(s))))) : null),
                            ("ipRules", net is { } z ? OptA(z.Ips.Select(i => O(("ipAddressOrRange", i)))) : null)
                        )
                    )
                )
            );
            return;
        }
        var geo = new List<Obj> { O(("location", c.Loc(n)), ("failover_priority", 0), ("zone_redundant", zones)) };
        if (second is not null)
            geo.Add(O(("location", second), ("failover_priority", 1)));
        c.Tf(
            n,
            null,
            "azurerm_cosmosdb_account",
            c.Base(n)
                .Add("offer_type", "Standard")
                .Add("kind", "GlobalDocumentDB")
                .Add("local_authentication_enabled", local)
                .Add("minimal_tls_version", tls)
                .Add("public_network_access_enabled", access)
                .Add("is_virtual_network_filter_enabled", net is { Subnets.Count: > 0 } ? true : null)
                .Add("ip_range_filter", net is { } y ? OptA(y.Ips) : null)
                // El nivel de coherencia predeterminado de Azure.
                .Add("consistency_policy", B(("consistency_level", "Session")))
                .Add("geo_location", new Blocks(geo))
                .Add("backup", continuous ? B(("type", "Continuous")) : null)
                .Add("virtual_network_rule", net is { } w ? Many(w.Subnets.Select(s => O(("id", c.Id(s))))) : null)
        );
    }

    [GeneratedRegex(@"^(Balanced|MemoryOptimized|ComputeOptimized|FlashOptimized)_\w+$")]
    private static partial Regex RedisSku();

    private static void Redis(IacContext c, Node n)
    {
        var sku = ExactSku(c, n, RedisSku(), "SKU exacto, por ejemplo Balanced_B5.");
        var zones = c.Flag(n, "zoneRedundant");
        var access = Public(c, n);
        var local = LocalAuth(c, n);
        var tls = Tls(c, n, "1.2");
        if (tls is not null and not "1.2")
            c.Partial(n, "Azure Managed Redis exige TLS 1.2 como mínimo.");
        NoGeo(c, n, "Se hace con un grupo de replicación geográfica entre dos cachés.");
        if (c.Bicep)
        {
            c.Arm(
                n,
                null,
                "Microsoft.Cache/redisEnterprise@2025-07-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("sku", O(("name", sku))),
                    (
                        "properties",
                        O(
                            ("minimumTlsVersion", "1.2"),
                            ("highAvailability", EnabledText(zones)),
                            // Obligatorio en esta versión de la API.
                            ("publicNetworkAccess", EnabledText(access) ?? (object)Undeclared(c, n))
                        )
                    )
                )
            );
            c.Arm(
                n,
                "base",
                "Microsoft.Cache/redisEnterprise/databases@2025-07-01",
                "default",
                O(("properties", O(("clientProtocol", "Encrypted"), ("port", 10000), ("accessKeysAuthentication", EnabledText(local))))),
                parent: c.Sym(n)
            );
        }
        else
            c.Tf(
                n,
                null,
                "azurerm_managed_redis",
                c.Base(n)
                    .Add("sku_name", sku)
                    .Add("high_availability_enabled", zones)
                    .Add("public_network_access", EnabledText(access))
                    .Add("default_database", B(("client_protocol", "Encrypted"), ("access_keys_authentication_enabled", local)))
            );
    }

    private static Expr Undeclared(IacContext c, Node n) => c.NodeParam(n, "publicNetworkAccess", "acceso desde redes públicas.", "Disabled", "Enabled");

    /// <summary>Service Bus y Event Hubs comparten forma.</summary>
    private static void Messaging(IacContext c, Node n)
    {
        var bus = n.Service == "serviceBus";
        if (c.Get(n, "sku") == "Dedicated")
            c.Partial(n, "El nivel Dedicated necesita un clúster dedicado, que no está en el diagrama. Elige el SKU del espacio de nombres.");
        var sku = c.Need(n, "sku", "SKU del espacio de nombres.", "Basic", "Standard", "Premium");
        var premium = sku is "Premium";
        if (c.Flag(n, "zoneRedundant") == false)
            c.Partial(n, "La redundancia de zona es automática en las regiones con zonas y no se puede desactivar.");
        var access = Public(c, n);
        var net = Selected(c, n);
        var local = LocalAuth(c, n);
        var tls = Tls(c, n, "1.2");
        NoGeo(c, n, "Necesita otro espacio de nombres o la replicación geográfica del nivel Premium.");
        object? capacity =
            sku is "Basic" ? null
            : premium ? c.Number(n, "capacity", bus ? "unidades de mensajería: 1, 2, 4, 8 o 16." : "unidades de procesamiento.")
            : bus ? null
            : c.Number(n, "capacity", "unidades de procesamiento.");
        if (c.Bicep)
        {
            var type = bus ? "Microsoft.ServiceBus/namespaces" : "Microsoft.EventHub/namespaces";
            c.Arm(
                n,
                null,
                type + "@2024-01-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("sku", O(("name", sku), ("tier", sku), ("capacity", capacity))),
                    ("properties", O(("disableLocalAuth", Not(local)), ("minimumTlsVersion", tls), ("publicNetworkAccess", EnabledText(access))))
                )
            );
            if (net is { } x)
                c.Arm(
                    n,
                    "redes",
                    type + "/networkRuleSets@2024-01-01",
                    "default",
                    O(
                        (
                            "properties",
                            O(
                                ("publicNetworkAccess", "Enabled"),
                                ("defaultAction", "Deny"),
                                ("virtualNetworkRules", x.Subnets.Select(s => O(("subnet", O(("id", c.Id(s)))))).ToArray()),
                                ("ipRules", x.Ips.Select(i => O(("ipMask", i), ("action", "Allow"))).ToArray())
                            )
                        )
                    ),
                    parent: c.Sym(n)
                );
            return;
        }
        var o = c.Base(n).Add("sku", sku).Add("capacity", capacity).Add("minimum_tls_version", tls).Add("public_network_access_enabled", access);
        if (bus)
            c.Tf(
                n,
                null,
                "azurerm_servicebus_namespace",
                o.Add("local_auth_enabled", local)
                    .Add("premium_messaging_partitions", premium ? 1 : null)
                    .Add(
                        "network_rule_set",
                        net is { } y
                            ? B(
                                ("default_action", "Deny"),
                                ("public_network_access_enabled", true),
                                ("ip_rules", OptA(y.Ips)),
                                ("network_rules", Many(y.Subnets.Select(s => O(("subnet_id", c.Id(s))))))
                            )
                            : null
                    )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_eventhub_namespace",
                o.Add("local_authentication_enabled", local)
                    .Add(
                        "network_rulesets",
                        net is { } z
                            ? B(
                                ("default_action", "Deny"),
                                ("public_network_access_enabled", true),
                                ("ip_rule", Many(z.Ips.Select(i => O(("ip_mask", i), ("action", "Allow"))))),
                                ("virtual_network_rule", Many(z.Subnets.Select(s => O(("subnet_id", c.Id(s))))))
                            )
                            : null
                    )
            );
    }

    private static void EventGrid(IacContext c, Node n)
    {
        if (c.Flag(n, "zoneRedundant") == false)
            c.Partial(n, "La redundancia de zona es automática en las regiones con zonas y no se puede desactivar.");
        var access = Public(c, n);
        var net = Selected(c, n, subnets: false);
        var local = LocalAuth(c, n);
        var tls = Tls(c, n, "1.2");
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.EventGrid/topics@2025-02-15",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("disableLocalAuth", Not(local)),
                            ("minimumTlsVersionAllowed", tls),
                            ("publicNetworkAccess", EnabledText(access)),
                            ("inboundIpRules", net is { } x ? OptA(x.Ips.Select(i => O(("ipMask", i), ("action", "Allow")))) : null)
                        )
                    )
                )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_eventgrid_topic",
                c.Base(n)
                    .Add("local_auth_enabled", local)
                    .Add("minimum_tls_version", tls)
                    .Add("public_network_access_enabled", access)
                    .Add("inbound_ip_rule", net is { } y ? OptA(y.Ips.Select(i => O(("ip_mask", i), ("action", "Allow")))) : null)
            );
    }

    private static void AppConfig(IacContext c, Node n)
    {
        var sku = c.Need(n, "sku", "SKU del almacén.", "Free", "Developer", "Standard", "Premium");
        object lower = sku is string s ? s.ToLowerInvariant() : c.Call(c.Bicep ? "toLower" : "lower", sku);
        var access = Public(c, n);
        var local = LocalAuth(c, n);
        bool? purge = c.Flag(n, "softDelete") == true ? true : null;
        var second = Secondary(c, n);
        if (c.Bicep)
        {
            c.Arm(
                n,
                null,
                "Microsoft.AppConfiguration/configurationStores@2024-06-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("sku", O(("name", lower))),
                    ("properties", O(("disableLocalAuth", Not(local)), ("enablePurgeProtection", purge), ("publicNetworkAccess", EnabledText(access))))
                )
            );
            if (second is not null)
                c.Arm(n, "replica", "Microsoft.AppConfiguration/configurationStores/replicas@2024-06-01", "replica", O(("location", second)), parent: c.Sym(n));
        }
        else
            c.Tf(
                n,
                null,
                "azurerm_app_configuration",
                c.Base(n)
                    .Add("sku", lower)
                    .Add("local_auth_enabled", local)
                    .Add("purge_protection_enabled", purge)
                    .Add("public_network_access", EnabledText(access))
                    .Add("replica", second is null ? null : B(("name", "replica"), ("location", second)))
            );
    }

    private static void Apim(IacContext c, Node n)
    {
        var sku = c.Need(n, "sku", "SKU de API Management.", "Consumption", "Developer", "Basic", "BasicV2", "Standard", "StandardV2", "Premium", "PremiumV2");
        object capacity = sku is "Consumption" ? 0 : c.Number(n, "capacity", "unidades de escala.");
        var zones = c.Zones(n);
        var access = Public(c, n);
        if (access is false)
            c.Partial(n, "Azure no permite crear API Management con el acceso público cerrado: ciérralo cuando exista su private endpoint.");
        if (c.Get(n, "publicNetworkAccess") == "selected")
            c.Partial(n, "Limitar el acceso a redes concretas se hace con directivas o con un NSG.");
        var name = c.Param(new("apim_publisher_name", "Nombre de la organización que publica las API."));
        var mail = c.Param(new("apim_publisher_email", "Correo de contacto de API Management."));
        var injected = c.Ix.Subnet(n) is not null;
        var subnet = OptionalSubnet(c, n);
        var mode =
            subnet is null ? null
            : injected && c.Flag(n, "publicIp") == false ? "Internal"
            : "External";
        c.Ignore(n, "publicIp");
        var identity = IdentityOf(c, n);
        var strict = c.Ix.Def(n)!.Prop("minTls") is not null && c.Get(n, "minTls") is "1.2" or "1.3";
        if (n.Get("minTls") == "1.3")
            c.Partial(n, "Se desactivan TLS 1.0 y 1.1. API Management no permite exigir TLS 1.3 como mínimo.");
        if (c.Bicep)
        {
            const string p = "Microsoft.WindowsAzure.ApiManagement.Gateway.Security.";
            c.Arm(
                n,
                null,
                "Microsoft.ApiManagement/service@2024-05-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("sku", O(("name", sku), ("capacity", capacity))),
                    ("zones", zones),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            ("publisherName", name),
                            ("publisherEmail", mail),
                            ("virtualNetworkType", mode),
                            ("virtualNetworkConfiguration", subnet is null ? null : O(("subnetResourceId", c.Id(subnet)))),
                            (
                                "customProperties",
                                strict
                                    ? O(
                                        (p + "Protocols.Tls10", "False"),
                                        (p + "Protocols.Tls11", "False"),
                                        (p + "Backend.Protocols.Tls10", "False"),
                                        (p + "Backend.Protocols.Tls11", "False")
                                    )
                                    : null
                            )
                        )
                    )
                )
            );
        }
        else
            c.Tf(
                n,
                null,
                "azurerm_api_management",
                c.Base(n)
                    .Add("publisher_name", name)
                    .Add("publisher_email", mail)
                    .Add("sku_name", c.Cat(sku, "_", capacity is int i ? i.ToString(System.Globalization.CultureInfo.InvariantCulture) : capacity))
                    .Add("zones", zones)
                    .Add("identity", identity)
                    .Add("virtual_network_type", mode)
                    .Add("virtual_network_configuration", subnet is null ? null : B(("subnet_id", c.Id(subnet))))
                    .Add(
                        "security",
                        strict
                            ? B(
                                ("frontend_tls10_enabled", false),
                                ("frontend_tls11_enabled", false),
                                ("backend_tls10_enabled", false),
                                ("backend_tls11_enabled", false)
                            )
                            : null
                    )
            );
    }
}
