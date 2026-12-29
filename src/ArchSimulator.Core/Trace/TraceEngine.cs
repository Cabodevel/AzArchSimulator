using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Trace;

/// <summary>Sigue una conexión por el modelo declarado y se detiene en el primer fallo o dato ausente.</summary>
public sealed partial class TraceEngine(ArchIndex ix)
{
    private enum Origin
    {
        Vnet,
        OnPrem,
        Internet,
        AzurePublic,
    }

    private sealed record Source(Node Node, Origin Origin, Node? Subnet, Node? Vnet, uint? Ip, bool Integrated);

    private TraceResult _r = null!;
    private readonly List<(Node Appliance, bool Snat)> _appliances = [];
    private string _proto = "Tcp";
    private int _port;

    public TraceEngine(Architecture a)
        : this(new ArchIndex(a)) { }

    /// <summary>Una conexión directa entre dos elementos.</summary>
    public TraceResult Trace(TraceRequest req)
    {
        _r = new TraceResult { Request = req };
        _appliances.Clear();
        _proto = req.Protocol;
        _port = req.Port;
        if (ix.Node(req.From) is not { } from || ix.Node(req.To) is not { } to)
        {
            Add("Inicio", HopStatus.Fail, "Origen o destino inexistente", "Elige dos elementos del diagrama.");
            return _r;
        }
        Visit(from);
        Run(from, to, req.CheckIdentity);
        return _r;
    }

    /// <summary>Sigue los enlaces de tráfico declarados a través de proxies L7 (Front Door, Application Gateway, APIM), un tramo por conexión.</summary>
    public List<TraceResult> TraceChain(TraceRequest req)
    {
        var path = ChainPath(req.From, req.To);
        if (path is null || path.Count < 2)
            return [Trace(req)];
        var legs = new List<TraceResult>();
        foreach (var l in path)
        {
            var leg = Trace(new(l.From, l.To, l.Get("protocol") ?? "Tcp", PortOf(l, req.Port), req.CheckIdentity));
            legs.Add(leg);
            if (leg.Outcome != TraceOutcome.Allowed)
                break;
        }
        return legs;
    }

    public int PortOf(Link l, int fallback) =>
        int.TryParse(l.Get("port"), out var p) ? p
        : ix.Node(l.To) is { } t && ix.Def(ix.Host(t)) is { Ports.Length: > 0 } d ? d.Ports[0].Port
        : fallback;

    private List<Link>? ChainPath(string from, string to)
    {
        var prev = new Dictionary<string, Link>();
        var seen = new HashSet<string> { from };
        var q = new Queue<string>([from]);
        while (q.TryDequeue(out var id))
        {
            if (id == to)
            {
                var path = new List<Link>();
                for (var c = to; c != from; c = prev[c].From)
                    path.Insert(0, prev[c]);
                return path;
            }
            var n = ix.Node(id)!;
            if (id != from && ix.Def(n)?.IsL7Proxy != true)
                continue;
            foreach (var l in ix.LinksOf(n, LinkKind.Traffic).Where(l => l.From == id))
                if (seen.Add(l.To))
                {
                    prev[l.To] = l;
                    q.Enqueue(l.To);
                }
        }
        return null;
    }

    private void Run(Node from, Node to, bool identity)
    {
        var dst = ix.Host(to);
        var src = ResolveSource(from);
        if (src is null)
            return;
        if (!ResolveDestination(src, dst, out var ip, out var pe))
            return;

        var target = pe ?? dst;
        var ok = ip is { } dip ? ReachPrivate(src, target, dip) : ReachPublic(src, dst);
        if (!ok)
            return;
        Visit(target);
        if (pe is not null)
        {
            if (pe.Get("approval") is "pending" or "rejected")
            {
                Add("Private endpoint", HopStatus.Fail, "Conexión no aprobada", $"{pe.Name} está en estado '{pe.Get("approval")}'.", pe.Id);
                return;
            }
            Add(
                "Private endpoint",
                HopStatus.Pass,
                $"{pe.Name} entrega a {dst.Name}",
                "Private Link lleva el tráfico al servicio. El firewall del servicio no se aplica a private endpoints.",
                pe.Id,
                dst.Id
            );
            Visit(dst);
        }
        if (!CheckPort(dst))
            return;
        if (!CheckEncryption(from, to))
            return;
        if (identity && !CheckIdentity(from, to, dst))
            return;
        if (ip is not null)
            CheckReturn(src, target, pe is not null);
    }

    private Source? ResolveSource(Node from)
    {
        if (from.Service == "internet" || from.Service == "externalApi")
            return new(from, Origin.Internet, null, null, null, false);
        if (from.Service == "onPremises")
        {
            if (Cidr.TryParseList(from.Get("cidr"), out var c))
                return new(from, Origin.OnPrem, null, null, c[0].Base + 10, false);
            Missing("Origen", from, "cidr", "No se han declarado los rangos de la red on-premises.");
            return null;
        }
        var subnet = ix.Subnet(from);
        var integrated = subnet is null;
        subnet ??= ix.IntegrationSubnet(from);
        if (subnet is null)
        {
            if (ix.Def(from)?.Placement == Placement.Injected)
            {
                Add(
                    "Origen",
                    HopStatus.Fail,
                    $"{from.Name} no está en ninguna subnet",
                    "Este servicio solo existe dentro de una subnet. Colócalo en una.",
                    from.Id
                );
                return null;
            }
            Add(
                "Origen",
                HopStatus.Info,
                $"{from.Name} sale por la red pública de Azure",
                "No está integrado en ninguna VNet: no alcanza direcciones privadas.",
                from.Id
            );
            return new(from, Origin.AzurePublic, null, null, null, false);
        }
        if (ix.Prefix(subnet) is not { } p)
        {
            Missing("Origen", subnet, "prefix", $"La subnet {subnet.Name} no tiene un prefijo válido.");
            return null;
        }
        var ip = integrated ? p.Base + 5 : ix.IpOf(from);
        if (ip is null)
        {
            Missing("Origen", from, "ip", "No quedan direcciones libres en la subnet.");
            return null;
        }
        Add(
            "Origen",
            HopStatus.Pass,
            $"{from.Name} en {subnet.Name}",
            integrated ? $"Sale por integración con VNet, desde {p}." : $"Dirección {Cidr.Ip(ip.Value)}.",
            from.Id,
            subnet.Id
        );
        return new(from, Origin.Vnet, subnet, ix.Vnet(subnet), ip, integrated);
    }

    private void CheckReturn(Source src, Node target, bool isPe)
    {
        if (src.Ip is not { } sip || target.Service == "onPremises" || ix.Subnet(target) is not { } ds)
            return;
        var statefuls = _appliances.Where(a => !a.Snat).Select(a => a.Appliance).ToList();
        if (isPe)
        {
            if (statefuls.Count > 0)
                Add(
                    "Retorno",
                    HopStatus.Info,
                    "Posible asimetría con el private endpoint",
                    "Con reglas de red no hay SNAT hacia direcciones privadas. Microsoft recomienda reglas de aplicación o forzar SNAT.",
                    statefuls[0].Id,
                    target.Id
                );
            return;
        }
        if (_appliances.Count > 0 && statefuls.Count == 0)
        {
            Add("Retorno", HopStatus.Pass, "Respuesta por el mismo firewall", "El SNAT mantiene la simetría.", ds.Id);
            return;
        }
        var back = Routing.Select(ix, ds, sip);
        var via = back is { NextHop: "VirtualAppliance" } ? ix.Of(ArchIndex.Appliances).FirstOrDefault(n => ix.IpOf(n) == back.Ip) : null;
        if (statefuls.Count == 0 && via is null && back is { NextHop: not ("None" or "Internet") })
        {
            Add("Retorno", HopStatus.Pass, "Respuesta por el mismo camino", $"{ds.Name}: {back.Text}", ds.Id);
            return;
        }
        if (via is not null && statefuls.Contains(via))
        {
            Add("Retorno", HopStatus.Pass, $"Respuesta por {via.Name}", $"{ds.Name}: {back!.Text}", ds.Id, via.Id);
            return;
        }
        Add(
            "Retorno",
            HopStatus.Fail,
            "Enrutamiento asimétrico",
            statefuls.Count > 0
                ? $"La ida pasa por {statefuls[0].Name}, pero {ds.Name} responde por '{back?.Text ?? "ninguna ruta"}'. El firewall descarta la conexión. Añade una UDR en {ds.Name}."
                : $"La ida es directa, pero {ds.Name} responde por '{back?.Text ?? "ninguna ruta"}'.",
            ds.Id
        );
    }

    private void Visit(Node n)
    {
        if (_r.Path.LastOrDefault() != n.Id)
            _r.Path.Add(n.Id);
    }

    private void Add(string stage, HopStatus s, string title, string detail, params string[] elements) => _r.Hops.Add(new(stage, s, title, detail, elements));

    private void Add(string stage, HopStatus s, string title, string detail, string[] elements, string? missing) =>
        _r.Hops.Add(new(stage, s, title, detail, elements, missing));

    private bool Missing(string stage, Node n, string prop, string detail)
    {
        var label = ix.Def(n)?.Prop(prop)?.Label ?? prop;
        Add(stage, HopStatus.Unknown, $"Falta un dato: {label}", detail, [n.Id], $"{n.Id}.{prop}");
        return false;
    }
}
