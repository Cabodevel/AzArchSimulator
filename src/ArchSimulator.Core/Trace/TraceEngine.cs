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

    /// <summary>El destino es un pod con su propio balanceador público.</summary>
    private bool _published;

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
            Uncertain();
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
            if (id != from && ix.Def(n)?.IsL7Proxy != true && n.Service != "trafficManager")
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
        if (to.Service == "trafficManager")
        {
            var any = ix.LinksOf(to, LinkKind.Traffic).Any(l => l.From == to.Id);
            Add(
                "DNS",
                any ? HopStatus.Pass : HopStatus.Fail,
                any ? "Devuelve la dirección de uno de sus endpoints" : $"{to.Name} no tiene endpoints",
                any
                    ? "Traffic Manager solo responde DNS: el cliente se conecta después directamente al endpoint."
                    : "Conéctalo con los servicios entre los que reparte.",
                to.Id
            );
            if (!any)
                Uncertain();
            Visit(to);
            return;
        }
        if (dst != to && ix.Host(from) == dst && ix.Def(to)?.Prop("exposure") is not null)
        {
            InsideHost(from, to, dst);
            return;
        }
        _published = false;
        var src = ResolveSource(from);
        if (src is null || !Exposed(src, to))
            return;
        if (ix.Parent(dst) is { Service: "virtualHub" } hub)
        {
            var hybrid = from.Service == "onPremises" && dst.Service is "vpnGateway" or "expressRouteGateway";
            Add(
                "Ruta",
                hybrid ? HopStatus.Pass : HopStatus.Fail,
                hybrid ? $"Llega a {hub.Name}" : $"{dst.Name} no es un destino",
                hybrid ? "Es la conexión híbrida de la Virtual WAN." : $"Está dentro de {hub.Name}: el tráfico lo atraviesa. Traza hasta el servicio final.",
                dst.Id,
                hub.Id
            );
            if (hybrid)
                Visit(dst);
            else
                Uncertain();
            return;
        }
        if (!ResolveDestination(src, dst, out var ip, out var pe))
            return;

        var target = pe ?? dst;
        var ok = ip is { } dip ? ReachPrivate(src, target, dip) : ReachPublic(src, dst);
        if (!ok)
            return;
        Visit(target);
        if (pe is not null)
        {
            if (!Admits("Private endpoint", dst, NetKind.PrivateEndpoint, pe))
                return;
            if (pe.Get("approval") is "pending" or "rejected")
            {
                Add("Private endpoint", HopStatus.Fail, "Conexión no aprobada", $"{pe.Name} está en estado '{pe.Get("approval")}'.", pe.Id);
                if (pe.Get("approval") == "pending")
                    Uncertain();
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
        if (dst.Service == "privateLinkService" && !Provider(dst))
            return;
        if (dst != to)
            Visit(to);
        if (!CheckPort(ix.Def(to)?.Prop("listenPorts") is not null ? to : dst))
            return;
        if (!CheckEncryption(from, to))
            return;
        if (identity && !CheckIdentity(from, to, dst))
            return;
        if (ip is not null)
            CheckReturn(src, target, pe is not null);
    }

    /// <summary>Entre pods del mismo clúster, o entre aplicaciones del mismo entorno, el tráfico no sale de él.</summary>
    private void InsideHost(Node from, Node to, Node host)
    {
        var aks = host.Service == "aks";
        var policy = host.Get("networkPolicy");
        if (!aks && to.Get("exposure") == "none")
        {
            Add(
                "Publicación",
                HopStatus.Fail,
                $"{to.Name} no tiene entrada",
                "Actívala, al menos como interna, para que otras aplicaciones lleguen a ella.",
                to.Id
            );
            return;
        }
        Add(
            "Ruta",
            HopStatus.Pass,
            $"Dentro de {host.Name}",
            !aks ? "El tráfico no sale del entorno de Container Apps."
                : policy is null or "none" ? "El tráfico no sale del clúster y ninguna network policy lo filtra."
                : $"El tráfico no sale del clúster. Las network policies ({policy}) no están en el diagrama: se supone que lo permiten.",
            host.Id
        );
        if (aks && policy is not (null or "none"))
            Uncertain();
        Visit(host);
        Visit(to);
        if (CheckPort(ix.Def(to)?.Prop("listenPorts") is not null ? to : host))
            CheckEncryption(from, to);
    }

    /// <summary>¿Publica la carga su puerto fuera del clúster o del entorno?</summary>
    private bool Exposed(Source src, Node to)
    {
        // Fuera de su plataforma no se ejecuta: lo explica la resolución del destino.
        if (ix.Def(to)?.Prop("exposure") is null || ix.Host(to) == to)
            return true;
        var host = ix.Host(to);
        var outside = src.Origin is Origin.Internet or Origin.AzurePublic;
        switch (to.Get("exposure"))
        {
            case null:
                return Missing("Publicación", to, "exposure", $"No se ha declarado desde dónde se alcanza {to.Name}.");
            case "public" or "external":
                _published = to.Service == "pod";
                Add("Publicación", HopStatus.Pass, $"{to.Name} admite tráfico de fuera de {host.Name}", "", to.Id);
                return true;
            case "internalLoadBalancer" when !outside:
                Add("Publicación", HopStatus.Pass, $"{to.Name} tiene un balanceador interno", "Se alcanza desde la red privada.", to.Id);
                return true;
            case "internalLoadBalancer":
                Add("Publicación", HopStatus.Fail, "Balanceador interno", $"{to.Name} solo se alcanza desde la red privada.", to.Id);
                return false;
            default:
                Add(
                    "Publicación",
                    HopStatus.Fail,
                    $"{to.Name} no se publica fuera de {host.Name}",
                    "Cambia su publicación o llega a través de otra carga que sí se publique.",
                    to.Id
                );
                return false;
        }
    }

    /// <summary>Lado del proveedor de un Private Link Service.</summary>
    private bool Provider(Node dst)
    {
        var lb = ix.Linked(dst, LinkKind.Association, "loadBalancer").FirstOrDefault();
        Add(
            "Private Link Service",
            lb is null ? HopStatus.Fail : HopStatus.Pass,
            lb is null ? $"{dst.Name} no publica nada" : $"{dst.Name} entrega a {lb.Name}",
            lb is null ? "Asócialo a un Load Balancer Standard." : "El destino ve la IP NAT del servicio, no la del consumidor.",
            lb is null ? [dst.Id] : [dst.Id, lb.Id]
        );
        if (lb is not null)
            Visit(lb);
        else
            Uncertain();
        return lb is not null;
    }

    private Source? ResolveSource(Node from)
    {
        if (from.Service == "trafficManager")
        {
            Add(
                "Origen",
                HopStatus.Info,
                "El cliente se conecta directamente",
                $"{from.Name} solo le ha dado la dirección. Se supone un cliente en Internet.",
                from.Id
            );
            return new(from, Origin.Internet, null, null, null, false);
        }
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
            if (ix.Def(ix.Host(from))?.Placement == Placement.Injected)
            {
                Add(
                    "Origen",
                    HopStatus.Fail,
                    $"{from.Name} no está en ninguna subnet",
                    "Este servicio solo existe dentro de una subnet. Colócalo en una.",
                    from.Id
                );
                Uncertain();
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
        // La integración puede ser del propio recurso o de la plataforma que lo ejecuta.
        var link = integrated ? ix.IntegrationLink(from) : null;
        var bearer = link is not null && (link.From == from.Id || link.To == from.Id) ? from : ix.Host(from);
        if (!Admits("Origen", bearer, integrated ? NetKind.Integration : NetKind.Injection, subnet))
            return null;
        if (ix.Prefix(subnet) is not { } p)
        {
            Missing("Origen", subnet, "prefix", $"La subnet {subnet.Name} no tiene un prefijo válido.");
            return null;
        }
        var ip = integrated ? p.Base + 5 : ix.IpOf(ix.Host(from));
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
        if (back?.NextHop == "VirtualHub" && statefuls.All(a => ix.Ancestor(a, "virtualHub") is not null))
        {
            Add("Retorno", HopStatus.Pass, "Respuesta por Virtual WAN", $"{ds.Name}: {back.Text}", ds.Id);
            return;
        }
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

    /// <summary>¿Admite el plan del recurso este modo de red?</summary>
    private bool Admits(string stage, Node n, NetKind kind, Node other)
    {
        var a = NetworkSupport.Resolve(n, kind);
        if (a.State == NetState.Supported)
            return true;
        var why = NetworkSupport.Explain(n, kind, a);
        if (a.State == NetState.Unknown)
            Add(stage, HopStatus.Unknown, $"Falta un dato: {ix.Def(n)?.Prop("sku")?.Label ?? "plan"}", why, [n.Id], $"{n.Id}.sku");
        else
            Add(stage, HopStatus.Fail, a.Allowed.Length > 0 ? $"El plan de {n.Name} no lo admite" : $"{n.Name} no lo admite", why, n.Id, other.Id);
        Uncertain();
        return false;
    }

    private void Visit(Node n)
    {
        if (_r.Path.LastOrDefault() != n.Id)
            _r.Path.Add(n.Id);
    }

    private void Add(string stage, HopStatus s, string title, string detail, params string[] elements) => _r.Hops.Add(new(stage, s, title, detail, elements));

    private void Add(string stage, HopStatus s, string title, string detail, string[] elements, string? missing) =>
        _r.Hops.Add(new(stage, s, title, detail, elements, missing));

    private void Uncertain() => _r.Hops[^1] = _r.Hops[^1] with { Uncertain = true };

    private void Needs(RuleFields? rule) => _r.Hops[^1] = _r.Hops[^1] with { Needs = rule };

    private bool Missing(string stage, Node n, string prop, string detail)
    {
        var label = ix.Def(n)?.Prop(prop)?.Label ?? prop;
        Add(stage, HopStatus.Unknown, $"Falta un dato: {label}", detail, [n.Id], $"{n.Id}.{prop}");
        return false;
    }
}
