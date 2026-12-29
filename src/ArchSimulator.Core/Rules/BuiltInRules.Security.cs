using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Trace;
using static ArchSimulator.Core.Rules.Pillar;
using static ArchSimulator.Core.Rules.Severity;

namespace ArchSimulator.Core.Rules;

public static partial class BuiltInRules
{
    private static IEnumerable<IRule> Security()
    {
        yield return new Rule(
            "SEC-001",
            "Servicios de datos sin acceso público",
            Severity.Critical,
            Seguridad,
            "network",
            "Deshabilita el acceso público y usa private endpoints.",
            L + "private-link/private-link-overview",
            ix =>
                ix.Arch.Nodes.Where(n =>
                        ix.Def(n) is { DataRoles.Length: > 0 } or { Id: "keyVault" or "databricks" }
                        && ix.Subnet(n) is null
                        && ix.Def(n)!.Prop("publicNetworkAccess") is not null
                    )
                    .Select(n =>
                        Prop(
                            ix,
                            n,
                            "publicNetworkAccess",
                            v => v == "disabled" || v == "selected" && !Sensitive(ix),
                            "acepta conexiones desde Internet.",
                            "disabled"
                        )
                    )
        );
        yield return new Rule(
            "SEC-002",
            "Autenticación local deshabilitada",
            Severity.High,
            Seguridad,
            "authentication",
            "Deshabilita claves y contraseñas y usa solo Microsoft Entra ID.",
            L + "security/fundamentals/identity-management-best-practices",
            ix => Each(ix, "localAuth", In("disabled"), "admite claves o contraseñas.", "disabled")
        );
        yield return new Rule(
            "SEC-003",
            "Conexiones sin secretos",
            Severity.High,
            Seguridad,
            "authentication",
            "Usa managed identity con un rol de datos.",
            "https://learn.microsoft.com/entra/identity/managed-identities-azure-resources/overview",
            ix =>
                ix.Arch.Links.Where(l => l.Kind == LinkKind.Traffic && ix.Node(l.To) is { } t && ix.Def(ix.Host(t))?.DataRoles.Length > 0)
                    .Select(l =>
                        l.Get("auth") is not { } a
                            ? new Check(
                                RuleStatus.Unknown,
                                [l.Id],
                                $"{ix.Node(l.From)!.Name} -> {ix.Node(l.To)!.Name}: no se ha declarado la autenticación.",
                                null,
                                "auth"
                            )
                            : new Check(
                                a is "key" or "password" or "none" ? RuleStatus.Fail : RuleStatus.Pass,
                                [l.Id],
                                $"{ix.Node(l.From)!.Name} -> {ix.Node(l.To)!.Name} usa {(a == "none" ? "acceso sin autenticar" : "un secreto compartido")}."
                            )
                    )
        );
        yield return new Rule(
            "SEC-004",
            "Cómputo con managed identity",
            Severity.High,
            Seguridad,
            "authentication",
            "Asigna una identidad de sistema o de usuario.",
            "https://learn.microsoft.com/entra/identity/managed-identities-azure-resources/overview",
            ix =>
                Each(
                    ix,
                    "identity",
                    In("system", "user"),
                    "no tiene managed identity.",
                    "system",
                    [.. Compute, "containerApp", "logicApp", "dataFactory", "apim"]
                )
        );
        yield return new Rule(
            "SEC-005",
            "Secretos fuera de la configuración",
            Severity.Critical,
            Seguridad,
            "cryptography",
            "Elimina los secretos con managed identity o guárdalos en Key Vault.",
            L + "key-vault/general/best-practices",
            ix => Each(ix, "secrets", In("none", "keyVault"), "guarda secretos en su configuración.", "keyVault")
        );
        yield return new Rule(
            "SEC-006",
            "TLS 1.2 o superior",
            Severity.High,
            Seguridad,
            "cryptography",
            "Fija TLS 1.2 como mínimo.",
            L + "security/fundamentals/tls-certificate-changes",
            ix => Each(ix, "minTls", Encrypts, "admite versiones de TLS retiradas.", "1.2")
        );
        yield return new Rule(
            "SEC-007",
            "Solo HTTPS",
            Severity.High,
            Seguridad,
            "cryptography",
            "Activa «Solo HTTPS».",
            L + "app-service/configure-ssl-bindings",
            ix => Each(ix, "httpsOnly", True, "acepta HTTP sin cifrar.", "true")
        );
        yield return new Rule(
            "SEC-008",
            "Sin acceso anónimo a blobs",
            Severity.Critical,
            Seguridad,
            "dataProtection",
            "Deshabilita el acceso anónimo en la cuenta.",
            L + "storage/blobs/anonymous-read-access-prevent",
            ix => Each(ix, "anonymousAccess", v => v == "false", "permite leer blobs sin identificarse.", "false")
        );
        yield return new Rule(
            "SEC-009",
            "Protección contra purga en Key Vault",
            Severity.High,
            Seguridad,
            "cryptography",
            "Activa la protección contra purga.",
            L + "key-vault/general/soft-delete-overview",
            ix => Each(ix, "purgeProtection", True, "un borrado puede destruir las claves de forma definitiva.", "true")
        );
        yield return new Rule(
            "SEC-010",
            "Key Vault con Azure RBAC",
            Severity.Medium,
            Seguridad,
            "access",
            "Migra de access policies a RBAC.",
            L + "key-vault/general/rbac-guide",
            ix => Each(ix, "authorization", In("rbac"), "usa access policies.", "rbac")
        );
        yield return new Rule(
            "SEC-011",
            "Key Vault presente cuando hay secretos",
            Severity.High,
            Seguridad,
            "cryptography",
            "Añade un Key Vault.",
            L + "key-vault/general/overview",
            ix =>
                ix.Arch.Nodes.Any(n => n.Get("secrets") == "keyVault" || n.Get("customerManagedKey") == "true")
                    ? [When(ix.Has("keyVault"), "Se declaran secretos o claves en Key Vault, pero no hay ninguno en el diagrama.")]
                    : []
        );
        yield return new Rule(
            "SEC-012",
            "Roles de mínimo privilegio",
            Severity.High,
            Seguridad,
            "access",
            "Sustituye el rol por uno específico de datos y limita el ámbito al recurso.",
            L + "role-based-access-control/best-practices",
            ix =>
                ix.Arch.Links.Where(l => l.Kind == LinkKind.Rbac)
                    .Select(l =>
                        l.Get("role") is not { } r
                            ? new Check(RuleStatus.Unknown, [l.Id], $"{ix.Node(l.From)?.Name} -> {ix.Node(l.To)?.Name}: asignación sin rol.", null, "role")
                            : new Check(
                                Broad(r) && l.Get("conditional") != "true" ? RuleStatus.Fail : RuleStatus.Pass,
                                [l.Id, l.From, l.To],
                                $"{ix.Node(l.From)?.Name} tiene «{r}» sobre {ix.Node(l.To)?.Name}."
                            )
                    )
        );
        yield return new Rule(
            "SEC-013",
            "Claves propias para datos restringidos",
            Severity.Medium,
            Seguridad,
            "cryptography",
            "Activa CMK con Key Vault o Managed HSM si tu normativa lo exige.",
            L + "security/fundamentals/encryption-models",
            ix =>
                ix.Arch.Meta.DataClassification == "restricted"
                    ? Each(ix, "customerManagedKey", True, "usa claves de Microsoft con datos restringidos.", "true")
                    : []
        );
        yield return new Rule(
            "SEC-014",
            "Cifrado en tránsito",
            Severity.High,
            Seguridad,
            "cryptography",
            "Usa TLS en todos los tramos, también en los internos.",
            L + "security/fundamentals/double-encryption",
            ix =>
                ix.Arch.Links.Where(l => l.Kind == LinkKind.Traffic && l.Get("encrypted") is not null)
                    .Select(l => new Check(
                        l.Get("encrypted") == "true" ? RuleStatus.Pass : RuleStatus.Fail,
                        [l.Id, l.From, l.To],
                        $"{ix.Node(l.From)?.Name} -> {ix.Node(l.To)?.Name} viaja sin cifrar.",
                        new(l.Id, "encrypted", "true")
                    ))
        );
        yield return new Rule(
            "SEC-015",
            "MFA y Conditional Access",
            Severity.Critical,
            Seguridad,
            "authentication",
            "Exige MFA con directivas de Conditional Access.",
            "https://learn.microsoft.com/entra/identity/conditional-access/overview",
            ix => Each(ix, "mfa", True, "no exige MFA.", "true").Concat(Each(ix, "conditionalAccess", True, "no usa Conditional Access.", "true"))
        );
        yield return new Rule(
            "SEC-016",
            "Privilegios temporales con PIM",
            Severity.High,
            Seguridad,
            "access",
            "Convierte los roles privilegiados en elegibles.",
            "https://learn.microsoft.com/entra/id-governance/privileged-identity-management/pim-configure",
            ix => Each(ix, "pim", True, "los roles privilegiados son permanentes.", "true")
        );
        yield return new Rule(
            "SEC-017",
            "Cuentas de emergencia",
            Severity.Medium,
            Seguridad,
            "continuity",
            "Mantén dos cuentas de emergencia vigiladas.",
            "https://learn.microsoft.com/entra/identity/role-based-access-control/security-emergency-access",
            ix => Each(ix, "breakGlass", True, "no hay cuentas de emergencia.", "true")
        );
        yield return new Rule(
            "SEC-018",
            "Entra ID en el diseño",
            Severity.High,
            Seguridad,
            "authentication",
            "Añade Entra ID e indica sus controles.",
            "https://learn.microsoft.com/entra/fundamentals/what-is-entra",
            ix => HasWorkload(ix) ? [When(ix.Has("entraId"), "El diseño no indica cómo se gobiernan las identidades.")] : []
        );
        yield return new Rule(
            "SEC-019",
            "Publicación sin autenticación básica",
            Severity.Medium,
            Seguridad,
            "authentication",
            "Deshabilita las credenciales básicas de FTP y SCM.",
            L + "app-service/configure-basic-auth-disable",
            ix => Each(ix, "basicAuthPublishing", v => v == "false", "permite publicar con usuario y contraseña.", "false")
        );
        yield return new Rule(
            "SEC-020",
            "Imágenes analizadas",
            Severity.Medium,
            Seguridad,
            "vulnerability",
            "Activa Defender for Containers.",
            L + "defender-for-cloud/defender-for-containers-introduction",
            ix => Each(ix, "imageScanning", True, "no analiza las imágenes.", "true")
        );
        yield return new Rule(
            "SEC-021",
            "Workload identity en AKS",
            Severity.High,
            Seguridad,
            "authentication",
            "Activa workload identity y retira los secretos de los pods.",
            L + "aks/workload-identity-overview",
            ix => Each(ix, "workloadIdentity", True, "los pods no tienen identidad propia.", "true")
        );
        yield return new Rule(
            "SEC-022",
            "Network policies en AKS",
            Severity.High,
            Seguridad,
            "network",
            "Usa Azure CNI con Cilium.",
            L + "aks/use-network-policies",
            ix => Each(ix, "networkPolicy", v => v != "none", "todos los pods pueden comunicarse entre sí.", "cilium")
        );
        yield return new Rule(
            "SEC-023",
            "Cifrado de discos en el host",
            Severity.Medium,
            Seguridad,
            "cryptography",
            "Activa el cifrado en el host.",
            L + "virtual-machines/disk-encryption-overview",
            ix => Each(ix, "diskEncryption", True, "los discos temporales y cachés no se cifran.", "true")
        );
        yield return new Rule(
            "SEC-024",
            "Actualización automática del sistema",
            Severity.High,
            Seguridad,
            "vulnerability",
            "Usa Azure Update Manager.",
            L + "update-manager/overview",
            ix => Each(ix, "patching", In("automatic"), "se actualiza a mano.", "automatic")
        );
        yield return new Rule(
            "SEC-025",
            "Auditoría en SQL",
            Severity.High,
            Seguridad,
            "logging",
            "Envía la auditoría a Log Analytics.",
            L + "azure-sql/database/auditing-overview",
            ix => Each(ix, "auditing", True, "no audita los accesos.", "true")
        );
        yield return new Rule(
            "SEC-026",
            "API con validación de tokens",
            Severity.High,
            Seguridad,
            "authentication",
            "Aplica la directiva validate-azure-ad-token o validate-jwt.",
            L + "api-management/api-management-howto-protect-backend-with-aad",
            ix => Each(ix, "jwtValidation", True, "acepta peticiones sin validar el token.", "true")
        );
        yield return new Rule(
            "SEC-027",
            "API con límites de peticiones",
            Severity.Medium,
            Seguridad,
            "webProtection",
            "Aplica rate-limit y quota.",
            L + "api-management/api-management-sample-flexible-throttling",
            ix => Each(ix, "rateLimiting", True, "no limita el consumo.", "true")
        );
        yield return new Rule(
            "SEC-028",
            "Trusted launch en máquinas virtuales",
            Severity.Low,
            Seguridad,
            "vulnerability",
            "Activa trusted launch.",
            L + "virtual-machines/trusted-launch",
            ix => Each(ix, "trustedLaunch", True, "no protege el arranque.", "true")
        );
        yield return new Rule(
            "SEC-029",
            "Terceros con contrato de tratamiento",
            Severity.High,
            Seguridad,
            "supplier",
            "Formaliza el encargo de tratamiento antes de enviar datos.",
            L + "well-architected/security/data-classification",
            ix => Sensitive(ix) ? Each(ix, "dataProcessingAgreement", True, "recibe datos sin contrato de tratamiento.", null) : []
        );
    }

    private static IEnumerable<IRule> Containers()
    {
        yield return new Rule(
            "SEC-030",
            "Pods sin privilegios",
            Severity.High,
            Seguridad,
            "access",
            "Quita «privileged» del contexto de seguridad y ejecuta el contenedor sin usuario root.",
            L + "aks/developer-best-practices-pod-security",
            ix => Each(ix, "privileged", v => v == "false", "puede tomar el control del nodo.", "false")
        );
        yield return new Rule(
            "SEC-031",
            "SQL Managed Instance sin endpoint público",
            Severity.Critical,
            Seguridad,
            "network",
            "Desactiva el endpoint público de datos y conéctate por la VNet.",
            L + "azure-sql/managed-instance/public-endpoint-overview",
            ix => Each(ix, "publicEndpoint", v => v == "false", "acepta conexiones desde Internet.", "false")
        );
        yield return new Rule(
            "SEC-032",
            "Clústeres de Databricks sin IP pública",
            Severity.High,
            Seguridad,
            "network",
            "Activa «secure cluster connectivity» al crear el área de trabajo.",
            L + "databricks/security/network/classic/secure-cluster-connectivity",
            ix => Each(ix, "noPublicIp", True, "sus nodos tienen IP pública.", "true")
        );
        yield return new Rule(
            "REL-018",
            "Pods con límites de recursos",
            Severity.Medium,
            Fiabilidad,
            "availability",
            "Define peticiones y límites de CPU y memoria en cada contenedor.",
            L + "aks/developer-best-practices-resource-management",
            ix => Each(ix, "resourceLimits", True, "puede dejar sin recursos al resto del nodo.", "true")
        );
    }

    private static bool Broad(string role) =>
        role.Trim().ToLowerInvariant()
            is "owner"
                or "contributor"
                or "user access administrator"
                or "role based access control administrator"
                or "db_owner"
                or "azure_pg_admin"
                or "key vault administrator";
}
