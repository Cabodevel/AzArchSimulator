using System.Globalization;
using System.Text.RegularExpressions;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Cost;

/// <summary>Una parte del coste de un elemento y de dónde sale su precio.</summary>
public sealed record Need(string Label)
{
    public PriceQuery? Query { get; init; }
    public Func<Price, bool> Is { get; init; } = _ => false;

    /// <summary>Unidades que se facturan: instancias, núcleos o GB.</summary>
    public double Count { get; init; } = 1;

    /// <summary>Clave de la cantidad que da el usuario, y cómo se le pide.</summary>
    public string? Usage { get; init; }
    public string? Ask { get; init; }

    /// <summary>Propiedad que falta en el diseño.</summary>
    public string? Missing { get; init; }

    /// <summary>Por qué no se puede calcular.</summary>
    public string? Out { get; init; }

    /// <summary>Microsoft no lo cobra.</summary>
    public bool Free { get; init; }
    public string Note { get; init; } = "";
}

/// <summary>
/// Correspondencia entre el catálogo y los medidores de la lista de precios, comprobada contra la API en diciembre de 2026.
/// Los textos son los de la API, que distingue mayúsculas al filtrar.
/// </summary>
public static partial class CostCatalog
{
    private const string Net = "Virtual Network",
        Vm = "Virtual Machines",
        App = "Azure App Service",
        Aks = "Azure Kubernetes Service",
        Sql = "SQL Database",
        Instance = "SQL Managed Instance",
        Firewall = "Azure Firewall",
        Gateway = "Application Gateway",
        Nat = "NAT Gateway",
        Bastion = "Azure Bastion",
        Vpn = "VPN Gateway",
        Express = "ExpressRoute",
        Wan = "Virtual WAN",
        Balancer = "Load Balancer",
        Dns = "Azure DNS",
        Ddos = "Azure DDOS Protection",
        Door = "Azure Front Door Service",
        Traffic = "Traffic Manager";

    private const string NoRegion = "-";

    /// <summary>Los únicos servicios por los que se pregunta.</summary>
    public static readonly IReadOnlyList<string> Services =
    [
        Net,
        Vm,
        App,
        Aks,
        Sql,
        Instance,
        Firewall,
        Gateway,
        Nat,
        Bastion,
        Vpn,
        Express,
        Wan,
        Balancer,
        Dns,
        Ddos,
        Door,
        Traffic,
    ];

    /// <summary>No tienen precio propio, o no los factura Azure.</summary>
    private static readonly string[] NoCost = ["nsg", "routeTable", "pod", "internet", "onPremises", "externalApi"];

    [GeneratedRegex(@"\A[a-z0-9]{2,40}\z")]
    private static partial Regex RegionCode();

    [GeneratedRegex(@"\A(Standard|Basic)_[A-Za-z0-9_-]{1,60}\z")]
    private static partial Regex MachineSize();

    [GeneratedRegex(@"\A(GP|BC)_Gen5(?:_(\d{1,3}))?\z", RegexOptions.IgnoreCase)]
    private static partial Regex Cores();

    [GeneratedRegex(@"\A(S|P)\d{1,2}\z", RegexOptions.IgnoreCase)]
    private static partial Regex Dtu();

    public static bool IsRegion(string code) => RegionCode().IsMatch(code);

    /// <summary>Lo que se envía fuera se comprueba siempre, venga de donde venga.</summary>
    public static bool Valid(PriceQuery q) =>
        Services.Contains(q.Service)
        && (q.Region == "" || RegionCode().IsMatch(q.Region))
        && (q.Service == Vm ? q.Region != "" && q.Size is not null && MachineSize().IsMatch(q.Size) : q.Size is null);

    /// <summary>¿Tiene un coste que haya que mostrar?</summary>
    public static bool Billed(ArchIndex ix, Node n) =>
        ix.Def(n) is { } d && !NoCost.Contains(n.Service) && (d.Category != Category.Contenedor || n.Service == "virtualHub");

    /// <summary>Partes del coste de un elemento. Vacío: aún no se sabe estimar.</summary>
    public static IReadOnlyList<Need> Of(ArchIndex ix, Node n)
    {
        var region = ix.Region(n)?.Replace(" ", "", StringComparison.Ordinal) ?? NoRegion;
        var needs = Parts(ix, n, region).ToList();
        if (needs.Count > 0 && n.Get("publicIp") == "true" && n.Service is "azureFirewall" or "applicationGateway" or "loadBalancer" or "bastion" or "vm")
            needs.Add(At("IP pública", Net, region, "IP Addresses", "Standard", "Standard IPv4 Static Public IP"));
        // Sin región válida no se pregunta nada. Vacía significa otra cosa: precios que no dependen de ella.
        return
        [
            .. needs.Select(x =>
                x.Query is { } q && !Valid(q)
                    ? new Need(x.Label)
                    {
                        Out =
                            region == NoRegion ? "Falta la región del diseño."
                            : !RegionCode().IsMatch(region) ? $"«{region}» no es un código de región."
                            : $"«{q.Size}» no es un tamaño de máquina válido.",
                    }
                    : x
            ),
        ];
    }

    private static Need At(string label, string service, string region, string product, string sku, string? meter = null, double count = 1) =>
        new(label)
        {
            Query = new(service, region),
            Is = p => Eq(p.Product, product) && Eq(p.Sku, sku) && (meter is null || Eq(p.Meter, meter)),
            Count = count,
        };

    private static bool Eq(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static Need Data(Need n, string note = "") => n with { Usage = "dataGb", Ask = "GB al mes", Note = note };

    private static Need Undeclared(string label, string key) => new(label) { Missing = key };

    private static Need Skip(string label, string why) => new(label) { Out = why };

    private static IEnumerable<Need> Parts(ArchIndex ix, Node n, string region)
    {
        var sku = n.Get("sku");
        var hub = ix.Parent(n)?.Service == "virtualHub";
        switch (n.Service)
        {
            case "privateEndpoint":
                yield return At("Private endpoint", Net, "", "Virtual Network Private Link", "Standard", "Standard Private Endpoint");
                yield return Data(
                    At("Tráfico procesado", Net, "", "Virtual Network Private Link", "Standard", "Standard Data Processed - Ingress"),
                    "Cuenta el de entrada y el de salida."
                );
                break;
            case "natGateway":
                // La API no tiene un medidor de StandardV2: la documentación dice que cuesta lo mismo.
                yield return At("Gateway", Nat, "", "NAT Gateway", "Standard", "Standard Gateway");
                yield return Skip("IP pública", "El diseño no dice cuántas usa.");
                yield return Data(At("Tráfico procesado", Nat, "", "NAT Gateway", "Standard", "Standard Data Processed"));
                break;
            case "loadBalancer" when sku is not null && !Eq(sku, "Standard"):
                yield return Skip("Balanceador", $"El plan {sku} está retirado.");
                break;
            case "loadBalancer":
                if (sku is null)
                {
                    yield return Undeclared("Balanceador", "sku");
                    break;
                }
                yield return At("Balanceador", Balancer, "", "Load Balancer", "Standard", "Standard Included LB Rules and Outbound Rules") with
                {
                    Note = "Hasta cinco reglas.",
                };
                yield return Data(At("Tráfico procesado", Balancer, "", "Load Balancer", "Standard", "Standard Data Processed"));
                break;
            case "privateDnsZone":
                yield return At("Zona", Dns, "", "Azure DNS", "Private", "Private Zone");
                yield return At("Consultas", Dns, "", "Azure DNS", "Private", "Private Queries") with
                {
                    Usage = "queriesM",
                    Ask = "Millones al mes",
                };
                break;
            case "dnsResolver":
                yield return At("Endpoint", Dns, "", "Azure DNS", "Private Resolver", "Private Resolver Inbound Endpoint") with
                {
                    Note = "Uno por elemento: el de entrada y el de salida cuestan lo mismo.",
                };
                break;
            case "ddosProtection":
                yield return At("Plan", Ddos, "", "Azure DDOS Protection", "Network Protection", "Network Protection Plan");
                break;
            case "trafficManager":
                yield return At("Consultas DNS", Traffic, "", "Traffic Manager", "Azure Endpoint", "DNS Queries") with
                {
                    Usage = "queriesM",
                    Ask = "Millones al mes",
                };
                yield return Skip("Sondas de estado", "Dependen del número de endpoints.");
                break;
            case "frontDoor":
                yield return sku is null ? Undeclared("Cuota base", "sku") : At("Cuota base", Door, "", "Azure Front Door", sku, $"{sku} Base Fees");
                yield return Skip("Peticiones y tráfico", "Su precio depende de la zona desde la que se conecta cada usuario.");
                break;
            case "azureFirewall":
                if (sku is null)
                {
                    yield return Undeclared("Firewall", "sku");
                    break;
                }
                // En Standard, el nombre del medidor no lleva la «d» de los otros dos.
                var tier =
                    !hub ? sku
                    : Eq(sku, "Standard") ? "Standard Secure Virtual Hub"
                    : $"{sku} Secured Virtual Hub";
                yield return At("Firewall", Firewall, region, "Azure Firewall", tier, $"{tier} Deployment");
                yield return Data(At("Tráfico procesado", Firewall, region, "Azure Firewall", tier, $"{tier} Data Processed"));
                break;
            case "applicationGateway":
                if (sku is null)
                {
                    yield return Undeclared("Gateway", "sku");
                    break;
                }
                var product = $"Application Gateway {sku.Replace('_', ' ')}";
                yield return At("Gateway", Gateway, region, product, "Standard", "Standard Fixed Cost");
                yield return At("Capacidad", Gateway, region, product, "Standard", "Standard Capacity Units") with
                {
                    Usage = "capacityUnits",
                    Ask = "Unidades de capacidad, de media",
                };
                break;
            case "bastion":
                yield return sku is null
                    ? Undeclared("Bastion", "sku")
                    : At("Bastion", Bastion, region, "Azure Bastion", sku, $"{sku} Gateway") with
                    {
                        Note = "Con las dos instancias incluidas.",
                    };
                break;
            case "vpnGateway" when hub:
                yield return At("Gateway", Wan, region, "Virtual WAN", "VPN S2S Scale Unit", "VPN S2S Scale Unit") with
                {
                    Usage = "scaleUnits",
                    Ask = "Unidades de escala",
                };
                yield return Skip("Conexiones", "Cada una se factura aparte.");
                break;
            case "vpnGateway":
                yield return sku is null
                    ? Undeclared("Gateway", "sku")
                    : At("Gateway", Vpn, region, "VPN Gateway", sku, Eq(sku, "Basic") ? "Basic Gateway" : sku);
                yield return Skip("Túneles y salida de datos", "Dependen de cuántos haya y del tráfico.");
                break;
            case "expressRouteGateway" when hub:
                yield return Skip("Gateway", "Se factura por unidades de escala, con un precio distinto para la primera.");
                break;
            case "expressRouteGateway":
                yield return sku is null ? Undeclared("Gateway", "sku") : At("Gateway", Express, region, "ExpressRoute Gateway", sku, $"{sku} Gateway");
                yield return Skip("Circuito", "Depende del proveedor, del ancho de banda y del tipo de tarifa.");
                break;
            case "virtualHub":
                yield return ix.Parent(n)?.Get("sku") switch
                {
                    null => Skip("Hub", "Falta el tipo de Virtual WAN."),
                    "Basic" => new Need("Hub") { Free = true },
                    _ => At("Hub", Wan, region, "Virtual WAN", "Standard Hub", "Standard Hub Unit"),
                };
                yield return Data(At("Tráfico entre redes", Wan, region, "Virtual WAN", "Standard Hub", "Standard Hub Data Processed"));
                break;
            case "vm" or "vmss":
                foreach (var x in Machines("Máquinas", "sku", n, region, n.Get("os")))
                    yield return x;
                break;
            case "aks":
                yield return sku switch
                {
                    null => Undeclared("Gestión del clúster", "sku"),
                    "Free" => new Need("Gestión del clúster") { Free = true },
                    // El medidor del nivel Premium es el del soporte ampliado, que ya incluye el SLA.
                    "Premium" => At("Gestión del clúster", Aks, region, Aks, "Standard", "Standard Long Term Support"),
                    _ => At("Gestión del clúster", Aks, region, Aks, "Standard", "Standard Uptime SLA"),
                };
                foreach (var x in Machines("Nodos", "nodeSize", n, region, "linux"))
                    yield return x;
                break;
            case "appService":
                yield return Plan(n, region, sku);
                break;
            case "sqlDatabase":
                foreach (var x in Database(n, region, sku))
                    yield return x;
                break;
            case "sqlManagedInstance":
                foreach (var x in ManagedInstance(n, region, sku))
                    yield return x;
                break;
        }
    }

    private static IEnumerable<Need> Machines(string label, string key, Node n, string region, string? os)
    {
        var windows = os == "windows";
        yield return n.Get(key) is not { } size ? Undeclared(label, key)
        : os is null ? Undeclared(label, "os")
        : Number(n, "instances") is not { } count ? Undeclared(label, "instances")
        : new Need(label)
        {
            Query = new(
                Vm,
                region,
                size.StartsWith("Standard_", StringComparison.Ordinal) || size.StartsWith("Basic_", StringComparison.Ordinal) ? size : $"Standard_{size}"
            ),
            Is = p =>
                p.Product.EndsWith(" Windows", StringComparison.Ordinal) == windows
                && !p.Product.Contains("Cloud", StringComparison.Ordinal)
                && !p.Meter.EndsWith(" Spot", StringComparison.Ordinal)
                && !p.Meter.EndsWith(" Low Priority", StringComparison.Ordinal),
            Count = count,
            Note = $"{Units(count, "máquina", "máquinas")} todo el mes{(windows ? ", con licencia de Windows" : "")}.",
        };
        yield return Skip("Discos", "El diseño no dice su tipo ni su tamaño.");
    }

    private static Need Plan(Node n, string region, string? sku)
    {
        const string label = "Plan";
        if (sku is null)
            return Undeclared(label, "sku");
        if (Eq(sku, "F1") || Eq(sku, "Free"))
            return new(label) { Free = true };
        if (n.Get("os") is not { } os)
            return Undeclared(label, "os");
        if (Number(n, "instances") is not { } count)
            return Undeclared(label, "instances");
        var end = os == "windows" ? " Plan" : " Plan - Linux";
        // La API escribe «P1 v3» y «P1v4».
        return new(label)
        {
            Query = new(App, region),
            Is = p =>
                p.Product.StartsWith("Azure App Service ", StringComparison.Ordinal)
                && p.Product.EndsWith(end, StringComparison.Ordinal)
                && Eq(p.Sku.Replace(" ", "", StringComparison.Ordinal), sku),
            Count = count,
            Note = $"{Units(count, "instancia", "instancias")} en un plan propio.",
        };
    }

    private static IEnumerable<Need> Database(Node n, string region, string? sku)
    {
        if (sku is null)
        {
            yield return Undeclared("Base de datos", "sku");
            yield break;
        }
        if (Eq(sku, "Basic") || Dtu().IsMatch(sku))
        {
            var (product, name) =
                Eq(sku, "Basic") ? ("SQL Database Single Basic", "B")
                : sku[0] is 'S' or 's' ? ("SQL Database Single Standard", sku)
                : ("SQL Database Single Premium", sku);
            yield return At("Base de datos", Sql, region, product, name) with
            {
                Note = "Incluye el almacenamiento básico del nivel.",
            };
        }
        else if (Family(sku) is { } f)
        {
            foreach (var x in VirtualCores(n, region, Sql, "SQL Database Single/Elastic Pool", f, f.Cores))
                yield return x;
            var storage = f.Name == "General Purpose" && n.Get("zoneRedundant") == "true" ? "General Purpose Zone Redundancy" : f.Name;
            yield return At("Almacenamiento", Sql, region, $"SQL Database Single/Elastic Pool {f.Name} - Storage", storage, $"{storage} Data Stored") with
            {
                Usage = "storageGb",
                Ask = "GB reservados",
            };
        }
        else
        {
            yield return Skip("Base de datos", $"Aún no se estima el nivel {sku}.");
            yield break;
        }
        if (n.Get("geoReplication") == "true")
            yield return Skip("Réplica en otra región", "Se factura como otra base de datos.");
    }

    private static IEnumerable<Need> ManagedInstance(Node n, string region, string? sku)
    {
        if (sku is null || Family(sku) is not { } f)
        {
            yield return sku is null ? Undeclared("Instancia", "sku") : Skip("Instancia", $"Aún no se estima el nivel {sku}.");
            yield break;
        }
        if (Number(n, "vcores") is not { } cores)
        {
            yield return Undeclared("Cómputo", "vcores");
            yield break;
        }
        foreach (var x in VirtualCores(n, region, Instance, Instance, f, cores))
            yield return x;
        var storage = n.Get("zoneRedundant") == "true" ? $"{f.Name} Zone Redundancy" : f.Name;
        yield return Number(n, "storageGb") is not { } gb
            ? Undeclared("Almacenamiento", "storageGb")
            : At("Almacenamiento", Instance, region, $"{Instance} {f.Name} - Storage", storage, $"{storage} Data Stored", Math.Max(0, gb - 32)) with
            {
                Note = "Los primeros 32 GB no se cobran.",
            };
        if (n.Get("geoReplication") == "true")
            yield return Skip("Réplica en otra región", "Se factura como otra instancia.");
    }

    /// <summary>El precio del cómputo no lleva la licencia: es otro medidor, y en Business Critical pesa más que el propio cómputo.</summary>
    private static IEnumerable<Need> VirtualCores(Node n, string region, string service, string product, (string Name, int? Cores) f, int? cores)
    {
        Need Per(Need x, string note) =>
            cores is { } c ? x with { Count = c, Note = note } : x with { Usage = "vcores", Ask = "Núcleos virtuales", Note = note };
        var compute = $"{product} {f.Name} - Compute Gen5";
        yield return Per(At("Cómputo", service, region, compute, "vCore", "vCore"), "Hardware Gen5.");
        yield return Per(At("Licencia de SQL Server", service, "", $"{product} {f.Name} - SQL License", "vCore", "vCore"), "Sin Azure Hybrid Benefit.");
        // En la base de datos Business Critical, repartirla en zonas no se cobra.
        if (service == Sql && f.Name != "General Purpose")
            yield break;
        if (n.Get("zoneRedundant") is not { } zones)
            yield return Undeclared("Redundancia de zona", "zoneRedundant");
        else if (zones == "true")
            yield return Per(At("Redundancia de zona", service, region, compute, "vCore ZR Zone Redundancy", "Zone Redundancy vCore"), "");
    }

    private static (string Name, int? Cores)? Family(string sku)
    {
        var plain = sku.Replace(" ", "", StringComparison.Ordinal);
        if (Eq(plain, "GeneralPurpose"))
            return ("General Purpose", null);
        if (Eq(plain, "BusinessCritical"))
            return ("Business Critical", null);
        return Cores().Match(plain) is { Success: true } m
            ? (
                Eq(m.Groups[1].Value, "GP") ? "General Purpose" : "Business Critical",
                m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : null
            )
            : null;
    }

    private static int? Number(Node n, string key) => int.TryParse(n.Get(key), CultureInfo.InvariantCulture, out var i) && i > 0 ? i : null;

    private static string Units(int n, string one, string many) => $"{n.ToString(CultureInfo.InvariantCulture)} {(n == 1 ? one : many)}";
}
