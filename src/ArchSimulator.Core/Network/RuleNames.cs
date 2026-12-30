using System.Text.RegularExpressions;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Network;

/// <summary>Traduce los orígenes y destinos de una regla. Se guardan por identificador, que no tiene espacios ni cambia al renombrar, y se enseñan por su nombre.</summary>
public sealed partial class RuleNames(ArchIndex ix)
{
    private static readonly (string Tag, string Label)[] Special =
    [
        ("*", "Cualquiera"),
        ("Internet", "Internet"),
        ("VirtualNetwork", "Red virtual y conectadas (VirtualNetwork)"),
        ("AzureLoadBalancer", "Balanceador de Azure (AzureLoadBalancer)"),
        ("GatewayManager", "Gestión de gateways (GatewayManager)"),
        ("AzureCloud", "Direcciones públicas de Azure (AzureCloud)"),
    ];

    private static readonly string[] ServiceTags =
    [
        .. ServiceCatalog.All.Select(s => s.ServiceTag).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase),
    ];

    private static readonly HashSet<string> Tags = new(Special.Select(s => s.Tag).Concat(ServiceTags), StringComparer.OrdinalIgnoreCase);

    private readonly List<Node> _subnets = [.. ix.Of("subnet").OrderBy(n => n.Name, StringComparer.CurrentCulture)];
    private readonly List<Node> _hosts =
    [
        .. ix.Arch.Nodes.Where(n => n.Service is not ("subnet" or "onPremises") && ix.IpOf(n) is not null).OrderBy(n => n.Name, StringComparer.CurrentCulture),
    ];
    private readonly List<Node> _sites = [.. ix.Of("onPremises")];

    private IEnumerable<Node> Places => _subnets.Concat(_hosts).Concat(_sites);

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]*(\.[A-Za-z0-9]+)*$")]
    private static partial Regex TagShape();

    [GeneratedRegex(@"^(\*\.)?([A-Za-z0-9_]([A-Za-z0-9_-]*[A-Za-z0-9])?\.)+[A-Za-z][A-Za-z0-9-]*$")]
    private static partial Regex FqdnShape();

    /// <summary>El sitio del diagrama al que se refiere, con el mismo criterio que el trazador. Null si es una etiqueta, un rango o nada conocido.</summary>
    public Node? Place(string token) =>
        Places.FirstOrDefault(n => n.Id == token)
        ?? (Tags.Contains(token) ? null : Places.FirstOrDefault(n => n.Name.Equals(token, StringComparison.OrdinalIgnoreCase)));

    /// <summary>¿Lo entiende Azure tal cual, o algo del diagrama?</summary>
    public bool Knows(string token, bool fqdn) =>
        token == "*" || Cidr.TryParse(token, out _) || Place(token) is not null || TagShape().IsMatch(token) || fqdn && IsFqdn(token);

    public static bool IsFqdn(string token) => !Cidr.TryParse(token, out _) && FqdnShape().IsMatch(token);

    private string Label(Node n) =>
        Places.Any(o => o != n && o.Name.Equals(n.Name, StringComparison.OrdinalIgnoreCase)) || Tags.Contains(n.Name) ? $"{n.Name} ({n.Id})" : n.Name;

    private string? Fqdn(Node n) =>
        n.Get("fqdn") ?? (ix.Def(n)?.PublicSuffix is { } s && !n.Name.Contains(' ', StringComparison.Ordinal) ? $"{n.Name}.{s}".ToLowerInvariant() : null);

    /// <summary>Qué se puede elegir como origen o destino.</summary>
    public IReadOnlyList<OptionGroup> Options(RuleKind kind, bool destination)
    {
        var firewall = kind == RuleKind.Firewall;
        string[] general = [.. Special.Where(s => !firewall || s.Tag == "*").Select(s => s.Label)];
        List<OptionGroup> groups =
        [
            new("", general),
            new("Subnets", [.. _subnets.Select(Label)]),
            new("Recursos", [.. _hosts.Select(Label)]),
            new("Redes on-premises", [.. _sites.Select(Label)]),
        ];
        if (firewall && destination)
            groups.Add(new("Servicios por su nombre público", [.. ix.Arch.Nodes.Where(n => ix.IpOf(n) is null).Select(Fqdn).OfType<string>().Distinct()]));
        if (!firewall || destination)
            groups.Add(new("Etiquetas de servicios de Azure", ServiceTags));
        return [.. groups.Where(g => g.Values.Count > 0)];
    }

    public string Show(string spec) => string.Join(", ", spec.Split(',').Select(ShowOne));

    private string ShowOne(string token) =>
        Special.FirstOrDefault(s => s.Tag.Equals(token, StringComparison.OrdinalIgnoreCase)) is { Tag: not null } s ? s.Label
        : Place(token) is { } n ? Label(n)
        : token.Equals("Any", StringComparison.OrdinalIgnoreCase) ? Special[0].Label
        : token;

    /// <summary>Lo escrito o elegido, tal como se guarda. Null si algo no se entiende.</summary>
    public string? Read(string? text, bool fqdn)
    {
        var t = text?.Trim() ?? "";
        if (ReadOne(t, fqdn) is { } whole)
            return whole;
        var parts = t.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => ReadOne(p, fqdn)).ToList();
        return parts.Count == 0 || parts.Contains(null) ? null
            : parts.Contains("*") ? "*"
            : string.Join(',', parts.Distinct());
    }

    private string? ReadOne(string t, bool fqdn)
    {
        if (
            Special.FirstOrDefault(s => s.Label.Equals(t, StringComparison.OrdinalIgnoreCase) || s.Tag.Equals(t, StringComparison.OrdinalIgnoreCase)) is
            { Tag: not null } s
        )
            return s.Tag;
        if (Places.FirstOrDefault(n => Label(n).Equals(t, StringComparison.OrdinalIgnoreCase)) is { } n)
            return n.Id;
        return t.Length > 0 && Knows(t, fqdn) ? Place(t)?.Id ?? t : null;
    }

    /// <summary>Puerto en el que atiende un destino, para no tener que saberlo. Null si no hay uno claro.</summary>
    public (string Protocol, string Ports)? Listens(string spec)
    {
        if (spec.Contains(',', StringComparison.Ordinal))
            return null;
        var place = Place(spec) ?? ix.Arch.Nodes.FirstOrDefault(n => Fqdn(n)?.Equals(spec, StringComparison.OrdinalIgnoreCase) == true);
        if (place is null)
            return ServiceCatalog.All.FirstOrDefault(d => d.ServiceTag?.Equals(spec, StringComparison.OrdinalIgnoreCase) == true)?.Ports is [var first, ..]
                ? (first.Proto, Text(first.Port))
                : null;
        var all = (place.Service == "subnet" ? ix.Children(place) : [place]).Select(One).OfType<(string, string)>().Distinct().ToList();
        return all.Count == 1 ? all[0] : null;

        (string, string)? One(Node n)
        {
            var at = n.Service == "privateEndpoint" ? ix.PrivateEndpointTarget(n) ?? n : n;
            if (at.Get("listenPorts")?.Replace(" ", "", StringComparison.Ordinal) is { Length: > 0 } own && RuleText.ValidPorts(own))
                return ("Tcp", own);
            return ix.Def(at)?.Ports is [var p, ..] ? (p.Proto, Text(p.Port)) : null;
        }
        static string Text(int port) => port.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>La línea con los nombres en lugar de los identificadores, para trazas e informes.</summary>
    public static string Line(ArchIndex ix, string text) =>
        Replace(text, id => ix.Node(id) is { } n && (n.Service is "subnet" or "onPremises" || ix.IpOf(n) is not null) ? n.Name : null);

    /// <summary>Cambia identificadores en unas reglas, por ejemplo al pegar una copia.</summary>
    public static string Rename(string text, IReadOnlyDictionary<string, string> ids) =>
        string.Join('\n', text.Split('\n').Select(l => l.TrimStart().StartsWith('#') ? l : Replace(l, ids.GetValueOrDefault)));

    private static string Replace(string line, Func<string, string?> name) =>
        string.Join(' ', line.Split(' ').Select(f => string.Join(',', f.Split(',').Select(t => name(t) ?? t))));

    /// <summary>Lo que hay que saber de una regla antes de fiarse de ella. Null si nada.</summary>
    /// <param name="earlier">Las que se evalúan antes, en orden.</param>
    public string? Warning(RuleKind kind, RuleFields rule, IEnumerable<RuleFields> earlier)
    {
        var lost = rule.Source.Split(',').Concat(rule.Destination.Split(',')).FirstOrDefault(t => !Knows(t, kind == RuleKind.Firewall));
        if (lost is not null)
            return $"«{lost}» no está en el diagrama. Azure no aceptaría esta regla.";
        if (earlier.FirstOrDefault(e => Covers(e, rule)) is { } cover)
            return cover.Allow == rule.Allow ? "No hace falta: otra regla anterior ya hace lo mismo." : "No actúa nunca: otra regla anterior decide antes.";
        return
            kind == RuleKind.Nsg
            && rule is { Inbound: true, Allow: true }
            && rule.Source.Split(',')
                .Any(s =>
                    s is "*" or "0.0.0.0/0" || s.Equals("Any", StringComparison.OrdinalIgnoreCase) || s.Equals("Internet", StringComparison.OrdinalIgnoreCase)
                )
            ? "Deja entrar desde todo Internet."
            : null;
    }

    /// <summary>Una regla en una frase.</summary>
    public string Describe(RuleKind kind, RuleFields r) =>
        $"{(r.Allow ? "permitir" : "denegar")} {PortNames.Show(r.Ports)}, {Show(r.Source)} → {Show(r.Destination)}"
        + (
            kind == RuleKind.Nsg
                ? r.Inbound
                    ? " (entrada)"
                    : " (salida)"
                : ""
        );

    /// <summary>¿Decide la primera sobre todo el tráfico de la segunda?</summary>
    public bool Covers(RuleFields e, RuleFields r) =>
        (e.Protocol == "*" || e.Protocol.Equals(r.Protocol, StringComparison.OrdinalIgnoreCase))
        && PortNames.Covers(e.Ports, r.Ports)
        && Wider(e.Source, r.Source)
        && Wider(e.Destination, r.Destination);

    // Solo afirma lo que es seguro: una etiqueta de Azure no se compara con un rango.
    private bool Wider(string all, string some)
    {
        var wide = all.Split(',');
        return some.Split(',')
            .All(t =>
                wide.Any(w =>
                    w is "*" || w.Equals("Any", StringComparison.OrdinalIgnoreCase) || w.Equals(t, StringComparison.OrdinalIgnoreCase) || Within(w, t)
                )
            );
    }

    private bool Within(string wide, string token) => Range(wide) is { } w && Range(token) is { } t && w.Contains(t);

    private Cidr? Range(string token) =>
        Cidr.TryParse(token, out var c) ? c
        : Place(token) is not { } n ? null
        : n.Service == "subnet" ? ix.Prefix(n)
        : ix.IpOf(n) is { } ip ? new Cidr(ip, 32)
        : null;
}
