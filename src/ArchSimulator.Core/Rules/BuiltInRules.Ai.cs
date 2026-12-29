using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Trace;
using static ArchSimulator.Core.Rules.Pillar;
using static ArchSimulator.Core.Rules.Severity;

namespace ArchSimulator.Core.Rules;

public static partial class BuiltInRules
{
    private static IEnumerable<IRule> Ai()
    {
        yield return new Rule(
            "AI-001",
            "Identidad propia de cada agente",
            Severity.High,
            Seguridad,
            "ai",
            "Asigna una identidad dedicada con Microsoft Entra Agent ID.",
            "https://learn.microsoft.com/entra/agent-id/",
            ix => Each(ix, "agentIdentity", In("dedicated"), "comparte identidad: no se puede limitar ni auditar por separado.", "dedicated")
        );
        yield return new Rule(
            "AI-002",
            "Servidores MCP autenticados",
            Severity.Critical,
            Seguridad,
            "ai",
            "Usa OAuth con Entra ID, mejor en nombre del usuario.",
            L + "foundry/agents/how-to/mcp-authentication",
            ix => Each(ix, "auth", v => v is not ("none" or "apiKey"), "no identifica a quien lo llama.", "entraObo", "mcpServer")
        );
        yield return new Rule(
            "AI-003",
            "Herramientas MCP en lista permitida",
            Severity.High,
            Seguridad,
            "ai",
            "Declara solo las herramientas que el agente necesita.",
            L + "foundry/agents/how-to/tools/model-context-protocol",
            ix => Each(ix, "toolScope", In("allowlist"), "expone todas las herramientas del servidor.", "allowlist")
        );
        yield return new Rule(
            "AI-004",
            "Aprobación humana de escrituras",
            Severity.Critical,
            Seguridad,
            "ai",
            "Exige aprobación para las acciones que modifican sistemas.",
            L + "cloud-adoption-framework/ai-agents/governance-security-across-organization",
            ix =>
                ix.Of("agentService")
                    .Where(a => a.Get("canWrite") == "true" || ix.LinksOf(a, LinkKind.AgentTool).Any(l => l.Get("access") == "write"))
                    .Select(a =>
                        ix.LinksOf(a, LinkKind.AgentTool).Where(l => l.Get("access") == "write").ToList() is { Count: > 0 } w
                        && w.All(l => l.Get("requiresApproval") == "true")
                            ? Ok(a)
                            : Prop(ix, a, "humanApproval", In("writeActions", "always"), "puede modificar sistemas sin supervisión.", "writeActions")
                    )
        );
        yield return new Rule(
            "AI-005",
            "Capacidad de escritura declarada",
            Severity.High,
            Seguridad,
            "ai",
            "Indica si el agente o la herramienta pueden modificar datos.",
            L + "cloud-adoption-framework/ai-agents/governance-security-across-organization",
            ix => Each(ix, "canWrite", _ => true, "", null)
        );
        yield return new Rule(
            "AI-006",
            "RAG con permisos del usuario",
            Severity.Critical,
            Seguridad,
            "ai",
            "Aplica control de acceso por documento o filtros de seguridad.",
            L + "search/search-document-level-access-overview",
            ix =>
                HasAi(ix)
                    ? Each(
                        ix,
                        "documentAccess",
                        In("native", "securityFilter"),
                        "el agente puede revelar documentos que el usuario no puede ver.",
                        "native",
                        "aiSearch"
                    )
                    : []
        );
        yield return new Rule(
            "AI-007",
            "Guardrails de contenido",
            Severity.Critical,
            Seguridad,
            "ai",
            "Activa los guardrails en cada despliegue.",
            L + "foundry/guardrails/guardrails-overview",
            ix => Each(ix, "contentFilter", v => v != "off", "no filtra contenido dañino.", "default")
        );
        yield return new Rule(
            "AI-008",
            "Protección contra prompt injection",
            Severity.High,
            Seguridad,
            "ai",
            "Activa Prompt Shields para ataques directos y en documentos.",
            L + "ai-services/content-safety/concepts/jailbreak-detection",
            ix => Each(ix, "promptShields", True, "obedece instrucciones ocultas en documentos o herramientas.", "true")
        );
        yield return new Rule(
            "AI-009",
            "Límite de tokens por modelo",
            Severity.Medium,
            Coste,
            "ai",
            "Fija una cuota de TPM por despliegue.",
            L + "foundry/openai/how-to/quota",
            ix => Each(ix, "tpmLimit", AtLeast(1), "el gasto no tiene límite.", null)
        );
        yield return new Rule(
            "AI-010",
            "AI Gateway entre consumidores y modelos",
            Severity.Medium,
            Operacion,
            "ai",
            "Centraliza cuotas, métricas y conmutación con API Management.",
            L + "api-management/genai-gateway-capabilities",
            ix =>
                ix.Of("foundryModel").Count()
                    + ix.Arch.Links.Where(l => l.Kind == LinkKind.Traffic && ix.Node(l.To) is { } t && ix.Host(t).Service == "foundryAccount")
                        .Select(l => l.From)
                        .Distinct()
                        .Count()
                >= 4
                    ? [When(ix.Has("aiGateway"), "Varios consumidores usan los modelos sin un punto común de control.", [.. ix.Of("foundryModel")])]
                    : []
        );
        yield return new Rule(
            "AI-011",
            "Límites de tokens en el gateway",
            Severity.High,
            Coste,
            "ai",
            "Aplica la directiva llm-token-limit.",
            L + "api-management/llm-token-limit-policy",
            ix => Each(ix, "tokenLimits", True, "un consumidor puede agotar la capacidad.", "true")
        );
        yield return new Rule(
            "AI-012",
            "Evaluación antes de publicar",
            Severity.High,
            Operacion,
            "ai",
            "Evalúa calidad, seguridad y uso de herramientas en cada versión.",
            L + "foundry/concepts/observability",
            ix => Each(ix, "evaluations", True, "se publica sin medir calidad ni seguridad.", "true")
        );
        yield return new Rule(
            "AI-013",
            "Trazas de agentes",
            Severity.High,
            Operacion,
            "logging",
            "Envía las trazas a Application Insights.",
            L + "foundry/observability/concepts/trace-agent-concept",
            ix => Each(ix, "tracing", True, "no se puede reconstruir qué hizo ni por qué.", "true")
        );
        yield return new Rule(
            "AI-014",
            "Pasos por ejecución limitados",
            Severity.Medium,
            Coste,
            "ai",
            "Fija un máximo de iteraciones y un tiempo límite.",
            L + "cloud-adoption-framework/ai-agents/governance-security-across-organization",
            ix => Each(ix, "maxSteps", AtLeast(1), "un bucle puede consumir sin límite.", null)
        );
        yield return new Rule(
            "AI-015",
            "Agentes sin roles amplios",
            Severity.Critical,
            Seguridad,
            "ai",
            "Concede solo roles de datos sobre recursos concretos.",
            L + "role-based-access-control/best-practices",
            ix =>
                ix.Of("agentService")
                    .SelectMany(a =>
                        ix.Linked(a, LinkKind.Association, "managedIdentity")
                            .Prepend(a)
                            .SelectMany(p => ix.LinksOf(p, LinkKind.Rbac).Where(l => l.From == p.Id && l.Get("role") is not null))
                            .Select(l => new Check(
                                Broad(l.Get("role")!) || ix.Node(l.To)?.Service is "subscription" or "managementGroup" or "tenant"
                                    ? RuleStatus.Fail
                                    : RuleStatus.Pass,
                                [a.Id, l.Id],
                                $"{a.Name} tiene «{l.Get("role")}» sobre {ix.Node(l.To)?.Name}."
                            ))
                    )
        );
        yield return new Rule(
            "AI-016",
            "Estado del agente en recursos propios",
            Severity.High,
            Seguridad,
            "dataProtection",
            "Usa la configuración estándar con tu Cosmos DB, Storage y AI Search.",
            L + "foundry/agents/concepts/standard-agent-setup",
            ix =>
                Sensitive(ix)
                    ? Each(
                        ix,
                        "setup",
                        In("customerOwned"),
                        "guarda conversaciones en almacenamiento gestionado por Microsoft.",
                        "customerOwned",
                        "agentService"
                    )
                    : []
        );
        yield return new Rule(
            "AI-017",
            "Agentes dentro de la red privada",
            Severity.High,
            Seguridad,
            "network",
            "Integra Agent Service con una subnet delegada en Microsoft.App/environments.",
            L + "foundry/agents/how-to/virtual-networks",
            ix =>
                Sensitive(ix) || ix.Has("privateEndpoint")
                    ? ix.Of("agentService")
                        .Select(a => When(ix.IntegrationSubnet(a) is not null, $"{a.Name} no está integrado en la VNet: no alcanza los private endpoints.", a))
                    : []
        );
        yield return new Rule(
            "AI-018",
            "Residencia de datos en la inferencia",
            Severity.High,
            Seguridad,
            "dataProtection",
            "Usa despliegues regionales o Data Zone.",
            L + "foundry/foundry-models/concepts/deployment-types",
            ix =>
                Sensitive(ix)
                    ? Each(
                        ix,
                        "deploymentType",
                        v => !v.StartsWith("global", StringComparison.OrdinalIgnoreCase),
                        "puede procesar datos sensibles en cualquier región del mundo.",
                        "dataZoneStandard"
                    )
                    : []
        );
        yield return new Rule(
            "AI-019",
            "Versión de modelo controlada",
            Severity.Medium,
            Operacion,
            "change",
            "Fija la versión y actualiza después de evaluar.",
            L + "foundry/foundry-models/concepts/model-versions",
            ix => Each(ix, "upgradePolicy", v => v != "auto", "el modelo puede cambiar sin pasar por evaluación.", "onExpiry")
        );
        yield return new Rule(
            "AI-020",
            "Procedencia de los servidores MCP",
            Severity.High,
            Seguridad,
            "supplier",
            "Usa servidores propios o verificados y revisa sus cambios.",
            L + "foundry/agents/how-to/tools/model-context-protocol",
            ix => Each(ix, "trust", In("firstParty", "verifiedThirdParty"), "su código y sus descripciones no están verificados.", null)
        );
        yield return new Rule(
            "AI-021",
            "Registro de llamadas MCP",
            Severity.High,
            Operacion,
            "logging",
            "Registra identidad, herramienta, argumentos y resultado.",
            L + "api-management/mcp-server-overview",
            ix => Each(ix, "logging", True, "no deja rastro de las acciones de los agentes.", "true", "mcpServer")
        );
        yield return new Rule(
            "AI-022",
            "Acceso a datos en nombre del usuario",
            Severity.High,
            Seguridad,
            "ai",
            "Usa OBO para que se apliquen los permisos del usuario.",
            "https://learn.microsoft.com/entra/agent-id/agent-on-behalf-of-oauth-flow",
            ix =>
                ix.Of("agentService")
                    .Where(a => a.Get("handlesSensitiveData") == "true")
                    .Select(a => Prop(ix, a, "userContext", In("obo"), "accede a datos sensibles con permisos propios, no con los del usuario.", "obo"))
        );
        yield return new Rule(
            "AI-023",
            "Defender para cargas de IA",
            Severity.Medium,
            Seguridad,
            "monitoring",
            "Activa la protección contra amenazas de IA.",
            L + "defender-for-cloud/ai-threat-protection",
            ix => HasAi(ix) ? Each(ix, "aiThreatProtection", True, "no detecta ataques contra modelos y agentes.", "true") : []
        );
    }
}
