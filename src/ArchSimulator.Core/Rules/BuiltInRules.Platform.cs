using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Trace;
using static ArchSimulator.Core.Rules.Pillar;
using static ArchSimulator.Core.Rules.Severity;

namespace ArchSimulator.Core.Rules;

public static partial class BuiltInRules
{
    private static IEnumerable<IRule> Platform()
    {
        yield return new Rule(
            "GOV-001",
            "Conectividad separada de las cargas",
            Severity.High,
            Operacion,
            "governance",
            "Pon el hub en una suscripción de conectividad.",
            L + "cloud-adoption-framework/ready/landing-zone/design-area/resource-org-subscriptions",
            ix =>
                ix.Of("azureFirewall", "vpnGateway", "expressRouteGateway")
                    .Select(n =>
                        ix.Governance(n, "subscription") is not { } s
                            ? Dunno($"{n.Name} no está en ninguna suscripción del diagrama.", null, n)
                            : Prop(ix, s, "purpose", In("connectivity"), $"aloja {n.Name} junto a otras cargas.")
                    )
        );
        yield return new Rule(
            "GOV-002",
            "Jerarquía de management groups",
            Severity.Medium,
            Operacion,
            "governance",
            "Coloca las suscripciones bajo management groups.",
            L + "cloud-adoption-framework/ready/landing-zone/design-area/resource-org-management-groups",
            ix =>
                ix.Of("subscription")
                    .Select(s => When(ix.Ancestor(s, "managementGroup") is not null, $"{s.Name} no hereda políticas de ningún management group.", s))
        );
        yield return new Rule(
            "GOV-003",
            "Recursos en resource groups",
            Severity.Low,
            Operacion,
            "governance",
            "Asigna un resource group en el campo «Ámbito» o colócalo dentro.",
            L + "azure-resource-manager/management/overview",
            ix =>
                Evaluator
                    .Workload(ix)
                    .Where(n => ix.Def(n)!.Placement is Placement.Injected or Placement.Paas)
                    .Select(n => When(ix.Governance(n, "resourceGroup") is not null, $"{n.Name} no tiene resource group.", n))
        );
        yield return new Rule(
            "GOV-004",
            "Azure Policy",
            Severity.High,
            Operacion,
            "governance",
            "Asigna iniciativas con efecto deny en los management groups.",
            L + "governance/policy/overview",
            ix =>
                HasWorkload(ix)
                    ? ix.Has("policy")
                        ? Each(ix, "effect", In("deny"), "solo audita: no impide despliegues incorrectos.", "deny", "policy")
                        : [Bad("Nada impide desplegar recursos que incumplan el diseño: falta Azure Policy.")]
                    : []
        );
        yield return new Rule(
            "GOV-005",
            "Región declarada",
            Severity.High,
            Operacion,
            "governance",
            "Indica la región principal de la arquitectura.",
            L + "cloud-adoption-framework/ready/azure-setup-guide/regions",
            ix =>
                HasWorkload(ix)
                    ?
                    [
                        ix.Arch.Meta.PrimaryRegion is { Length: > 0 } || Evaluator.Workload(ix).Where(n => Regional(ix, n)).All(n => ix.Region(n) is not null)
                            ? Ok()
                            : Dunno("No se ha declarado la región principal.", "meta.region"),
                    ]
                    : []
        );
        yield return new Rule(
            "GOV-006",
            "Criticidad y clasificación declaradas",
            Severity.High,
            Operacion,
            "governance",
            "Decláralas: varias reglas dependen de ellas.",
            L + "well-architected/security/data-classification",
            ix =>
                HasWorkload(ix)
                    ?
                    [
                        ix.Arch.Meta is { Criticality: not null, DataClassification: not null }
                            ? Ok()
                            : Dunno("Faltan la criticidad o la clasificación de los datos.", "meta.criticality"),
                    ]
                    : []
        );
        yield return new Rule(
            "GOV-007",
            "Defender for Cloud",
            Severity.High,
            Seguridad,
            "monitoring",
            "Activa los planes de todos los servicios usados.",
            L + "defender-for-cloud/defender-for-cloud-introduction",
            ix =>
                HasWorkload(ix)
                    ? ix.Has("defender")
                        ? Each(ix, "allPlans", True, "hay servicios sin plan de protección.", "true")
                        : [Bad("Falta Defender for Cloud.")]
                    : []
        );
        yield return new Rule(
            "GOV-008",
            "Logs centralizados",
            Severity.Critical,
            Operacion,
            "logging",
            "Añade un workspace de Log Analytics.",
            L + "azure-monitor/logs/workspace-design",
            ix => HasWorkload(ix) ? [When(ix.Has("logAnalytics"), "No hay un destino central para los logs.")] : []
        );
        yield return new Rule(
            "GOV-009",
            "Diagnósticos enviados al workspace",
            Severity.High,
            Operacion,
            "logging",
            "Conecta cada recurso con Log Analytics o asígnalo por Azure Policy.",
            L + "azure-monitor/essentials/diagnostic-settings",
            ix =>
            {
                // Una iniciativa de diagnóstico en Policy cubre todos los recursos.
                var byPolicy = ix.Of("policy").Any(p => (p.Get("initiatives") ?? "").Contains("diagn", StringComparison.OrdinalIgnoreCase));
                return ix.Has("logAnalytics")
                    ? Evaluator
                        .Workload(ix)
                        .Where(n => ix.Def(n) is { Placement: Placement.Paas } or { Id: "azureFirewall" or "applicationGateway" or "frontDoor" or "aks" })
                        .Select(n => When(byPolicy || ix.Linked(n, LinkKind.Diagnostics).Any(), $"{n.Name} no envía sus logs.", n))
                    : [];
            }
        );
        yield return new Rule(
            "GOV-010",
            "Alertas operativas",
            Severity.High,
            Operacion,
            "monitoring",
            "Define alertas con action groups y responsables.",
            L + "well-architected/operational-excellence/observability",
            ix =>
                HasWorkload(ix)
                    ? ix.Has("monitor")
                        ? Each(ix, "alerts", True, "no avisa a nadie cuando algo falla.", "true")
                            .Concat(Each(ix, "serviceHealth", True, "no avisa de incidentes de Azure.", "true"))
                        : [Bad("No hay alertas definidas.")]
                    : []
        );
        yield return new Rule(
            "GOV-011",
            "SIEM para datos sensibles",
            Severity.Medium,
            Seguridad,
            "monitoring",
            "Conecta el workspace a Microsoft Sentinel.",
            L + "sentinel/overview",
            ix => Sensitive(ix) && HasWorkload(ix) ? [When(ix.Has("sentinel"), "La arquitectura trata datos sensibles sin SIEM.")] : []
        );
        yield return new Rule(
            "GOV-012",
            "Retención de logs",
            Severity.Medium,
            Operacion,
            "logging",
            "Conserva al menos 90 días interactivos y archiva según tu normativa.",
            L + "azure-monitor/logs/data-retention-configure",
            ix => Each(ix, "retentionDays", AtLeast(90), "conserva los logs menos de 90 días.", "90")
        );
        yield return new Rule(
            "GOV-013",
            "Telemetría de aplicación",
            Severity.Medium,
            Operacion,
            "monitoring",
            "Instrumenta con OpenTelemetry y Application Insights.",
            L + "azure-monitor/app/opentelemetry-overview",
            ix =>
                ix.Of("appService", "functionApp", "containerApps", "aks", "agentService").Any()
                    ? [When(ix.Has("appInsights"), "Las aplicaciones no emiten trazas a Application Insights.")]
                    : []
        );
        yield return new Rule(
            "GOV-014",
            "Presupuestos con alertas",
            Severity.Medium,
            Coste,
            "governance",
            "Crea un presupuesto por suscripción.",
            L + "cost-management-billing/costs/tutorial-acm-create-budgets",
            ix => Each(ix, "budget", True, "no tiene presupuesto.", "true")
        );
        yield return new Rule(
            "GOV-015",
            "Etiquetas",
            Severity.Low,
            Coste,
            "governance",
            "Etiqueta con propietario, entorno y centro de coste.",
            L + "cloud-adoption-framework/ready/azure-best-practices/resource-tagging",
            ix => Each(ix, "tags", v => v.Length > 0, "", null)
        );
        yield return new Rule(
            "GOV-016",
            "Bloqueo contra borrado",
            Severity.Low,
            Operacion,
            "governance",
            "Aplica un bloqueo CanNotDelete en los grupos con datos o red.",
            L + "azure-resource-manager/management/lock-resources",
            ix => Each(ix, "deleteLock", True, "se puede borrar por accidente.", "true")
        );
        yield return new Rule(
            "GOV-017",
            "Elementos conectados",
            Severity.Low,
            Operacion,
            "governance",
            "Conéctalo o elimínalo.",
            L + "well-architected/architect-role/design-diagrams",
            ix =>
                Evaluator
                    .Workload(ix)
                    // Lo que se ejecuta dentro de una plataforma ya está relacionado con ella.
                    .Where(n => ix.Def(n)!.Id is not ("pod" or "containerApp") || ix.Host(n) == n)
                    .Where(n => ix.Parent(n)?.Service != "virtualHub")
                    .Where(n => ix.Def(n)!.Placement is Placement.Injected or Placement.Paas or Placement.None && !ix.Children(n).Any())
                    .Select(n => When(ix.LinksOf(n).Any(), $"{n.Name} no se relaciona con nada.", n))
        );
        yield return new Rule(
            "GOV-018",
            "Despliegue sin interrupción",
            Severity.Medium,
            Operacion,
            "change",
            "Despliega en un slot e intercambia tras validar.",
            L + "app-service/deploy-staging-slots",
            ix => Each(ix, "deploymentSlots", True, "cada despliegue interrumpe el servicio.", "true")
        );
        yield return new Rule(
            "GOV-019",
            "Azure Policy en AKS",
            Severity.Medium,
            Operacion,
            "governance",
            "Activa el add-on y la línea base de seguridad de pods.",
            L + "governance/policy/concepts/policy-for-kubernetes",
            ix => Each(ix, "policyAddon", True, "admite pods sin restricciones.", "true")
        );
    }
}
