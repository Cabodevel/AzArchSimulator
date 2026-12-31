using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Proposals;

/// <summary>Lo que se ha completado solo.</summary>
/// <param name="Added">Elementos nuevos, sin posición, y junto a cuál conviene dibujarlos.</param>
/// <param name="Notes">Frases para contarlo. Vacío si no hay nada que contar.</param>
public sealed record Completion(List<(Node Node, Node Near)> Added, List<string> Notes);

/// <summary>Una ayuda de red para el elemento seleccionado.</summary>
/// <param name="Proposal">Lo que hace su botón. Null si solo informa.</param>
/// <param name="Choose">Hay que elegir una VNet en el panel «Red».</param>
public sealed record NetworkHint(string Text, string? Action = null, Proposal? Proposal = null, bool Choose = false);

/// <summary>Completa lo que solo tiene una respuesta al conectar o colocar elementos, y da pistas sobre el resto.</summary>
public static class ConnectAdvisor
{
    /// <summary>
    /// ¿Se crea sin preguntar? Solo lo que tiene una única respuesta. Lo que cuesta dinero, cierra accesos o admite varias opciones se ofrece.
    /// Es el sitio donde mover la frontera entre cómodo e invasivo.
    /// </summary>
    private static bool Obvious(ArchIndex ix, Node endpoint, Node target) =>
        // Cada subrecurso de Storage tiene su zona: hasta elegirlo no se sabe cuál.
        target.Service == "storage"
            ? !string.IsNullOrWhiteSpace(endpoint.Get("groupId"))
            : ix.ZonesFor(target).Count(z => !z.Contains('{')) == 1;

    /// <summary>Completa el diseño alrededor de lo que se acaba de tocar. Nunca cambia un valor ya declarado.</summary>
    /// <param name="touched">Conexiones o elementos recién creados o movidos.</param>
    public static Completion Complete(Architecture a, IReadOnlyCollection<string> touched)
    {
        var done = new Completion([], []);
        AddressPlanner.Assign(a, touched.ToHashSet());
        foreach (var id in touched)
            if (a.Links.FirstOrDefault(l => l.Id == id) is { Kind: LinkKind.VnetIntegration } l)
                Delegate(a, l, done.Notes);
        var ix = new ArchIndex(a);
        var endpoints = touched
            .SelectMany(id =>
                ix.Node(id) is { } n ? ix.Descendants(n).Prepend(n) : a.Links.Where(l => l.Id == id).SelectMany(l => new[] { ix.Node(l.From), ix.Node(l.To) })
            )
            .OfType<Node>()
            .Where(n => n.Service == "privateEndpoint")
            .Distinct()
            .ToList();
        foreach (var pe in endpoints)
        {
            // Cada endpoint puede aprovechar la zona que ha creado el anterior.
            ix = new(a);
            if (ix.PrivateEndpointTarget(pe) is { } target && Obvious(ix, pe, target) && NetworkAdvisor.Register(ix, pe) is { } p)
                Add(a, p, pe, done);
        }
        return done;
    }

    private static void Delegate(Architecture a, Link l, List<string> notes)
    {
        if (
            a.Find(l.From) is not { } service
            || a.Find(l.To) is not { } subnet
            || !string.IsNullOrWhiteSpace(subnet.Get("delegation"))
            || a.Nodes.Any(n => n.Parent == subnet.Id)
            || a.Links.Any(o => o != l && o.Kind == LinkKind.VnetIntegration && o.To == subnet.Id)
            || NetworkSupport.Resolve(service, NetKind.Integration) is not { State: NetState.Supported, Mode.Delegation: { } to }
        )
            return;
        subnet.Props["delegation"] = to;
        notes.Add($"{subnet.Name} se ha delegado en {to}, como exige {service.Name}.");
    }

    private static void Add(Architecture a, Proposal p, Node pe, Completion done)
    {
        foreach (var op in p.Add)
        {
            var node = new Node
            {
                Id = op.Id,
                Service = op.Service,
                Name = op.Name,
                Parent = op.Parent.Length > 0 ? op.Parent : null,
                W = AutoLayout.NodeW,
                H = AutoLayout.NodeH,
            };
            foreach (var s in p.Set.Where(s => s.Id == op.Id))
                node.Props[s.Key] = s.Value;
            a.Nodes.Add(node);
            done.Added.Add((node, pe));
        }
        foreach (var c in p.Connect)
        {
            var kind = Enum.Parse<LinkKind>(c.Kind);
            a.Links.Add(
                new()
                {
                    Id = a.NewId(kind.ToString().ToLowerInvariant()),
                    Kind = kind,
                    From = c.From,
                    To = c.To,
                }
            );
        }
        var registered = p.Connect.Any(c => c.From == pe.Id);
        var vnet = p.Connect.Select(c => a.Find(c.To)).FirstOrDefault(n => n?.Service == "vnet");
        var zone = p.Connect.SelectMany(c => new[] { a.Find(c.From), a.Find(c.To) }).First(n => n?.Service == "privateDnsZone")!;
        var verbs = new List<string>();
        if (p.Add.Count > 0)
            verbs.Add("creado");
        if (registered)
            verbs.Add($"conectado con {pe.Name}");
        if (vnet is not null)
            verbs.Add($"enlazado a {vnet.Name}");
        done.Notes.Add($"El DNS privado {zone.Name} se ha {(verbs.Count > 1 ? string.Join(", ", verbs[..^1]) + " y " + verbs[^1] : verbs[0])}.");
    }

    /// <summary>Qué le falta de red al elemento, en frases y con su arreglo.</summary>
    public static List<NetworkHint> Hints(Architecture a, string id)
    {
        var ix = new ArchIndex(a);
        if (a.Links.FirstOrDefault(l => l.Id == id) is { Kind: LinkKind.Traffic } link)
            return Call(a, ix, link);
        if (ix.Node(id) is not { } n)
            return [];
        return n.Service switch
        {
            "vnet" => Range(a, n, "addressSpace"),
            "subnet" when ix.Vnet(n) is null => [new("Colócala dentro de una VNet.")],
            "subnet" => Range(a, n, "prefix"),
            "privateEndpoint" => Endpoint(ix, n),
            "nsg" or "routeTable" or "natGateway" when !ix.LinksOf(n, LinkKind.Association).Any() =>
            [
                new("Aún no actúa sobre nada. Conéctalo con una subnet."),
            ],
            _ => [.. Foundry(ix, n), .. NetworkAdvisor.For(a, id) is { Complete: false } advice ? new[] { Missing(advice) } : []],
        };
    }

    /// <summary>Foundry suele estar en otra región por sus modelos. Lo que eso exige depende de si tiene agentes en red.</summary>
    private static IEnumerable<NetworkHint> Foundry(ArchIndex ix, Node n)
    {
        if (n.Service != "foundryAccount" || ix.Region(n) is not { } region)
            yield break;
        var vnets = ix.Of("vnet").Where(v => ix.Region(v) is { } r && r != region).ToList();
        if (vnets.Count == 0 || vnets.Count < ix.Of("vnet").Count() || ix.Children(n).Any(c => c.Service == "agentService"))
            yield break;
        yield return new(
            $"Está en {RegionCatalog.NameOf(region)} y la red en {RegionCatalog.NameOf(ix.Region(vnets[0])!)}. Para llamar a sus modelos basta un private endpoint en {vnets[0].Name}: no hace falta peering."
        );
    }

    private static List<NetworkHint> Range(Architecture a, Node n, string key)
    {
        if (!string.IsNullOrWhiteSpace(n.Get(key)))
            return [];
        var copy = a.Clone();
        AddressPlanner.Assign(copy, new HashSet<string> { n.Id });
        if (copy.Find(n.Id)!.Get(key) is not { } free)
            return [new("No tiene rango de direcciones, y no queda ninguno libre que proponer. Revisa el de la VNet.")];
        var p = new Proposal { Summary = $"Rango de {n.Name}." };
        p.Set.Add(
            new()
            {
                Id = n.Id,
                Key = key,
                Value = free,
            }
        );
        return [new("No tiene rango de direcciones: sin él no se puede comprobar la red.", $"Usar {free}", p)];
    }

    private static List<NetworkHint> Endpoint(ArchIndex ix, Node pe)
    {
        var hints = new List<NetworkHint>();
        if (ix.Subnet(pe) is null)
            hints.Add(new("Colócalo dentro de una subnet: de ella toma su IP privada."));
        if (ix.PrivateEndpointTarget(pe) is not { } target)
            hints.Add(new("Conéctalo con el servicio al que da entrada privada."));
        else if (target.Service == "storage" && string.IsNullOrWhiteSpace(pe.Get("groupId")))
            hints.Add(new($"Elige abajo el subrecurso de {target.Name} (blob, file, queue…). De él depende su DNS."));
        else if (NetworkAdvisor.Register(ix, pe) is { } p)
            hints.Add(new($"Sin DNS privado, el nombre de {target.Name} sigue llevando a su dirección pública.", "Crear su DNS", p));
        return hints;
    }

    private static NetworkHint Missing(NetworkAdvice advice)
    {
        if (advice.Vnets.Count > 0)
            return new($"{advice.Pattern}: falta elegir en qué VNet.", "Elegirla", Choose: true);
        if (advice.Steps.FirstOrDefault(s => s.Title == NetworkAdvisor.OtherRegion) is { } far)
            return new(far.Detail, advice.Proposal is null ? null : "Ver cómo quedaría", advice.Proposal);
        var missing = advice
            .Steps.Where(s => s.State == StepState.Missing)
            .Select(s => s.Title.ToLowerInvariant().Replace("dns", "DNS", StringComparison.Ordinal))
            .ToList();
        if (advice.Proposal is { } p && missing.Count > 0)
            return new($"{advice.Pattern}. Falta: {string.Join(", ", missing)}.", "Ver cómo quedaría", p);
        return new(advice.Steps.First(s => s.State == StepState.Blocked).Detail);
    }

    /// <summary>El destino ya tiene entrada privada: falta que quien llama pueda llegar a ella.</summary>
    private static List<NetworkHint> Exit(Architecture a, ArchIndex ix, Node from, Node target)
    {
        if (
            ServiceCatalog.Find(from.Service) is not { CanIntegrate: true }
            || ix.Subnet(from) is not null
            || ix.IntegrationSubnet(from) is not null
            || NetworkAdvisor.For(a, from.Id) is not { Complete: false } advice
        )
            return [];
        var next = Missing(advice);
        return
        [
            next with
            {
                Text =
                    $"{from.Name} aún no llega al private endpoint de {target.Name}: tiene que salir por la VNet. {(next.Proposal is null ? next.Text : "")}".TrimEnd(),
            },
        ];
    }

    private static List<NetworkHint> Call(Architecture a, ArchIndex ix, Link l)
    {
        if (ix.Node(l.From) is not { } from || ix.Node(l.To) is not { } to || from.Service == "internet")
            return [];
        var target = ix.Host(to);
        if (ix.Subnet(target) is not null)
            return [];
        if (ix.PrivateEndpointsOf(target).Any())
            return Exit(a, ix, ix.Host(from), target);
        if (NetworkAdvisor.For(a, target.Id) is not { } advice)
            return [];
        if (advice.Steps.All(s => s.Title != "Private endpoint"))
            return [];
        var text = $"{from.Name} llama a {target.Name} por su dirección pública.";
        return advice.Vnets.Count > 0 ? [new(text, "Hacerlo privado", Choose: true)]
            : advice.Proposal is { } p ? [new(text, "Hacerlo privado", p)]
            : [new($"{text} {advice.Steps.First(s => s.State == StepState.Blocked).Detail}")];
    }
}
