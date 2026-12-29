using System.Text.RegularExpressions;
using ArchSimulator.Core.Model;
using static ArchSimulator.Core.Iac.V;

namespace ArchSimulator.Core.Iac;

// IA, identidad, operación y gobierno.
internal static partial class Emitters
{
    private const string Ai = "Microsoft.CognitiveServices/accounts";
    private const string AiVersion = "@2025-06-01";

    private static void Foundry(IacContext c, Node n)
    {
        // La subnet de los agentes se declara en el agente, pero en Azure es de la cuenta.
        var agent = c.Ix.Children(n).Where(x => x.Service == "agentService").Append(n).Select(x => OptionalSubnet(c, x)).FirstOrDefault(s => s is not null);
        Account(c, n, "AIServices", agent);
    }

    private static void ContentSafety(IacContext c, Node n) => Account(c, n, "ContentSafety", null);

    private static void Account(IacContext c, Node n, string kind, Node? agents)
    {
        var foundry = kind == "AIServices";
        var access = Public(c, n);
        var net = Selected(c, n);
        var local = LocalAuth(c, n);
        if (foundry)
            NoCmk(c, n);
        // Los proyectos necesitan que la cuenta tenga identidad.
        var identity = foundry ? IdentityOf(c, n, always: c.Ix.Children(n).Any(x => x.Service == "foundryProject")) : null;
        var name = c.Name(n);
        if (c.Bicep)
            c.Arm(
                n,
                null,
                Ai + AiVersion,
                name,
                O(
                    ("location", c.Loc(n)),
                    ("kind", kind),
                    ("sku", O(("name", "S0"))),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            // Sin subdominio propio no hay private endpoint ni autenticación de Entra.
                            ("customSubDomainName", name),
                            ("allowProjectManagement", foundry ? true : null),
                            ("disableLocalAuth", Not(local)),
                            ("publicNetworkAccess", EnabledText(access)),
                            (
                                "networkAcls",
                                net is { } x
                                    ? O(
                                        ("defaultAction", "Deny"),
                                        ("virtualNetworkRules", x.Subnets.Select(s => O(("id", c.Id(s)))).ToArray()),
                                        ("ipRules", x.Ips.Select(i => O(("value", i))).ToArray())
                                    )
                                    : null
                            ),
                            (
                                "networkInjections",
                                agents is null ? null : A(O(("scenario", "agent"), ("subnetArmId", c.Id(agents)), ("useMicrosoftManagedNetwork", false)))
                            )
                        )
                    )
                )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_cognitive_account",
                c.Base(n)
                    .Add("kind", kind)
                    .Add("sku_name", "S0")
                    .Add("custom_subdomain_name", name)
                    .Add("project_management_enabled", foundry ? true : null)
                    .Add("local_auth_enabled", local)
                    .Add("public_network_access_enabled", access)
                    .Add("identity", identity)
                    .Add(
                        "network_acls",
                        net is { } y
                            ? B(
                                ("default_action", "Deny"),
                                ("ip_rules", OptA(y.Ips)),
                                ("virtual_network_rules", Many(y.Subnets.Select(s => O(("subnet_id", c.Id(s))))))
                            )
                            : null
                    )
                    .Add("network_injection", agents is null ? null : B(("scenario", "agent"), ("subnet_id", c.Id(agents))))
            );
    }

    private static Node? AccountOf(IacContext c, Node n)
    {
        if (c.Ix.Parent(n) is { Service: "foundryAccount" } a && c.Has(a))
            return a;
        Skip(c, n, "Tiene que estar dentro de una cuenta de Microsoft Foundry.");
        return null;
    }

    private static void FoundryProject(IacContext c, Node n)
    {
        if (AccountOf(c, n) is not { } account)
            return;
        var identity = IdentityOf(c, n, always: true);
        if (c.Bicep)
            c.Arm(
                n,
                null,
                Ai + "/projects" + AiVersion,
                c.Name(n),
                O(("location", c.Loc(n)), ("identity", identity), ("properties", O())),
                parent: c.Sym(account)
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_cognitive_account_project",
                O(("name", c.Name(n)), ("cognitive_account_id", c.Id(account)), ("location", c.Loc(n)), ("identity", identity))
            );
    }

    [GeneratedRegex(@"^([A-Za-z][\w.-]*)[\s:@,]+(\d[\w.-]*)$")]
    private static partial Regex ModelVersion();

    private static void FoundryModel(IacContext c, Node n)
    {
        if (AccountOf(c, n) is not { } account)
            return;
        var text = c.Get(n, "model");
        object model,
            version;
        if (text is not null && ModelVersion().Match(text) is { Success: true } m)
            (model, version) = (m.Groups[1].Value, m.Groups[2].Value);
        else
            (model, version) = (c.NodeParam(n, "model_name", "nombre del modelo."), c.NodeParam(n, "model_version", "versión del modelo."));
        object format =
            model is string s && Regex.IsMatch(s, @"^(gpt-|o\d|text-embedding-)", RegexOptions.IgnoreCase)
                ? "OpenAI"
                : c.NodeParam(n, "model_format", "publicador del modelo, por ejemplo OpenAI.");
        var deployment = c.Get(n, "deploymentType");
        object sku = deployment is null
            ? c.NodeParam(
                n,
                "deployment_type",
                "tipo de despliegue.",
                "Standard",
                "DataZoneStandard",
                "GlobalStandard",
                "ProvisionedManaged",
                "DataZoneProvisionedManaged",
                "GlobalProvisionedManaged"
            )
            : Pick(
                deployment,
                ("standard", "Standard"),
                ("dataZoneStandard", "DataZoneStandard"),
                ("globalStandard", "GlobalStandard"),
                ("provisioned", "ProvisionedManaged"),
                ("dataZoneProvisioned", "DataZoneProvisionedManaged"),
                ("globalProvisioned", "GlobalProvisionedManaged")
            )!;
        // En los aprovisionados la capacidad son unidades, no miles de tokens.
        var provisioned = deployment?.Contains("rovisioned", StringComparison.Ordinal) == true;
        var limit = provisioned ? null : c.Int(n, "tpmLimit");
        object capacity = limit is { } l ? l : c.Number(n, "capacity", provisioned ? "unidades de rendimiento aprovisionadas." : "miles de tokens por minuto.");
        var upgrade = Pick(
            c.Get(n, "upgradePolicy"),
            ("manual", "NoAutoUpgrade"),
            ("onExpiry", "OnceCurrentVersionExpired"),
            ("auto", "OnceNewDefaultVersionAvailable")
        );
        switch (n.Get("contentFilter"))
        {
            case "custom":
                c.Partial(n, "Guardrails de contenido propios: sin generar. Se aplica el filtro predeterminado hasta que asignes el tuyo.");
                break;
            case "off":
                c.Partial(n, "Desactivar los guardrails necesita la aprobación de Microsoft: se aplica el filtro predeterminado.");
                break;
        }
        c.Ignore(n, "contentFilter");
        // Una cuenta solo admite un cambio de despliegue a la vez.
        var previous = c.Ix.Children(account).Where(x => x.Service == "foundryModel" && x != n && c.Has(x)).Select(x => c.Sym(x)).LastOrDefault();
        string[]? after = previous is null ? null : [previous];
        if (c.Bicep)
            c.Arm(
                n,
                null,
                Ai + "/deployments" + AiVersion,
                c.Name(n),
                O(
                    ("sku", O(("name", sku), ("capacity", capacity))),
                    ("properties", O(("model", O(("format", format), ("name", model), ("version", version))), ("versionUpgradeOption", upgrade)))
                ),
                parent: c.Sym(account),
                after: after
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_cognitive_deployment",
                O(
                    ("name", c.Name(n)),
                    ("cognitive_account_id", c.Id(account)),
                    ("version_upgrade_option", upgrade),
                    ("model", B(("format", format), ("name", model), ("version", version))),
                    ("sku", B(("name", sku), ("capacity", capacity)))
                ),
                after: after
            );
    }

    private static readonly string[] SearchSkus = ["free", "basic", "standard", "standard2", "standard3", "storage_optimized_l1", "storage_optimized_l2"];

    private static void AiSearch(IacContext c, Node n)
    {
        var declared = c.Get(n, "sku")?.ToLowerInvariant();
        declared = Pick(declared, ("s1", "standard"), ("s2", "standard2"), ("s3", "standard3"), ("l1", "storage_optimized_l1"), ("l2", "storage_optimized_l2"))
            ?? declared;
        object sku = declared is not null && SearchSkus.Contains(declared) ? declared : c.NodeParam(n, "sku", "nivel de AI Search.", SearchSkus);
        var replicas = c.Int(n, "instances");
        var access = Public(c, n);
        var net = Selected(c, n, subnets: false);
        var local = LocalAuth(c, n);
        var identity = IdentityOf(c, n);
        NoCmk(c, n);
        if (c.Get(n, "documentAccess") is not null and not "none")
            c.Partial(n, "El filtrado por permisos del usuario se configura en cada índice.");
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.Search/searchServices@2025-05-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("sku", O(("name", sku))),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            ("replicaCount", replicas),
                            ("disableLocalAuth", Not(local)),
                            // Con claves permitidas también se aceptan identidades de Entra.
                            ("authOptions", local == true ? O(("aadOrApiKey", O(("aadAuthFailureMode", "http403")))) : null),
                            (
                                "publicNetworkAccess",
                                access is null ? null
                                : access.Value ? "Enabled"
                                : "Disabled"
                            ),
                            ("networkRuleSet", net is { } x ? O(("ipRules", x.Ips.Select(i => O(("value", i))).ToArray())) : null)
                        )
                    )
                )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_search_service",
                c.Base(n)
                    .Add("sku", sku)
                    .Add("replica_count", replicas)
                    .Add("local_authentication_enabled", local)
                    .Add("authentication_failure_mode", local == true ? "http403" : null)
                    .Add("public_network_access_enabled", access)
                    .Add("allowed_ips", net is { } y ? OptA(y.Ips) : null)
                    .Add("identity", identity)
            );
    }

    private static void ManagedIdentity(IacContext c, Node n)
    {
        if (c.Bicep)
            c.Arm(n, null, "Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30", c.Name(n), O(("location", c.Loc(n))));
        else
            c.Tf(n, null, "azurerm_user_assigned_identity", c.Base(n));
    }

    private static void LogAnalytics(IacContext c, Node n)
    {
        var days = c.Int(n, "retentionDays");
        var local = LocalAuth(c, n);
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.OperationalInsights/workspaces@2025-02-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("sku", O(("name", "PerGB2018"))),
                            ("retentionInDays", days),
                            ("features", local is null ? null : O(("disableLocalAuth", Not(local))))
                        )
                    )
                )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_log_analytics_workspace",
                c.Base(n).Add("sku", "PerGB2018").Add("retention_in_days", days).Add("local_authentication_enabled", local)
            );
    }

    private static void AppInsights(IacContext c, Node n)
    {
        var local = LocalAuth(c, n);
        var link = c.Ix.LinksOf(n).FirstOrDefault(l => l.Kind is LinkKind.Association or LinkKind.Diagnostics && Other(c, l, n) is { Service: "logAnalytics" });
        if (link is not null)
            c.Done(link);
        var workspace = link is null ? c.NodeParam(n, "workspace_id", "identificador del área de Log Analytics.") : c.Id(Other(c, link, n)!);
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.Insights/components@2020-02-02",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("kind", "web"),
                    ("properties", O(("Application_Type", "web"), ("WorkspaceResourceId", workspace), ("DisableLocalAuth", Not(local))))
                )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_application_insights",
                c.Base(n).Add("application_type", "web").Add("workspace_id", workspace).Add("local_authentication_enabled", local)
            );
    }

    private static void Sentinel(IacContext c, Node n)
    {
        var link = c.Ix.LinksOf(n).FirstOrDefault(l => Other(c, l, n) is { Service: "logAnalytics" });
        if (link is null)
        {
            Skip(c, n, "Se activa sobre un área de Log Analytics: conéctalo a una.");
            return;
        }
        c.Done(link);
        var logs = Other(c, link, n)!;
        if (c.Bicep)
            c.ArmAs(
                logs,
                c.Sym(n),
                "Microsoft.SecurityInsights/onboardingStates@2024-03-01",
                "default",
                O(("properties", O())),
                null,
                c.Sym(logs),
                false,
                null
            );
        else
            c.Tf(n, null, "azurerm_sentinel_log_analytics_workspace_onboarding", O(("workspace_id", c.Id(logs))));
    }

    private static void RecoveryVault(IacContext c, Node n)
    {
        var immutable = c.Flag(n, "immutability");
        if (immutable == true)
            c.Partial(n, "La inmutabilidad se activa sin bloquear. Bloquearla es irreversible: hazlo cuando lo hayas comprobado.");
        var soft = c.Flag(n, "softDelete");
        if (soft == false)
            c.Partial(n, "Azure ya no permite crear almacenes sin borrado reversible.");
        var cross = c.Flag(n, "crossRegionRestore");
        c.Partial(n, "Las políticas de copia y los elementos protegidos no están en el diagrama.");
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.RecoveryServices/vaults@2024-10-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("sku", O(("name", "RS0"), ("tier", "Standard"))),
                    (
                        "properties",
                        O(
                            ("publicNetworkAccess", c.NodeParam(n, "public_network_access", "acceso desde redes públicas.", "Disabled", "Enabled")),
                            (
                                "securitySettings",
                                Opt(
                                    ("immutabilitySettings", immutable == true ? O(("state", "Unlocked")) : null),
                                    ("softDeleteSettings", soft == true ? O(("softDeleteState", "Enabled")) : null)
                                )
                            ),
                            (
                                "redundancySettings",
                                cross == true ? O(("standardTierStorageRedundancy", "GeoRedundant"), ("crossRegionRestore", "Enabled")) : null
                            )
                        )
                    )
                )
            );
        else
            c.Tf(
                n,
                null,
                "azurerm_recovery_services_vault",
                c.Base(n)
                    .Add("sku", "Standard")
                    .Add("immutability", immutable == true ? "Unlocked" : null)
                    .Add("storage_mode_type", cross == true ? "GeoRedundant" : null)
                    .Add("cross_region_restore_enabled", cross == true ? true : null)
            );
    }

    private static void Monitor(IacContext c, Node n)
    {
        var alerts = c.Flag(n, "alerts");
        var health = c.Flag(n, "serviceHealth");
        if (alerts != true && health != true)
        {
            Skip(c, n, "No declara alertas ni avisos de Service Health.");
            return;
        }
        if (alerts == true)
            c.Partial(n, "Se crea el grupo de acciones. Las métricas y los umbrales de cada alerta no están en el diagrama.");
        var mail = c.NodeParam(n, "email", "correo que recibe las alertas.");
        if (c.Options.SingleGroup && health == true)
            health = null;
        if (c.Bicep)
        {
            c.Arm(
                n,
                null,
                "Microsoft.Insights/actionGroups@2023-01-01",
                c.Name(n),
                O(
                    ("location", "global"),
                    (
                        "properties",
                        O(
                            ("enabled", true),
                            ("groupShortName", "alertas"),
                            ("emailReceivers", A(O(("name", "principal"), ("emailAddress", mail), ("useCommonAlertSchema", true))))
                        )
                    )
                )
            );
            if (health == true)
                c.Arm(
                    n,
                    "service_health",
                    "Microsoft.Insights/activityLogAlerts@2020-10-01",
                    c.Name(n, "service-health"),
                    O(
                        ("location", "global"),
                        (
                            "properties",
                            O(
                                ("enabled", true),
                                ("scopes", A(IacContext.Raw("subscription().id"))),
                                ("condition", O(("allOf", A(O(("field", "category"), ("equals", "ServiceHealth")))))),
                                ("actions", O(("actionGroups", A(O(("actionGroupId", c.Id(n)))))))
                            )
                        )
                    )
                );
            return;
        }
        c.Tf(
            n,
            null,
            "azurerm_monitor_action_group",
            c.Base(n, location: false)
                .Add("short_name", "alertas")
                .Add("email_receiver", B(("name", "principal"), ("email_address", mail), ("use_common_alert_schema", true)))
        );
        if (health == true)
            c.Tf(
                n,
                "service_health",
                "azurerm_monitor_activity_log_alert",
                c.Base(n, c.Name(n, "service-health"), location: false)
                    .Add("location", "global")
                    .Add("scopes", A(SubscriptionId(c, c.GroupOf(n).Sub)))
                    .Add("criteria", B(("category", "ServiceHealth")))
                    .Add("action", B(("action_group_id", c.Id(n))))
            );
    }

    private static Expr SubscriptionId(IacContext c, Sub s) => c.Cat("/subscriptions/", new Expr($"var.{c.SubscriptionParam(s)}", [], [s.IdParam]));

    /// <summary>Recurso que pertenece a la suscripción y no a un grupo.</summary>
    private static string Governance(IacContext c, Sub sub, string symbol, string type, object? name, Obj body, string[]? after = null)
    {
        c.Add(
            new(symbol, type, name, body)
            {
                Sub = sub,
                Family = "gobierno",
                DependsOn = after ?? [],
            }
        );
        return symbol;
    }

    private static string Slugged(string s) =>
        Regex.Replace(s.Normalize(System.Text.NormalizationForm.FormD), @"\p{Mn}", "") is var plain
            ? Regex.Replace(plain.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-') is var slug && slug.Length > 60
                ? slug[..60].Trim('-')
                : slug
            : s;

    private static void Policy(IacContext c, Node n)
    {
        c.Ignore(n, "effect");
        var names = (c.Get(n, "initiatives") ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (names.Length == 0)
        {
            Skip(c, n, "No declara ninguna iniciativa que asignar.");
            return;
        }
        if (n.Get("effect") is not null)
            c.Partial(n, "El efecto lo fija cada iniciativa o sus parámetros: revísalo en la definición.");
        var i = 0;
        foreach (var name in names)
        {
            i++;
            var id = c.NodeParam(n, $"definition_{i}", $"identificador de la definición de «{name}».");
            foreach (var sub in c.Subs)
            {
                var symbol = c.Sym(n, $"{i}_{sub.Symbol}");
                var slug = Slugged(name) is { Length: > 0 } x ? x : $"iniciativa-{i}";
                if (c.Bicep)
                    Governance(
                        c,
                        sub,
                        symbol,
                        "Microsoft.Authorization/policyAssignments@2024-04-01",
                        slug,
                        O(
                            ("location", c.Param(new("location", "Región principal.") { Default = Region(c) })),
                            ("identity", O(("type", "SystemAssigned"))),
                            ("properties", O(("displayName", name), ("policyDefinitionId", id)))
                        )
                    );
                else
                    Governance(
                        c,
                        sub,
                        symbol,
                        "azurerm_subscription_policy_assignment",
                        null,
                        O(
                            ("name", slug),
                            ("display_name", name),
                            ("subscription_id", SubscriptionId(c, sub)),
                            ("policy_definition_id", id),
                            ("location", c.Param(new("location", "Región principal.") { Default = Region(c) })),
                            ("identity", B(("type", "SystemAssigned")))
                        )
                    );
            }
        }
        c.Partial(n, "Las iniciativas que corrigen recursos necesitan que des permisos a la identidad de la asignación.");
    }

    private static string? Region(IacContext c) => c.Arch.Meta.PrimaryRegion?.Trim().ToLowerInvariant() is { Length: > 0 } p ? p : null;

    /// <summary>Plan de Defender for Cloud que protege cada servicio.</summary>
    private static readonly (string Plan, string[] Services)[] DefenderPlans =
    [
        ("VirtualMachines", ["vm", "vmss"]),
        ("AppServices", ["appService", "functionApp", "logicApp"]),
        ("Containers", ["aks", "acr"]),
        ("SqlServers", ["sqlDatabase", "sqlManagedInstance"]),
        ("OpenSourceRelationalDatabases", ["postgres", "mysql"]),
        ("CosmosDbs", ["cosmosDb"]),
        ("StorageAccounts", ["storage", "azureFiles"]),
        ("KeyVaults", ["keyVault"]),
    ];

    private static void Defender(IacContext c, Node n)
    {
        var all = c.Flag(n, "allPlans") == true;
        var ai = c.Flag(n, "aiThreatProtection") == true;
        if (!all && !ai)
        {
            Skip(c, n, "No declara ningún plan activo.");
            return;
        }
        foreach (var sub in c.Subs)
        {
            var services = c.Arch.Nodes.Where(x => c.Has(x) && InGroup(x.Service) && c.GroupOf(x).Sub == sub).Select(x => x.Service).ToHashSet();
            var plans = all ? DefenderPlans.Where(p => p.Services.Any(services.Contains)).Select(p => p.Plan).Append("Arm").ToList() : [];
            if (ai && services.Contains("foundryAccount"))
                plans.Add("AI");
            // Defender rechaza cambios simultáneos en la misma suscripción.
            string? previous = null;
            foreach (var plan in plans)
            {
                var symbol = c.Sym(n, $"{plan.ToLowerInvariant()}_{sub.Symbol}");
                previous = c.Bicep
                    ? Governance(
                        c,
                        sub,
                        symbol,
                        "Microsoft.Security/pricings@2024-01-01",
                        plan,
                        O(("properties", O(("pricingTier", "Standard")))),
                        previous is null ? null : [previous]
                    )
                    : Governance(
                        c,
                        sub,
                        symbol,
                        "azurerm_security_center_subscription_pricing",
                        null,
                        O(("resource_type", plan), ("tier", "Standard")),
                        previous is null ? null : [previous]
                    );
            }
        }
        c.Partial(n, "Se activan los planes de los servicios del diagrama con el subplan predeterminado. Tienen coste: revísalo antes.");
    }
}
