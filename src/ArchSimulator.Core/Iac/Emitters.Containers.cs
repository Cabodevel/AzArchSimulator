using System.Globalization;
using ArchSimulator.Core.Model;
using static ArchSimulator.Core.Iac.V;

namespace ArchSimulator.Core.Iac;

// Container Apps, Container Instances, Batch, Virtual Desktop y las identidades de los pods.
internal static partial class Emitters
{
    /// <summary>Entorno de Container Apps. Si contiene aplicaciones es el recurso principal; si no, acompaña a la única que hay.</summary>
    private static string EnvironmentOf(IacContext c, Node n) => c.Ix.Children(n).Any() ? c.Sym(n) : c.Sym(n, "entorno");

    private static void ContainerApps(IacContext c, Node n)
    {
        var zones = c.Flag(n, "zoneRedundant");
        var access = c.Get(n, "publicNetworkAccess");
        if (access == "selected")
            c.Partial(n, "Las redes permitidas se configuran en la entrada de cada aplicación: sin generar.");
        var subnet = OptionalSubnet(c, n);
        var closed = c.Flag(n, "publicIp") == false || access == "disabled";
        c.Ignore(n, "ip");
        if (zones == true && subnet is null)
            c.Partial(n, "La redundancia de zona de Container Apps necesita una subnet.");
        var shared = c.Ix.Children(n).Any();
        var part = shared ? null : "entorno";
        var open =
            access is null ? null
            : access == "disabled" ? "Disabled"
            : "Enabled";
        var name = c.Name(n, "cae", 60);
        var env = c.Bicep
            ? c.Arm(
                n,
                part,
                "Microsoft.App/managedEnvironments@2025-07-01",
                name,
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("zoneRedundant", subnet is null ? null : zones),
                            ("publicNetworkAccess", open),
                            ("vnetConfiguration", subnet is null ? null : O(("infrastructureSubnetId", c.Id(subnet)), ("internal", closed))),
                            ("workloadProfiles", A(O(("name", "Consumption"), ("workloadProfileType", "Consumption"))))
                        )
                    )
                )
            )
            : c.Tf(
                n,
                part,
                "azurerm_container_app_environment",
                c.Base(n, name)
                    .Add("infrastructure_subnet_id", subnet is null ? null : c.Id(subnet))
                    .Add("internal_load_balancer_enabled", subnet is null ? null : closed)
                    .Add("zone_redundancy_enabled", subnet is null ? null : zones)
                    .Add("public_network_access", open)
                    .Add("workload_profile", B(("name", "Consumption"), ("workload_profile_type", "Consumption")))
            );
        if (shared)
            // Las propiedades de aplicación que quedasen en el entorno son de cada una de ellas.
            c.Ignore(n, "instances", "identity", "secrets", "httpsOnly", "healthCheck");
        else
            Application(c, n, env, "external");
    }

    private static void ContainerApp(IacContext c, Node n)
    {
        if (c.Ix.Parent(n) is { Service: "containerApps" } env && c.Has(env))
            Application(c, n, c.Sym(env), c.Get(n, "exposure"));
        else
            Skip(c, n, "Necesita estar dentro de un entorno de Container Apps.");
    }

    private static void Application(IacContext c, Node n, string env, string? exposure)
    {
        var image = c.NodeParam(n, "image", "imagen del contenedor, con su registro y etiqueta.");
        var cpu = c.NodeParam(n, "cpu", "núcleos por réplica, por ejemplo 0.5.");
        var memory = c.NodeParam(n, "memory", "memoria por réplica, por ejemplo 1Gi.");
        var min = c.Int(n, "instances");
        var https = c.Flag(n, "httpsOnly");
        var health = c.Flag(n, "healthCheck") == true ? c.NodeParam(n, "health_path", "ruta de la sonda de estado, por ejemplo /health.") : null;
        var ingress = exposure is "external" or "internal";
        var port = ingress || health is not null ? c.Number(n, "target_port", "puerto en el que escucha el contenedor.") : null;
        var external = exposure == "external";
        var identity = IdentityOf(c, n);
        var name = c.Name(n);
        if (c.Bicep)
        {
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
                            ("configuration", ingress ? O(("ingress", O(("external", external), ("targetPort", port), ("allowInsecure", Not(https))))) : null),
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
        Blocks? Probe() => health is null ? null : B(("transport", "HTTP"), ("path", health), ("port", port));
        c.Tf(
            n,
            null,
            "azurerm_container_app",
            c.Base(n, name, location: false)
                .Add("container_app_environment_id", c.Id(env))
                .Add("workload_profile_name", "Consumption")
                .Add("revision_mode", "Single")
                .Add("identity", identity)
                .Add(
                    "ingress",
                    ingress
                        ? B(
                            ("external_enabled", external),
                            ("target_port", port),
                            ("allow_insecure_connections", Not(https)),
                            ("traffic_weight", B(("latest_revision", true), ("percentage", 100)))
                        )
                        : null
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

    /// <summary>Un pod con identidad propia la toma de una credencial federada, que sí es un recurso de Azure.</summary>
    private static void PodIdentity(IacContext c, Link l, Node pod, Node user)
    {
        if (c.Ix.Parent(pod) is not { Service: "aks" } aks || !c.Has(aks) || !c.Has(user))
            return;
        c.Done(l);
        if (aks.Get("workloadIdentity") != "true")
        {
            c.Partial(pod, $"No puede usar «{user.Name}»: activa workload identity en «{aks.Name}».");
            return;
        }
        var subject = c.Cat(
            "system:serviceaccount:",
            c.Need(pod, "namespace", "namespace de Kubernetes."),
            ":",
            c.Need(pod, "serviceAccount", "cuenta de servicio de Kubernetes.")
        );
        var symbol = c.LinkSym(l, "federada");
        var name = c.Sym(pod).Replace('_', '-');
        var issuer = c.P(c.Sym(aks), "properties.oidcIssuerProfile.issuerURL", "oidc_issuer_url");
        var audiences = A("api://AzureADTokenExchange");
        if (c.Bicep)
            c.ArmAs(
                user,
                symbol,
                "Microsoft.ManagedIdentity/userAssignedIdentities/federatedIdentityCredentials@2023-01-31",
                name,
                O(("properties", O(("issuer", issuer), ("subject", subject), ("audiences", audiences)))),
                c.Sym(user),
                null,
                true,
                null
            );
        else
            c.TfAs(
                user,
                symbol,
                "azurerm_federated_identity_credential",
                O(("name", name), ("user_assigned_identity_id", c.Id(user)), ("issuer", issuer), ("subject", subject), ("audience", audiences)),
                true,
                null
            );
    }

    /// <summary>Puertos sueltos de una lista; los intervalos no tienen equivalente.</summary>
    private static List<int> ListenPorts(IacContext c, Node n)
    {
        var ports = new List<int>();
        foreach (var t in (c.Get(n, "listenPorts") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is > 0 and < 65536)
                ports.Add(p);
            else
                c.Partial(n, $"Puertos en escucha: «{t}» no es un puerto.");
        return ports;
    }

    private static void ContainerInstance(IacContext c, Node n)
    {
        if (Linux(c, n) is not { } linux)
            return;
        var subnet = OptionalSubnet(c, n);
        var isPublic = c.Flag(n, "publicIp") == true;
        if (subnet is not null && isPublic)
            c.Partial(n, "Dentro de una subnet no puede tener IP pública: se crea solo con la privada.");
        if (subnet is not null && !linux)
            c.Partial(n, "Comprueba que tu región admite contenedores Windows dentro de una subnet.");
        c.Ignore(n, "ip");
        var ports = ListenPorts(c, n);
        var type =
            subnet is not null ? "Private"
            : isPublic ? "Public"
            : "None";
        object[] numbers = ports.Count > 0 ? [.. ports.Cast<object>()] : [c.Number(n, "port", "puerto en el que escucha el contenedor.")];
        var image = c.NodeParam(n, "image", "imagen del contenedor, con su registro y etiqueta.");
        var cpu = c.NodeParam(n, "cpu", "núcleos, por ejemplo 1.");
        var memory = c.NodeParam(n, "memory", "memoria en GB, por ejemplo 1.5.");
        var health = c.Flag(n, "healthCheck") == true ? c.NodeParam(n, "health_path", "ruta de la sonda de estado, por ejemplo /health.") : null;
        var identity = IdentityOf(c, n);
        if (c.Bicep)
        {
            var open = numbers.Select(p => O(("port", p), ("protocol", "TCP"))).ToArray();
            c.Arm(
                n,
                null,
                "Microsoft.ContainerInstance/containerGroups@2023-05-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            ("osType", linux ? "Linux" : "Windows"),
                            ("ipAddress", type == "None" ? null : O(("type", type), ("ports", open))),
                            ("subnetIds", subnet is null ? null : A(O(("id", c.Id(subnet))))),
                            (
                                "containers",
                                A(
                                    O(
                                        ("name", "principal"),
                                        (
                                            "properties",
                                            O(
                                                ("image", image),
                                                ("ports", open),
                                                ("resources", O(("requests", O(("cpu", c.Call("json", cpu)), ("memoryInGB", c.Call("json", memory)))))),
                                                ("livenessProbe", health is null ? null : O(("httpGet", O(("path", health), ("port", numbers[0])))))
                                            )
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
        c.Tf(
            n,
            null,
            "azurerm_container_group",
            c.Base(n)
                .Add("os_type", linux ? "Linux" : "Windows")
                .Add("ip_address_type", type)
                .Add("subnet_ids", subnet is null ? null : A(c.Id(subnet)))
                .Add("identity", identity)
                .Add(
                    "container",
                    B(
                        ("name", "principal"),
                        ("image", image),
                        ("cpu", c.Call("tonumber", cpu)),
                        ("memory", c.Call("tonumber", memory)),
                        ("ports", Many(numbers.Select(p => O(("port", p), ("protocol", "TCP"))))),
                        ("liveness_probe", health is null ? null : B(("http_get", B(("path", health), ("port", numbers[0])))))
                    )
                )
        );
    }

    private static void Batch(IacContext c, Node n)
    {
        var access = Public(c, n);
        var net = Selected(c, n, subnets: false);
        var local = LocalAuth(c, n);
        var identity = IdentityOf(c, n, single: true);
        NoCmk(c, n);
        c.Partial(n, "Se crea la cuenta sin grupos de nodos: el diagrama no dice su imagen, tamaño ni escalado.");
        var modes = local == false ? A("AAD") : null;
        if (c.Bicep)
            c.Arm(
                n,
                null,
                "Microsoft.Batch/batchAccounts@2024-07-01",
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    ("identity", identity),
                    (
                        "properties",
                        O(
                            ("allowedAuthenticationModes", modes),
                            ("publicNetworkAccess", EnabledText(access)),
                            (
                                "networkProfile",
                                net is { } x
                                    ? O(
                                        (
                                            "accountAccess",
                                            O(("defaultAction", "Deny"), ("ipRules", x.Ips.Select(i => O(("action", "Allow"), ("value", i))).ToArray()))
                                        )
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
                "azurerm_batch_account",
                c.Base(n)
                    .Add("allowed_authentication_modes", modes)
                    .Add("public_network_access_enabled", access)
                    .Add("identity", identity)
                    .Add(
                        "network_profile",
                        net is { } y ? B(("account_access", B(("default_action", "Deny"), ("ip_rule", Many(y.Ips.Select(i => O(("ip_range", i)))))))) : null
                    )
            );
    }

    private static void VirtualDesktop(IacContext c, Node n)
    {
        var kind = c.Need(n, "poolType", "tipo de grupo de hosts.", "Pooled", "Personal");
        // Un grupo personal reserva cada máquina; uno compartido reparte las sesiones.
        object balancing = kind switch
        {
            "Personal" => "Persistent",
            string => "BreadthFirst",
            _ => c.NodeParam(n, "load_balancer_type", "reparto de sesiones: Persistent en grupos personales.", "BreadthFirst", "DepthFirst", "Persistent"),
        };
        var sessions = c.Int(n, "maxSessions");
        if (kind is "Personal" && sessions is not null)
        {
            c.Partial(n, "Las sesiones máximas no se aplican a un grupo personal.");
            sessions = null;
        }
        var access = EnabledText(Public(c, n));
        var start = c.Flag(n, "startOnConnect");
        c.Partial(n, "Las máquinas del grupo se registran aparte, con un token que caduca, y hay que dar a cada usuario el rol «Desktop Virtualization User».");
        const string api = "@2024-04-03";
        if (c.Bicep)
        {
            var pool = c.Arm(
                n,
                null,
                "Microsoft.DesktopVirtualization/hostPools" + api,
                c.Name(n),
                O(
                    ("location", c.Loc(n)),
                    (
                        "properties",
                        O(
                            ("hostPoolType", kind),
                            ("loadBalancerType", balancing),
                            ("preferredAppGroupType", "Desktop"),
                            ("maxSessionLimit", sessions),
                            ("publicNetworkAccess", access),
                            ("startVMOnConnect", start)
                        )
                    )
                )
            );
            var group = c.Arm(
                n,
                "aplicaciones",
                "Microsoft.DesktopVirtualization/applicationGroups" + api,
                c.Name(n, "vdag", 64),
                O(("location", c.Loc(n)), ("properties", O(("applicationGroupType", "Desktop"), ("hostPoolArmPath", c.Id(pool)))))
            );
            c.Arm(
                n,
                "area",
                "Microsoft.DesktopVirtualization/workspaces" + api,
                c.Name(n, "vdws", 64),
                O(("location", c.Loc(n)), ("properties", O(("applicationGroupReferences", A(c.Id(group))), ("publicNetworkAccess", access))))
            );
            return;
        }
        var tfPool = c.Tf(
            n,
            null,
            "azurerm_virtual_desktop_host_pool",
            c.Base(n)
                .Add("type", kind)
                .Add("load_balancer_type", balancing)
                .Add("preferred_app_group_type", "Desktop")
                .Add("maximum_sessions_allowed", sessions)
                .Add("public_network_access", access)
                .Add("start_vm_on_connect", start)
        );
        var tfGroup = c.Tf(
            n,
            "aplicaciones",
            "azurerm_virtual_desktop_application_group",
            c.Base(n, c.Name(n, "vdag", 64)).Add("type", "Desktop").Add("host_pool_id", c.Id(tfPool))
        );
        var tfArea = c.Tf(
            n,
            "area",
            "azurerm_virtual_desktop_workspace",
            c.Base(n, c.Name(n, "vdws", 64)).Add("public_network_access_enabled", access is null ? null : access == "Enabled")
        );
        c.Tf(
            n,
            "publicacion",
            "azurerm_virtual_desktop_workspace_application_group_association",
            O(("workspace_id", c.Id(tfArea)), ("application_group_id", c.Id(tfGroup)))
        );
    }
}
