using System.Globalization;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Network;
using ArchSimulator.Core.Trace;

namespace ArchSimulator.Core.Proposals;

/// <summary>Resultado de crear las reglas a partir de lo dibujado.</summary>
/// <param name="Proposal">Las reglas que faltan. Null si no falta ninguna.</param>
/// <param name="Notes">Lo que hay que saber: lo que no se ha podido comprobar o cerrar, y por qué.</param>
public sealed record RuleAdvice(Proposal? Proposal, IReadOnlyList<string> Notes);

/// <summary>Reglas de un NSG o de un firewall a partir de las conexiones dibujadas. Añade las que faltan: no borra ni reordena las que hay.</summary>
public static class RuleAdvisor
{
    private static readonly RuleFields Closing = new(false, "*", "*", "*", "*", true, 4096);

    /// <summary>Entregan el tráfico con la dirección de quien lo envió, así que es a ese origen al que hay que abrir.</summary>
    private static readonly string[] KeepsSource = ["loadBalancer", "vpnGateway", "expressRouteGateway"];

    public static bool Guards(Node n) => n.Service is "nsg" or "azureFirewall";

    public static RuleAdvice For(Architecture a, string guardId)
    {
        if (a.Find(guardId) is not { } guard || !Guards(guard))
            return new(null, []);
        return guard.Service == "nsg" ? Nsg(a, guard) : Firewall(a, guard);
    }

    private static RuleAdvice Nsg(Architecture a, Node nsg)
    {
        var w = new Work(a, nsg);
        var ix = w.Ix;
        var subnets = ix.Linked(w.Guard, LinkKind.Association, "subnet").ToList();
        if (subnets.Count == 0)
            return new(null, [$"{nsg.Name} no está asociado a ninguna subnet: conéctalo primero con la que deba proteger."]);

        var closed = RuleSheet.Read(RuleKind.Nsg, w.Original).Any(r => r.Rule is { Inbound: true, Closes: true });
        var (needs, unknown) = Inside(ix, subnets);
        // Las reglas se buscan como si el resto ya estuviera cerrado; si no se puede cerrar, al final no se cierra.
        w.Close = !closed;
        w.Apply();

        foreach (var l in Flows(ix).Where(l => KeepsSource.Contains(ix.Node(l.From)!.Service)))
            if (ix.Subnet(ix.Host(ix.Node(l.To)!)) is { } at && subnets.Contains(at))
                foreach (var client in Clients(ix, l.From, []))
                    w.Cover(
                        new(true, l.Get("protocol") ?? "Tcp", Place(ix, client), at.Id, InboundNeeds.Ports(ix.Host(ix.Node(l.To)!), w.Engine.PortOf(l, 443)))
                    );
        w.Follow(n => ix.Subnet(ix.Host(n)) is { } s && subnets.Contains(s) || ix.PrivateEndpointsOf(n).Any(p => ix.Subnet(p) is { } s && subnets.Contains(s)));

        var close = !closed && unknown.Count == 0;
        if (close || closed)
            foreach (var need in needs)
                w.Cover(need);
        w.Close = close;
        w.Apply();
        if (close)
        {
            w.Notes.Insert(0, "El resto de la entrada queda cerrado. La salida no se toca.");
            foreach (var vm in subnets.SelectMany(ix.Children).Where(n => n.Service is "vm" or "vmss"))
                if (ix.Of("bastion").FirstOrDefault() is { } b && !Flows(ix).Any(l => l.From == b.Id && l.To == vm.Id))
                    w.Notes.Add(
                        $"{b.Name} no podrá entrar en {vm.Name}. Si lo usas, dibuja esa conexión con su puerto (22 o 3389) y vuelve a crear las reglas."
                    );
        }
        else if (!closed)
            w.Notes.Add($"No se cierra el resto de la entrada: {string.Join("; ", unknown)}.");
        return w.Finish($"Reglas de {nsg.Name} según las conexiones dibujadas.", "Las reglas ya permiten todo lo dibujado.");
    }

    private static RuleAdvice Firewall(Architecture a, Node firewall)
    {
        var w = new Work(a, firewall);
        w.Apply();
        w.Follow(_ => false);
        return w.Finish(
            $"Reglas de {firewall.Name} según las conexiones dibujadas.",
            w.Crossed
                ? "Las reglas ya permiten todo lo dibujado."
                : "Ninguna conexión dibujada pasa por este firewall. Para llevarla por él hace falta una tabla de rutas en la subnet de origen."
        );
    }

    /// <summary>La regla que deja pasar el tráfico que ha cortado un NSG o un firewall. Null si no se puede escribir.</summary>
    public static Proposal? Allow(Architecture a, TraceRequest request, Hop hop)
    {
        if (hop.Needs is not { } rule || hop.Elements.Select(a.Find).FirstOrDefault(n => n is not null && Guards(n)) is not { } guard)
            return null;
        var w = new Work(a, guard);
        var kind = w.Kind;
        var text = RuleSheet.Put(kind, w.Original, rule);
        bool Stops()
        {
            w.Guard.Props["rules"] = text;
            return w.Engine.Trace(request).Hops.Any(h => h.Status == HopStatus.Fail && h.Needs == rule && h.Elements.Contains(guard.Id));
        }
        // Una regla que ya había puede denegarlo antes: la nueva sube hasta quedar por delante.
        var passed = false;
        while (Stops())
        {
            var row = RuleSheet.Read(kind, text).First(r => r.Rule is { } x && x with { Priority = 0 } == rule);
            if (RuleSheet.Move(kind, text, row.Line, true) is not { } next || next == text)
                return null;
            (text, passed) = (next, true);
        }
        return new()
        {
            Summary = $"{guard.Name}: {w.Names.Describe(kind, rule)}.",
            Set = [Rules(guard.Id, text)],
            Assumptions = passed ? ["Queda por delante de una regla que lo denegaba."] : [],
        };
    }

    private static SetOp Rules(string id, string text) =>
        new()
        {
            Id = id,
            Key = "rules",
            Value = text,
        };

    private static IEnumerable<Link> Flows(ArchIndex ix) =>
        ix.Arch.Links.Where(l => l.Kind == LinkKind.Traffic && ix.Node(l.From) is not null && ix.Node(l.To) is not null);

    /// <summary>Quién envía de verdad el tráfico que reparte un balanceador o un gateway.</summary>
    private static IEnumerable<Node> Clients(ArchIndex ix, string id, HashSet<string> seen) =>
        !seen.Add(id)
            ? []
            : Flows(ix).Where(l => l.To == id).SelectMany(l => KeepsSource.Contains(ix.Node(l.From)!.Service) ? Clients(ix, l.From, seen) : [ix.Node(l.From)!]);

    /// <summary>Un origen tal como se escribe en una regla.</summary>
    private static string Place(ArchIndex ix, Node n) =>
        (ix.Subnet(ix.Host(n)) ?? ix.IntegrationSubnet(n)) is { } s ? s.Id
        : n.Service == "onPremises" ? n.Id
        : n.Service is "internet" or "externalApi" or "trafficManager" ? "Internet"
        : ix.Def(n)?.ServiceTag ?? "AzureCloud";

    /// <summary>Lo que necesita cada subnet para seguir funcionando y lo que impide cerrarla.</summary>
    private static (List<RuleFields> Needs, List<string> Unknown) Inside(ArchIndex ix, List<Node> subnets)
    {
        var needs = new List<RuleFields>();
        var unknown = new List<string>();
        var probed = false;
        var hops = ix.Of("routeTable")
            .SelectMany(t => RuleText.Routes(t.Get("routes")).Rules)
            .Select(r => Cidr.TryIp(r.Ip, out var ip) ? ip : (uint?)null)
            .ToHashSet();
        foreach (var s in subnets)
        {
            var inside = ix.Children(s)
                .Select(n => (Node: n, Integrated: false))
                .Concat(ix.Linked(s, LinkKind.VnetIntegration).Select(n => (Node: n, Integrated: true)))
                .ToList();
            if (inside.Count == 0)
                unknown.Add($"{s.Name} está vacía y no se sabe qué tendrá");
            foreach (var (n, integrated) in inside)
            {
                var profile = InboundNeeds.Of(n, integrated);
                probed |= n.Service != "privateEndpoint" && !(integrated && profile.Rules.Length == 0);
                if (profile.Unknown is { } why)
                    unknown.Add($"en {s.Name} está {n.Name}, y {why}");
                else if (n.Get("ipForwarding") == "true" || ix.IpOf(n) is { } ip && hops.Contains(ip))
                    unknown.Add($"por {n.Name} pasa tráfico de otras redes");
                else if (Flows(ix).Any(l => l.To == n.Id && ix.Linked(ix.Node(l.From)!, LinkKind.Association, "privateLinkService").Any()))
                    unknown.Add($"{n.Name} recibe tráfico de un Private Link Service, con direcciones que no están en el diagrama");
                needs.AddRange(profile.Rules.Select(r => new RuleFields(true, r.Protocol, r.Source == InboundNeeds.Own ? s.Id : r.Source, s.Id, r.Ports)));
                if (Resolves(ix, n))
                    needs.Add(new(true, "*", "VirtualNetwork", s.Id, "53"));
            }
        }
        // Va la primera: puede hacer innecesarias las sondas concretas de un servicio.
        if (probed)
            needs.Insert(0, new(true, InboundNeeds.Probes.Protocol, InboundNeeds.Probes.Source, "*", InboundNeeds.Probes.Ports));
        return (needs, unknown);
    }

    private static bool Resolves(ArchIndex ix, Node n) =>
        ix.Of("vnet")
            .SelectMany(v => (v.Get("dnsServers") ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Any(d => d == n.Id || d.Equals(n.Name, StringComparison.OrdinalIgnoreCase) || Cidr.TryIp(d, out var ip) && ix.IpOf(n) == ip);

    /// <summary>Una copia del diseño en la que se prueban reglas.</summary>
    private sealed class Work
    {
        private readonly Architecture _before;
        private readonly List<RuleFields> _added = [];

        public Work(Architecture a, Node guard)
        {
            _before = a;
            var copy = a.Clone();
            Ix = new(copy);
            Guard = Ix.Node(guard.Id)!;
            Kind = guard.Service == "nsg" ? RuleKind.Nsg : RuleKind.Firewall;
            Original = guard.Get("rules") ?? "";
            Engine = new(Ix);
            Names = new(Ix);
        }

        public ArchIndex Ix { get; }
        public Node Guard { get; }
        public RuleKind Kind { get; }
        public string Original { get; }
        public TraceEngine Engine { get; }
        public RuleNames Names { get; }
        public List<string> Notes { get; } = [];
        public bool Close { get; set; }

        /// <summary>Alguna conexión pasa por aquí.</summary>
        public bool Crossed { get; private set; }

        private string Text()
        {
            var text = _added.Aggregate(Original, (t, r) => RuleSheet.Put(Kind, t, r));
            return Close ? RuleSheet.Put(Kind, text, Closing) : text;
        }

        /// <summary>Sin ninguna regla se deja una nota: así el trazador entiende que están declaradas y vacías.</summary>
        public void Apply() => Guard.Props["rules"] = Text() is { Length: > 0 } t ? t : "#";

        private void Add(RuleFields r)
        {
            var i = r.IsApplication ? -1 : _added.FindIndex(x => x with { Ports = "" } == r with { Ports = "" });
            if (i < 0)
                _added.Add(r);
            else if (!PortNames.Covers(_added[i].Ports, r.Ports))
                _added[i] = r with { Ports = r.Ports == "*" ? "*" : Union(_added[i].Ports, r.Ports) };
            Apply();
        }

        private static string Union(string a, string b) =>
            string.Join(',', a.Split(',').Concat(b.Split(',')).Distinct().OrderBy(p => int.Parse(p.Split('-')[0], CultureInfo.InvariantCulture)));

        /// <summary>Añade el permiso si ninguna regla lo da ya.</summary>
        public void Cover(RuleFields r)
        {
            if (!RuleSheet.Read(Kind, Text()).Any(x => x.Rule is { Allow: true } e && e.Inbound == r.Inbound && Names.Covers(e, r)))
                Add(r);
        }

        /// <summary>Traza lo dibujado y lo exigido, y añade los permisos que faltan aquí.</summary>
        /// <param name="mine">¿Está protegido por este elemento?</param>
        public void Follow(Func<Node, bool> mine)
        {
            foreach (var l in Flows(Ix).ToList())
            {
                var port = Engine.PortOf(l, 0);
                if (port == 0 && (mine(Ix.Node(l.From)!) || mine(Ix.Node(l.To)!)))
                    Notes.Add($"La conexión {Label(l.From, l.To)} no dice su puerto: se ha supuesto el 443.");
                var request = new TraceRequest(l.From, l.To, l.Get("protocol") ?? "Tcp", port == 0 ? 443 : port, false);
                // El camino que sale de un balanceador se comprueba desde quien le envía el tráfico.
                Follow(l.From, l.To, () => Engine.Trace(request).Hops, n => mine(n) && !KeepsSource.Contains(Ix.Node(l.From)!.Service));
            }
            foreach (var r in Ix.Arch.Requirements.Where(r => r.Kind == RequirementKind.MustReach))
                Follow(r.From, r.To, () => [.. Engine.Check(r).Legs.SelectMany(x => x.Hops)], mine);
        }

        private string Label(string from, string to) => $"{Ix.Node(from)?.Name} → {Ix.Node(to)?.Name}";

        private void Follow(string from, string to, Func<List<Hop>> trace, Func<Node, bool> mine)
        {
            var hops = trace();
            Crossed |= hops.Any(h => h.Elements.Contains(Guard.Id));
            // Una conexión puede cruzar el mismo NSG dos veces, al salir y al entrar.
            for (var i = 0; i < 4 && hops.FirstOrDefault(h => h.Status == HopStatus.Fail) is { } stop && stop.Elements.Contains(Guard.Id); i++)
            {
                if (stop.Needs is not { } rule)
                {
                    Notes.Add($"No se puede escribir la regla de {Label(from, to)}: declara el FQDN del destino.");
                    return;
                }
                var kept = _added.ToList();
                Add(rule);
                hops = trace();
                if (!hops.Any(h => h.Status == HopStatus.Fail && h.Needs == rule && h.Elements.Contains(Guard.Id)))
                    continue;
                _added.Clear();
                _added.AddRange(kept);
                Apply();
                Notes.Add($"{Label(from, to)} sigue cortada: una regla tuya la deniega antes. {stop.Title}.");
                return;
            }
            var ours = Ix.Node(from) is { } f && mine(f) || Ix.Node(to) is { } t && mine(t);
            if (ours && hops.FirstOrDefault(h => h.Status is HopStatus.Fail or HopStatus.Unknown) is { } left && !TraceEngine.AfterArrival.Contains(left.Stage))
                Notes.Add($"No se ha podido comprobar {Label(from, to)}. {left.Title}. Arréglalo y vuelve a crear las reglas.");
        }

        public RuleAdvice Finish(string summary, string nothing)
        {
            var notes = Notes.Distinct().ToList();
            var text = Text();
            if (text == Original)
                return new(null, [nothing, .. notes]);
            var was = new TraceEngine(_before);
            foreach (var l in Flows(Ix))
            {
                var request = new TraceRequest(l.From, l.To, l.Get("protocol") ?? "Tcp", Engine.PortOf(l, 443), false);
                if (was.Trace(request).Outcome == TraceOutcome.Allowed && Engine.Trace(request).Outcome != TraceOutcome.Allowed)
                    notes.Add($"Dejaría de funcionar {Label(l.From, l.To)}. Revísalo antes de aplicar.");
            }
            return new(
                new()
                {
                    Summary = summary,
                    Set = [Rules(Guard.Id, text)],
                    Assumptions = notes,
                },
                notes
            );
        }
    }
}
