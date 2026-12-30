using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Trace;
using static ArchSimulator.Core.Rules.Pillar;
using static ArchSimulator.Core.Rules.Severity;

namespace ArchSimulator.Core.Rules;

public static partial class BuiltInRules
{
    private static IEnumerable<IRule> Reliability()
    {
        yield return new Rule(
            "REL-001",
            "Redundancia de zona",
            Severity.High,
            Fiabilidad,
            "availability",
            "Activa la redundancia de zona. En muchos servicios solo se elige al crearlos.",
            L + "reliability/availability-zones-overview",
            ix => Each(ix, "zoneRedundant", True, "no resiste la caída de una zona.", "true")
        );
        yield return new Rule(
            "REL-002",
            "Cómputo repartido en zonas",
            Severity.High,
            Fiabilidad,
            "availability",
            "Reparte las instancias en tres zonas.",
            L + "reliability/availability-zones-overview",
            ix => Each(ix, "zones", AtLeast(2), "todas las instancias están en una zona.", "3")
        );
        yield return new Rule(
            "REL-003",
            "SKU de producción",
            Severity.High,
            Fiabilidad,
            "availability",
            "Cambia a un nivel con SLA y redundancia.",
            L + "well-architected/reliability/redundancy",
            ix =>
                ix.Arch.Nodes.Where(n =>
                        ix.Def(n)?.Prop("sku") is not null
                        && ix.Applies(n, "sku")
                        && n.Service != "storage"
                        && n.Service is not ("azureFirewall" or "bastion" or "keyVault" or "vm" or "vmss" or "azureFiles")
                    )
                    .Select(n => Prop(ix, n, "sku", v => !NonProd(n.Service, v), $"«{n.Get("sku")}» no es un nivel de producción."))
        );
        yield return new Rule(
            "REL-004",
            "Más de una instancia",
            Severity.High,
            Fiabilidad,
            "availability",
            "Usa al menos dos instancias, o tres si repartes en zonas.",
            L + "well-architected/reliability/redundancy",
            ix => Each(ix, "instances", AtLeast(2), "una sola instancia es un punto único de fallo.", "3")
        );
        yield return new Rule(
            "REL-005",
            "Copias de seguridad",
            Severity.Critical,
            Fiabilidad,
            "backup",
            "Define la retención según el RPO.",
            L + "well-architected/reliability/disaster-recovery",
            ix => Each(ix, "backup", True, "no tiene copia de seguridad.", "true")
        );
        yield return new Rule(
            "REL-006",
            "Objetivos de recuperación declarados",
            Severity.High,
            Fiabilidad,
            "continuity",
            "Acuerda RTO y RPO con negocio y decláralos en la arquitectura.",
            L + "well-architected/reliability/metrics",
            ix =>
                HasWorkload(ix)
                    ? [ix.Arch.Meta is { RtoHours: not null, RpoHours: not null } ? Ok() : Dunno("La arquitectura no declara RTO y RPO.", "meta.rto")]
                    : []
        );
        yield return new Rule(
            "REL-007",
            "Segunda región para cargas críticas",
            Severity.High,
            Fiabilidad,
            "continuity",
            "Define una región secundaria y el procedimiento de conmutación.",
            L + "well-architected/reliability/regions-availability-zones",
            ix =>
                ix.Arch.Meta is { Criticality: "missionCritical" } or { RtoHours: < 4 } && HasWorkload(ix)
                    ? [When(!string.IsNullOrWhiteSpace(ix.Arch.Meta.SecondaryRegion), "La criticidad o el RTO exigen una región secundaria y no hay ninguna.")]
                    : []
        );
        yield return new Rule(
            "REL-008",
            "Datos replicados en otra región",
            Severity.High,
            Fiabilidad,
            "continuity",
            "Activa la geo-replicación del servicio.",
            L + "well-architected/reliability/disaster-recovery",
            ix =>
                Critical(ix) || ix.Arch.Meta.RpoHours is < 1 || !string.IsNullOrWhiteSpace(ix.Arch.Meta.SecondaryRegion)
                    ? Each(
                        ix,
                        "geoReplication",
                        True,
                        "una caída regional deja los datos inaccesibles.",
                        "true",
                        "sqlDatabase",
                        "sqlManagedInstance",
                        "postgres",
                        "mysql",
                        "cosmosDb",
                        "netAppFiles"
                    )
                    : []
        );
        yield return new Rule(
            "REL-009",
            "Redundancia de Storage",
            Severity.High,
            Fiabilidad,
            "availability",
            "Usa ZRS o GZRS.",
            L + "storage/common/storage-redundancy",
            ix => Each(ix, "sku", v => v is "ZRS" or "GZRS" or "RA-GZRS", "no resiste la caída de una zona.", "ZRS", "storage", "azureFiles")
        );
        yield return new Rule(
            "REL-010",
            "Sondas de estado",
            Severity.Medium,
            Fiabilidad,
            "monitoring",
            "Configura el health check.",
            L + "app-service/monitor-instances-health-check",
            ix => Each(ix, "healthCheck", True, "no detecta instancias averiadas.", "true")
        );
        yield return new Rule(
            "REL-011",
            "Copias inmutables",
            Severity.High,
            Seguridad,
            "backup",
            "Activa la inmutabilidad para resistir ransomware.",
            L + "backup/backup-azure-immutable-vault-concept",
            ix => Each(ix, "immutability", True, "las copias se pueden alterar o borrar.", "true")
        );
        yield return new Rule(
            "REL-012",
            "Restauración probada",
            Severity.High,
            Fiabilidad,
            "backup",
            "Programa pruebas de restauración y mide el tiempo real.",
            L + "well-architected/reliability/testing-strategy",
            ix => Each(ix, "restoreTested", True, "nadie ha comprobado que las copias se restauran.", null)
        );
        yield return new Rule(
            "REL-013",
            "Vault para máquinas virtuales",
            Severity.High,
            Fiabilidad,
            "backup",
            "Añade un Recovery Services vault.",
            L + "backup/backup-azure-vms-introduction",
            ix => ix.Has("vm") ? [When(ix.Has("recoveryVault"), "Hay máquinas virtuales sin Recovery Services vault.", [.. ix.Of("vm")])] : []
        );
        yield return new Rule(
            "REL-014",
            "VPN activo-activo",
            Severity.Medium,
            Fiabilidad,
            "availability",
            "Configura el gateway en activo-activo.",
            L + "vpn-gateway/vpn-gateway-highlyavailable",
            ix => Each(ix, "activeActive", True, "una avería interrumpe la conexión híbrida.", "true")
        );
        yield return new Rule(
            "REL-015",
            "ExpressRoute resistente",
            Severity.High,
            Fiabilidad,
            "availability",
            "Contrata dos circuitos en ubicaciones distintas o añade VPN de respaldo.",
            L + "expressroute/design-architecture-for-resiliency",
            ix => ix.Of("expressRouteGateway").Select(g => ix.Has("vpnGateway") ? Ok(g) : Prop(ix, g, "circuits", AtLeast(2), "depende de un único circuito."))
        );
        yield return new Rule(
            "REL-016",
            "Mensajes fallidos gestionados",
            Severity.Medium,
            Fiabilidad,
            "availability",
            "Configura dead-letter y su procesamiento.",
            L + "service-bus-messaging/service-bus-dead-letter-queues",
            ix => Each(ix, "deadLettering", True, "los mensajes fallidos se pierden o bloquean la cola.", "true")
        );
        yield return new Rule(
            "REL-017",
            "Borrado reversible",
            Severity.High,
            Fiabilidad,
            "backup",
            "Activa el borrado reversible.",
            L + "storage/blobs/soft-delete-blob-overview",
            ix => Each(ix, "softDelete", True, "un borrado accidental es definitivo.", "true")
        );
        yield return new Rule(
            "REL-019",
            "Traffic Manager con varios endpoints",
            Severity.High,
            Fiabilidad,
            "continuity",
            "Conéctalo con el servicio en cada región.",
            L + "traffic-manager/traffic-manager-overview",
            ix =>
                ix.Of("trafficManager")
                    .Select(t =>
                        When(
                            ix.LinksOf(t, LinkKind.Traffic).Where(l => l.From == t.Id).Select(l => l.To).Distinct().Count() > 1,
                            $"{t.Name} reparte entre menos de dos endpoints: no hay a dónde conmutar.",
                            t
                        )
                    )
        );
        yield return new Rule(
            "PERF-001",
            "Autoescalado",
            Severity.Medium,
            Rendimiento,
            "availability",
            "Define reglas de autoescalado con mínimo y máximo.",
            L + "well-architected/performance-efficiency/scale-partition",
            ix => Each(ix, "autoscale", True, "no se adapta a la demanda.", "true")
        );
        yield return new Rule(
            "PERF-002",
            "Recursos comunicados en la misma región",
            Severity.Medium,
            Rendimiento,
            "availability",
            "Coloca juntos los recursos que se llaman entre sí.",
            L + "well-architected/performance-efficiency/select-services",
            ix =>
                ix.Arch.Links.Where(l => l.Kind == LinkKind.Traffic)
                    .Select(l => (A: ix.Node(l.From)!, B: ix.Node(l.To)!))
                    .Where(x =>
                        x.A is not null && x.B is not null && Regional(ix, x.A) && Regional(ix, x.B) && ix.Region(x.A) is not null && ix.Region(x.B) is not null
                    )
                    .Select(x =>
                        When(
                            ix.Region(x.A) == ix.Region(x.B),
                            $"{x.A.Name} ({ix.Region(x.A)}) llama a {x.B.Name} ({ix.Region(x.B)}): añade latencia y coste.",
                            x.A,
                            x.B
                        )
                    )
        );
    }

    private static bool Regional(ArchIndex ix, Node n) => ix.Def(n)?.Placement is Placement.Injected or Placement.Paas;

    private static bool NonProd(string service, string sku)
    {
        var s = sku.Trim().ToLowerInvariant();
        // En Logic Apps, «Consumption» tiene SLA; en IoT Hub, los B son de producción y solo F1 es gratuito.
        if (service == "logicApp")
            return false;
        if (service == "iotHub")
            return s == "f1";
        return s is "basic" or "free" or "developer" or "shared" or "consumption" or "basicv2"
            || s.StartsWith("burstable", StringComparison.Ordinal)
            || s.StartsWith("b_standard", StringComparison.Ordinal)
            || s.StartsWith("dev", StringComparison.Ordinal)
            || s is "f1" or "d1" or "b1" or "b2" or "b3"
            || service == "vpnGateway" && !s.EndsWith("az", StringComparison.Ordinal)
            || service == "expressRouteGateway" && s != "ergwscale" && !s.EndsWith("az", StringComparison.Ordinal);
    }
}
