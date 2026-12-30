using System.Globalization;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Availability;

/// <summary>Lo que Microsoft se compromete a cumplir para un recurso tal como está declarado.</summary>
/// <param name="Percent">Nulo: no hay compromiso o no se sabe cuál es.</param>
/// <param name="Note">La condición de la que depende, o por qué no hay cifra.</param>
/// <param name="Missing">Propiedad que falta para saberlo.</param>
public sealed record Sla(double? Percent, string Note = "", string? Missing = null);

/// <summary>
/// Cifras del documento oficial de SLA. Al revisarlo, se cambian aquí la edición y los valores. Lo que el documento no dice queda sin dato.
/// </summary>
public static class SlaCatalog
{
    public const string Edition = "diciembre de 2026";
    public const string Url = "https://www.microsoft.com/licensing/docs/view/Service-Level-Agreements-SLA-for-Online-Services";

    /// <summary>Por qué el producto de varios SLA es un límite y no una previsión.</summary>
    public const string CautionUrl = "https://learn.microsoft.com/azure/reliability/concept-service-level-agreements";

    /// <summary>Planes gratuitos o de desarrollo: el documento los excluye.</summary>
    private static readonly string[] NoSla = ["Free", "Shared", "Developer", "F1"];

    private static readonly Dictionary<string, Sla> Fixed = new()
    {
        ["frontDoor"] = new(99.99),
        ["trafficManager"] = new(100, "Solo la respuesta DNS."),
        ["entraId"] = new(99.99, "Con licencia."),
        ["applicationGateway"] = new(99.95, "Con dos o más instancias, o con escalado automático."),
        ["bastion"] = new(99.95),
        ["natGateway"] = new(99.99),
        ["dnsResolver"] = new(99.99),
        ["privateEndpoint"] = new(99.99),
        ["privateLinkService"] = new(99.99),
        ["containerApps"] = new(99.95),
        ["containerInstance"] = new(99.9),
        ["functionApp"] = new(99.95),
        ["staticWebApp"] = new(99.95),
        ["batch"] = new(99.9),
        ["acr"] = new(99.9),
        ["storage"] = new(99.9, "Nivel de acceso frecuente. En los niveles fríos es menor."),
        ["netAppFiles"] = new(99.99),
        ["databricks"] = new(99.95),
        ["fabric"] = new(99.9),
        ["dataExplorer"] = new(99.9),
        ["eventGrid"] = new(99.99),
        ["dataFactory"] = new(99.9),
        ["iotHub"] = new(99.9),
        ["appConfig"] = new(99.9),
        ["foundryAccount"] = new(99.9),
        ["foundryModel"] = new(99.9, "Solo los modelos que vende Azure."),
        ["agentService"] = new(99.9),
        ["contentSafety"] = new(99.9),
        ["keyVault"] = new(99.99),
        ["logAnalytics"] = new(99.9, "Solo las consultas."),
        ["appInsights"] = new(99.9),
    };

    /// <summary>Servicios cuyo SLA cambia al repartirlos en zonas: con ellas y sin ellas.</summary>
    private static readonly Dictionary<string, (double Zones, double One, string Note)> ByZone = new()
    {
        ["azureFirewall"] = (99.99, 99.95, ""),
        ["appService"] = (99.99, 99.95, ""),
        ["sqlDatabase"] = (99.995, 99.99, ""),
        ["sqlManagedInstance"] = (99.995, 99.99, "Con la red configurada como exige el servicio."),
        ["cosmosDb"] = (99.995, 99.99, "En una sola región."),
        ["postgres"] = (99.99, 99.9, ""),
        ["mysql"] = (99.99, 99.9, ""),
        ["redis"] = (99.99, 99.9, "Con alta disponibilidad."),
    };

    /// <summary>El SLA de un elemento tal como está declarado.</summary>
    /// <param name="n">El recurso. Lo que se ejecuta en un clúster o en un entorno usa el SLA de este.</param>
    public static Sla Of(ArchIndex ix, Node n)
    {
        var sku = n.Get("sku");
        if (sku is not null && NoSla.Contains(NetworkSupport.Tier(n.Service, sku) ?? sku, StringComparer.OrdinalIgnoreCase))
            return new(null, $"El plan {sku} no tiene SLA.");
        if (Fixed.TryGetValue(n.Service, out var known))
            return known;
        if (ByZone.TryGetValue(n.Service, out var z))
            return Zones(n) is { } zones ? new(zones ? z.Zones : z.One, z.Note) : Undeclared(ix, n, "zoneRedundant");
        return n.Service switch
        {
            "loadBalancer" => sku switch
            {
                "Standard" => new(99.99, "Con dos o más máquinas en buen estado."),
                null => Undeclared(ix, n, "sku"),
                _ => new(null, $"El plan {sku} no tiene SLA."),
            },
            "vpnGateway" or "expressRouteGateway" => ix.Parent(n)?.Service == "virtualHub" ? new(99.95, "El de Virtual WAN.")
            : sku is null ? Undeclared(ix, n, "sku")
            : new(
                sku.Equals("Basic", StringComparison.OrdinalIgnoreCase) ? 99.9 : 99.95,
                n.Service == "expressRouteGateway" ? "Solo el gateway: el circuito tiene su propio SLA." : ""
            ),
            "vm" or "vmss" => Machines(ix, n),
            "aks" => sku is null ? Undeclared(ix, n, "sku")
            : Count(n, "zones") is not { } zones ? Undeclared(ix, n, "zones")
            : new(zones >= 2 ? 99.95 : 99.9, "Solo el API server del clúster: los nodos y tus pods no están cubiertos."),
            "aiSearch" => Count(n, "instances") switch
            {
                null => Undeclared(ix, n, "instances"),
                1 => new(null, "Con una sola réplica no hay SLA."),
                2 => new(99.9, "Solo las consultas: para actualizar el índice hacen falta tres réplicas."),
                _ => new(99.9),
            },
            "azureFiles" => n.Get("tier") switch
            {
                "Premium" => new(99.99),
                "Standard" => new(99.9),
                _ => Undeclared(ix, n, "tier"),
            },
            "apim" or "aiGateway" => sku switch
            {
                null => Undeclared(ix, n, "sku"),
                "Premium" or "Standard" or "Basic" or "Consumption" => new(99.95, "En una sola región."),
                _ => new(null, $"El plan {sku} tiene SLA, pero el documento no dice cuál."),
            },
            "serviceBus" => (sku, Zones(n)) switch
            {
                (null, _) => Undeclared(ix, n, "sku"),
                (_, null) => Undeclared(ix, n, "zoneRedundant"),
                ("Premium", true) => new(99.99),
                (_, false) => new(99.9),
                _ => new(null, $"El documento no da una cifra para {sku} en regiones con zonas."),
            },
            "eventHubs" => sku is null ? Undeclared(ix, n, "sku") : new(sku is "Premium" or "Dedicated" ? 99.99 : 99.95),
            "logicApp" => sku switch
            {
                "Consumption" => new(99.9),
                null => Undeclared(ix, n, "sku"),
                _ => Zones(n) is { } on ? new(on ? 99.99 : 99.95) : Undeclared(ix, n, "zoneRedundant"),
            },
            "signalR" or "webPubSub" => sku switch
            {
                "Standard" => new(99.9),
                null => Undeclared(ix, n, "sku"),
                _ => new(null, $"El documento no da una cifra para el plan {sku}."),
            },
            _ => new(null, "El documento de SLA no da una cifra para este elemento."),
        };
    }

    private static Sla Machines(ArchIndex ix, Node n) =>
        (Count(n, "instances"), Count(n, "zones")) switch
        {
            (null, _) => Undeclared(ix, n, "instances"),
            (1, _) => new(null, "Con una sola máquina depende del tipo de disco, que no está en el diseño."),
            (_, null) => Undeclared(ix, n, "zones"),
            (_, >= 2) => new(99.99),
            _ => new(null, "En una sola zona depende de que las máquinas estén en un availability set, que no está en el diseño."),
        };

    internal static bool? Zones(Node n) =>
        n.Get("zoneRedundant") switch
        {
            "true" => true,
            "false" => false,
            _ => null,
        };

    internal static int? Count(Node n, string key) => int.TryParse(n.Get(key), CultureInfo.InvariantCulture, out var i) && i > 0 ? i : null;

    private static Sla Undeclared(ArchIndex ix, Node n, string key) => new(null, $"Falta un dato: {ix.Def(n)?.Prop(key)?.Label ?? key}.", key);
}
