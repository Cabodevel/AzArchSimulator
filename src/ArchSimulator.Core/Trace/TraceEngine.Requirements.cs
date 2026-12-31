using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Rules;

namespace ArchSimulator.Core.Trace;

/// <summary>Estado de un requisito de tráfico.</summary>
/// <param name="Status">Pass: se cumple. Fail: no se cumple. Unknown: el diseño no permite afirmarlo.</param>
/// <param name="Legs">Los tramos que lo demuestran.</param>
/// <param name="Missing">Dato que falta, como "elemento.propiedad".</param>
public sealed record RequirementResult(RuleStatus Status, string Message, List<TraceResult> Legs, string? Missing = null);

// Requisitos: lo exigido necesita un camino que funcione; lo prohibido, que no quede ninguno.
public sealed partial class TraceEngine
{
    /// <summary>Etapas posteriores a la llegada del paquete: si fallan, la red lo ha dejado pasar.</summary>
    internal static readonly string[] AfterArrival = ["Protocolo", "Cifrado", "Identidad", "Retorno"];

    private enum Reach
    {
        Stopped,
        Doubt,
        Arrives,
    }

    public RequirementResult Check(Requirement r)
    {
        if (ix.Node(r.From) is not { } from || ix.Node(r.To) is not { } to)
            return new(RuleStatus.Unknown, "El origen o el destino ya no existe.", []);
        return r.Kind == RequirementKind.MustReach ? MustReach(r, from, to) : MustNotReach(r, from, to);
    }

    private RequirementResult MustReach(Requirement r, Node from, Node to)
    {
        var link = ChainPath(r.From, r.To) is [.., var last] ? last : null;
        var known = Ports(to, out _);
        var (proto, port) =
            r.Port is { } p ? (r.Protocol, p)
            : link is not null ? (link.Get("protocol") ?? "Tcp", PortOf(link, known.Count > 0 ? known[0].Port : 443))
            : known.Count > 0 ? known[0]
            : ("", 0);
        if (port == 0)
            return NoPort(from, to);
        var req = new TraceRequest(r.From, r.To, proto, port);
        var routes = Routes(req);
        var best = routes.FirstOrDefault(x => Outcome(x) == TraceOutcome.Allowed);
        if (best is not null)
            return new(RuleStatus.Pass, $"{from.Name} llega a {to.Name} por {proto}/{port}{Through(best)}.", best);
        // Se explica el camino dibujado, no el directo que nadie espera.
        best = routes.FirstOrDefault(x => Outcome(x) == TraceOutcome.Indeterminate);
        if (best is null)
        {
            best = TraceChain(req);
            if (Outcome(best) == TraceOutcome.Allowed)
                best = routes[0];
        }
        var stop = Stop(best)!;
        var fails = Outcome(best) == TraceOutcome.Blocked;
        return new(
            fails ? RuleStatus.Fail : RuleStatus.Unknown,
            fails
                ? $"{from.Name} no llega a {to.Name} por {proto}/{port}. {stop.Title}. {stop.Detail}"
                : $"No se sabe si {from.Name} llega a {to.Name} por {proto}/{port}. {stop.Title}. {stop.Detail}",
            best,
            stop.Missing
        );
    }

    private RequirementResult MustNotReach(Requirement r, Node from, Node to)
    {
        var complete = true;
        List<(string Proto, int Port)> ports = r.Port is { } p ? [(r.Protocol, p)] : Ports(to, out complete);
        (Reach Reach, List<TraceResult> Legs, string Port)? worst = null;
        foreach (var (proto, port) in ports)
        {
            // La falta de un rol no es aislamiento: la identidad no se comprueba.
            var req = new TraceRequest(r.From, r.To, proto, port, false);
            var routes = r.AllowProxy
                ?
                [
                    [Trace(req)],
                ]
                : Routes(req);
            // El DNS tampoco aísla: quien conozca la dirección del private endpoint puede usarla.
            foreach (var pe in ix.PrivateEndpointsOf(ix.Host(to)).Where(x => x.Get("approval") is not ("pending" or "rejected")))
                routes.Add([Trace(req with { To = pe.Id })]);
            foreach (var legs in routes)
                if (Judge(legs) is var j && (worst is null || j > worst.Value.Reach))
                    worst = (j, legs, $"{proto}/{port}");
        }
        if (worst is { Reach: Reach.Arrives } bad)
        {
            var late = Stop(bad.Legs) is { } s ? $" La red lo permite: solo falla después. {s.Title}." : "";
            return new(RuleStatus.Fail, $"{from.Name} llega a {to.Name} por {bad.Port}{Through(bad.Legs, r.To)} y no debe.{late}", bad.Legs);
        }
        if (worst is null || !complete)
            return NoPort(from, to);
        var hop = Stop(worst.Value.Legs) ?? worst.Value.Legs.SelectMany(l => l.Hops).First(h => h.Uncertain);
        return worst.Value.Reach == Reach.Doubt
            ? new(RuleStatus.Unknown, $"No se puede afirmar que {from.Name} no llegue a {to.Name}. {hop.Title}. {hop.Detail}", worst.Value.Legs, hop.Missing)
            : new(RuleStatus.Pass, $"{from.Name} no llega a {to.Name}. {hop.Stage}: {hop.Title}.", worst.Value.Legs);
    }

    /// <summary>¿Prueba este camino que el tráfico llega, o que algo lo detiene?</summary>
    private static Reach Judge(List<TraceResult> legs)
    {
        var hops = legs.SelectMany(l => l.Hops).ToList();
        var stop = hops.FirstOrDefault(h => h.Status == HopStatus.Fail);
        if (stop is not null && !AfterArrival.Contains(stop.Stage))
            return stop.Uncertain ? Reach.Doubt : Reach.Stopped;
        return hops.Any(h => h.Uncertain || h.Status == HopStatus.Unknown) ? Reach.Doubt : Reach.Arrives;
    }

    private static TraceOutcome Outcome(List<TraceResult> legs) =>
        legs.Any(l => l.Outcome == TraceOutcome.Blocked) ? TraceOutcome.Blocked
        : legs.Any(l => l.Outcome == TraceOutcome.Indeterminate) ? TraceOutcome.Indeterminate
        : TraceOutcome.Allowed;

    private static Hop? Stop(List<TraceResult> legs)
    {
        var hops = legs.SelectMany(l => l.Hops).ToList();
        return hops.FirstOrDefault(h => h.Status == HopStatus.Fail) ?? hops.FirstOrDefault(h => h.Status == HopStatus.Unknown);
    }

    /// <summary>La conexión directa y las que pasan por los proxies dibujados, siempre que acaben en el mismo puerto.</summary>
    private List<List<TraceResult>> Routes(TraceRequest req)
    {
        List<List<TraceResult>> routes =
        [
            [Trace(req)],
        ];
        var seen = new HashSet<string>();
        // Primero los caminos seguros: un proxy al que también se llega con dudas no debe heredar la duda.
        var sure = new Queue<(string Id, List<TraceResult> Legs)>([(req.From, [])]);
        var doubtful = new Queue<(string Id, List<TraceResult> Legs)>();
        while (sure.TryDequeue(out var at) || doubtful.TryDequeue(out at))
        {
            if (!seen.Add(at.Id))
                continue;
            foreach (var l in ix.LinksOf(ix.Node(at.Id)!, LinkKind.Traffic).Where(l => l.From == at.Id && !seen.Contains(l.To)))
            {
                var final = l.To == req.To;
                var (proto, port) = (l.Get("protocol") ?? "Tcp", PortOf(l, req.Port));
                if (final ? at.Legs.Count == 0 || port != req.Port || !proto.Equals(req.Protocol, StringComparison.OrdinalIgnoreCase) : !Relays(l.To))
                    continue;
                List<TraceResult> legs = [.. at.Legs, Trace(new(l.From, l.To, proto, port, req.CheckIdentity))];
                if (final)
                    routes.Add(legs);
                else
                    switch (Judge(legs))
                    {
                        case Reach.Arrives when Outcome(legs) == TraceOutcome.Allowed:
                            sure.Enqueue((l.To, legs));
                            break;
                        case Reach.Doubt when Outcome(legs) != TraceOutcome.Blocked:
                            doubtful.Enqueue((l.To, legs));
                            break;
                        // Un proxy a medio dibujar no demuestra nada, pero solo importa si conduce al destino.
                        case Reach.Doubt when ChainPath(l.To, req.To) is not null:
                            routes.Add(legs);
                            break;
                    }
            }
        }
        return routes;
    }

    private bool Relays(string id) => ix.Node(id) is { } n && (ix.Def(n)?.IsL7Proxy == true || n.Service == "trafficManager");

    /// <summary>Puertos que atiende el destino.</summary>
    /// <param name="complete">Falso si no se conocen todos.</param>
    private List<(string Proto, int Port)> Ports(Node to, out bool complete)
    {
        complete = true;
        var own = ix.Def(to)?.Prop("listenPorts") is not null;
        var n = own ? to : ix.Host(to);
        if (!own && ix.Def(n)?.Prop("listenPorts") is null)
        {
            var ports = ix.Def(n)?.Ports ?? [];
            complete = ports.Length > 0;
            return [.. ports.Select(p => (p.Proto, p.Port))];
        }
        var listed = (n.Get("listenPorts") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        List<(string, int)> known =
        [
            .. listed.Where(x => int.TryParse(x, out _)).Select(x => ("Tcp", int.Parse(x, System.Globalization.CultureInfo.InvariantCulture))),
        ];
        complete = known.Count > 0 && known.Count == listed.Length;
        return known;
    }

    private RequirementResult NoPort(Node from, Node to) =>
        new(
            RuleStatus.Unknown,
            $"No se conocen todos los puertos de {to.Name}. Indica el puerto del requisito entre {from.Name} y {to.Name}, o declara los puertos en escucha.",
            [],
            ix.Def(to)?.Prop("listenPorts") is null ? null : $"{to.Id}.listenPorts"
        );

    private string Through(List<TraceResult> legs, string? target = null)
    {
        var via = legs.Skip(1).Select(l => l.Request.From).ToList();
        if (target is not null && legs[^1].Request.To != target)
            via.Add(legs[^1].Request.To);
        return via.Count == 0 ? "" : " a través de " + string.Join(" y ", via.Select(id => ix.Node(id)!.Name));
    }
}
