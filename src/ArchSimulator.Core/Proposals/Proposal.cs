using System.Text.Json.Serialization;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Proposals;

/// <summary>Cambios propuestos por la IA. Son datos: nada se aplica hasta que el usuario lo aprueba.</summary>
public sealed class Proposal
{
    public string Summary { get; set; } = "";
    public List<AddOp> Add { get; set; } = [];
    public List<ConnectOp> Connect { get; set; } = [];
    public List<SetOp> Set { get; set; } = [];
    public List<string> Remove { get; set; } = [];
    public List<string> Assumptions { get; set; } = [];
    public List<string> Questions { get; set; } = [];
    [JsonIgnore] public bool IsEmpty => Add.Count + Connect.Count + Set.Count + Remove.Count == 0;
}

public sealed class AddOp { public string Id { get; set; } = ""; public string Service { get; set; } = ""; public string Name { get; set; } = ""; public string Parent { get; set; } = ""; public string Quote { get; set; } = ""; }
public sealed class ConnectOp { public string Kind { get; set; } = ""; public string From { get; set; } = ""; public string To { get; set; } = ""; public List<Kv> Props { get; set; } = []; }
public sealed class SetOp { public string Id { get; set; } = ""; public string Key { get; set; } = ""; public string Value { get; set; } = ""; public string Quote { get; set; } = ""; }
public sealed class Kv { public string Key { get; set; } = ""; public string Value { get; set; } = ""; public string Quote { get; set; } = ""; }

public sealed record ApplyResult(Architecture Result, List<string> Errors, HashSet<string> Added, HashSet<string> Changed, HashSet<string> Removed);

public static class ProposalApplier
{
    /// <summary>Aplica sobre una copia. Las operaciones no válidas se omiten y se devuelven como errores.</summary>
    public static ApplyResult Apply(Architecture source, Proposal p, HashSet<object>? rejected = null)
    {
        var a = source.Clone();
        var errors = new List<string>();
        void Bad(object op, string message) { rejected?.Add(op); errors.Add(message); }
        var added = new HashSet<string>(); var changed = new HashSet<string>(); var removed = new HashSet<string>();

        foreach (var id in p.Remove)
        {
            if (a.Find(id) is null && a.Links.All(l => l.Id != id)) { Bad(id, $"remove '{id}': no existe."); continue; }
            a.Remove(id); removed.Add(id);
        }

        foreach (var op in p.Add)
        {
            if (string.IsNullOrWhiteSpace(op.Id) || a.Find(op.Id) is not null || a.Links.Any(l => l.Id == op.Id) || a.Annotations.Any(n => n.Id == op.Id)) { Bad(op, $"add '{op.Id}': identificador vacío o repetido."); continue; }
            if (ServiceCatalog.Find(op.Service) is null) { Bad(op, $"add '{op.Id}': el servicio '{op.Service}' no existe en el catálogo."); continue; }
            a.Nodes.Add(new() { Id = op.Id, Service = op.Service, Name = string.IsNullOrWhiteSpace(op.Name) ? op.Id : op.Name.Trim(), Source = string.IsNullOrWhiteSpace(op.Quote) ? null : op.Quote.Trim() });
            added.Add(op.Id);
        }
        // Los padres se asignan después: el modelo puede listar un hijo antes que su contenedor.
        foreach (var op in p.Add.Where(o => added.Contains(o.Id) && !string.IsNullOrWhiteSpace(o.Parent)))
        {
            var node = a.Find(op.Id)!;
            if (SetParent(a, node, op.Parent) is { } e) Bad((op.Id, "parent"), $"add '{op.Id}': {e}");
        }

        foreach (var op in p.Set)
        {
            if (op.Id == "meta") { if (SetMeta(a.Meta, op) is { } me) Bad(op, me); else changed.Add("meta"); continue; }
            if (a.Find(op.Id) is { } n)
            {
                if (op.Key == "name") { if (op.Value.Trim().Length > 0) n.Name = op.Value.Trim(); }
                else if (op.Key == "parent") { if (SetParent(a, n, op.Value) is { } e) { Bad(op, $"set '{op.Id}': {e}"); continue; } }
                else if (Invalid(ServiceCatalog.Find(n.Service)?.Prop(op.Key), op.Key, op.Value) is { } e) { Bad(op, $"set '{op.Id}': {e}"); continue; }
                else n.Props[op.Key] = op.Value;
            }
            else if (a.Links.FirstOrDefault(l => l.Id == op.Id) is { } l)
            {
                if (Invalid(ServiceCatalog.Links[l.Kind].Props.FirstOrDefault(x => x.Key == op.Key), op.Key, op.Value) is { } e) { Bad(op, $"set '{op.Id}': {e}"); continue; }
                l.Props[op.Key] = op.Value;
            }
            else { Bad(op, $"set '{op.Id}': no existe."); continue; }
            if (!added.Contains(op.Id)) changed.Add(op.Id);
        }

        foreach (var op in p.Connect)
        {
            var label = $"connect {op.Kind} {op.From}->{op.To}";
            if (!Enum.TryParse<LinkKind>(op.Kind, true, out var kind) || !Enum.IsDefined(kind)) { Bad(op, $"{label}: tipo de conexión desconocido."); continue; }
            if (a.Find(op.From) is not { } from || a.Find(op.To) is not { } to || from == to) { Bad(op, $"{label}: los extremos deben ser dos elementos existentes."); continue; }
            if (LinkRules.Error(kind, from, to) is { } le) { Bad(op, $"{label}: {le}"); continue; }
            if (a.Links.Any(l => l.Kind == kind && l.From == op.From && l.To == op.To)) continue;
            var props = new Dictionary<string, string>();
            foreach (var kv in op.Props)
                if (Invalid(ServiceCatalog.Links[kind].Props.FirstOrDefault(x => x.Key == kv.Key), kv.Key, kv.Value) is { } e) Bad(kv, $"{label}: {e}");
                else props[kv.Key] = kv.Value;
            var link = new Link { Id = a.NewId(kind.ToString().ToLowerInvariant()), Kind = kind, From = op.From, To = op.To, Props = props };
            a.Links.Add(link); added.Add(link.Id);
        }

        AssignAddresses(a, changed, added);
        if (added.Any(i => a.Find(i) is not null) || removed.Count > 0) AutoLayout.Arrange(a);
        return new(a, errors, added, changed, removed);
    }

    /// <summary>Quita de la propuesta lo que no se pudo aplicar.</summary>
    public static void Prune(Proposal p, HashSet<object> rejected)
    {
        p.Remove.RemoveAll(rejected.Contains); p.Add.RemoveAll(rejected.Contains); p.Set.RemoveAll(rejected.Contains); p.Connect.RemoveAll(rejected.Contains);
        foreach (var a in p.Add.Where(a => rejected.Contains((a.Id, "parent")))) a.Parent = "";
        foreach (var c in p.Connect) c.Props.RemoveAll(rejected.Contains);
    }

    /// <summary>Incorpora correcciones: lo nuevo sustituye a lo anterior con la misma clave.</summary>
    public static void Merge(Proposal p, Proposal fix)
    {
        foreach (var id in fix.Remove)
        {
            if (p.Add.RemoveAll(a => a.Id == id) == 0) { if (!p.Remove.Contains(id)) p.Remove.Add(id); }
            p.Connect.RemoveAll(c => c.From == id || c.To == id); p.Set.RemoveAll(s => s.Id == id);
        }
        p.Add.RemoveAll(a => fix.Add.Any(f => f.Id == a.Id)); p.Add.AddRange(fix.Add);
        p.Connect.RemoveAll(c => fix.Connect.Any(f => f.From == c.From && f.To == c.To && f.Kind.Equals(c.Kind, StringComparison.OrdinalIgnoreCase))); p.Connect.AddRange(fix.Connect);
        p.Set.RemoveAll(s => fix.Set.Any(f => f.Id == s.Id && f.Key == s.Key)); p.Set.AddRange(fix.Set);
    }

    private static string? SetParent(Architecture a, Node n, string parent)
    {
        if (string.IsNullOrWhiteSpace(parent)) { n.Parent = null; return null; }
        if (a.Find(parent) is not { } p) return $"el contenedor '{parent}' no existe.";
        if (!ServiceCatalog.CanContain(p.Service, n.Service)) return $"{n.Service} no puede estar dentro de {p.Service}. Contenedores válidos: {ValidParents(n.Service)}.";
        for (var x = p; x is not null; x = a.Find(x.Parent)) if (x == n) return "crearía un ciclo.";
        n.Parent = parent;
        return null;
    }

    private static string ValidParents(string service)
    {
        var ok = ServiceCatalog.All.Where(s => s.IsContainer && ServiceCatalog.CanContain(s.Id, service)).Select(s => s.Id).ToList();
        return ok.Count == 0 ? "ninguno (déjalo vacío)" : string.Join(", ", ok);
    }

    private static string? SetMeta(ArchMetadata m, SetOp op)
    {
        double? D() => double.TryParse(op.Value, System.Globalization.CultureInfo.InvariantCulture, out var d) && d >= 0 ? d : null;
        switch (op.Key)
        {
            case "name": case "description": m.Description = op.Value; return null;
            case "primaryRegion": m.PrimaryRegion = op.Value; return null;
            case "secondaryRegion": m.SecondaryRegion = op.Value; return null;
            case "criticality" when op.Value is "low" or "medium" or "high" or "missionCritical": m.Criticality = op.Value; return null;
            case "dataClassification" when op.Value is "public" or "internal" or "confidential" or "restricted": m.DataClassification = op.Value; return null;
            case "rtoHours" when D() is { } r: m.RtoHours = r; return null;
            case "rpoHours" when D() is { } r: m.RpoHours = r; return null;
            default: return $"set meta.{op.Key}: propiedad o valor no válido.";
        }
    }

    public static string? Invalid(PropDef? def, string key, string value)
    {
        if (def is null) return $"la propiedad '{key}' no existe.";
        var ok = def.Type switch
        {
            PropType.Bool => value is "true" or "false",
            PropType.Enum => def.Options!.Contains(value),
            PropType.Int => int.TryParse(value, out var i) && i >= 0,
            PropType.Cidr => Cidr.TryParse(value, out _),
            PropType.CidrList => Cidr.TryParseList(value, out _),
            PropType.Lines => key switch
            {
                "rules" when def.Label == "Reglas" && value.Contains("bound", StringComparison.OrdinalIgnoreCase) => RuleText.Nsg(value).Errors.Count == 0,
                "rules" => RuleText.Firewall(value).Errors.Count == 0,
                "routes" => RuleText.Routes(value).Errors.Count == 0,
                _ => true,
            },
            _ => value.Length <= 500,
        };
        return ok ? null : $"'{value}' no es válido para '{key}'{(def.Options is null ? def.Help is null ? "." : $" ({def.Help})." : $". Opciones: {string.Join(", ", def.Options)}.")}";
    }

    /// <summary>El código, no el modelo, reparte direcciones a VNets y subnets que no las tengan.</summary>
    private static void AssignAddresses(Architecture a, HashSet<string> changed, HashSet<string> added)
    {
        var ix = new ArchIndex(a);
        var used = a.Nodes.Where(n => n.Service is "vnet").SelectMany(ix.AddressSpace)
            .Concat(a.Nodes.Where(n => n.Service == "onPremises").SelectMany(n => Cidr.TryParseList(n.Get("cidr"), out var l) ? l : [])).ToList();
        foreach (var v in a.Nodes.Where(n => n.Service == "vnet" && added.Contains(n.Id) && n.Get("addressSpace") is null))
            if (Cidr.FirstFree([Cidr.P("10.0.0.0/8")], used, 16) is { } c) { v.Props["addressSpace"] = c.ToString(); used.Add(c); }
        foreach (var s in a.Nodes.Where(n => n.Service == "subnet" && added.Contains(n.Id) && n.Get("prefix") is null))
        {
            if (a.Find(s.Parent) is not { Service: "vnet" } v) continue;
            var taken = a.Nodes.Where(n => n.Parent == v.Id && n.Service == "subnet").Select(n => Cidr.TryParse(n.Get("prefix"), out var c) ? c : (Cidr?)null).OfType<Cidr>().ToList();
            var small = s.Name is "AzureFirewallSubnet" or "AzureBastionSubnet" or "GatewaySubnet";
            if (Cidr.FirstFree(ix.AddressSpace(v), taken, small ? 26 : 24) is { } p) s.Props["prefix"] = p.ToString();
        }
    }
}

/// <summary>Extremos admitidos por cada tipo de conexión.</summary>
public static class LinkRules
{
    public static string? Error(LinkKind kind, Node from, Node to)
    {
        var (f, t) = (from.Service, to.Service);
        bool Either(string s) => f == s || t == s;
        var container = ServiceCatalog.Find(f)?.IsContainer == true && f != "foundryAccount" || ServiceCatalog.Find(t)?.IsContainer == true && t != "foundryAccount";
        return kind switch
        {
            LinkKind.Peering => f == "vnet" && t == "vnet" ? null : "el peering une dos VNets.",
            LinkKind.VnetIntegration => t == "subnet" && ServiceCatalog.Find(f)?.CanIntegrate == true ? null : "va de un servicio con integración de VNet a una subnet.",
            LinkKind.PrivateEndpoint => f == "privateEndpoint" && ServiceCatalog.Find(t) is { PrivateDnsZones.Length: > 0 } ? null : "va de un private endpoint a un servicio compatible con Private Link.",
            LinkKind.DnsLink => Either("privateDnsZone") && (Either("vnet") || Either("privateEndpoint")) ? null : "une una zona DNS privada con una VNet o con un private endpoint.",
            LinkKind.Traffic => container ? "el tráfico va entre recursos, no entre contenedores." : null,
            LinkKind.AgentTool => f == "agentService" ? null : "sale de un agente.",
            LinkKind.Diagnostics => t is "logAnalytics" or "appInsights" or "storage" or "eventHubs" ? null : "termina en Log Analytics, Application Insights, Storage o Event Hubs.",
            LinkKind.Association => f is "nsg" or "routeTable" or "natGateway" ? t == "subnet" ? null : $"{f} se asocia a una subnet."
                : f == "ddosProtection" ? t == "vnet" ? null : "DDoS Protection se asocia a una VNet." : null,
            _ => null,
        };
    }

    /// <summary>Tipos posibles, con el más probable primero.</summary>
    public static List<LinkKind> Suggest(Node from, Node to)
    {
        var order = new[] { LinkKind.PrivateEndpoint, LinkKind.DnsLink, LinkKind.Peering, LinkKind.VnetIntegration, LinkKind.Diagnostics, LinkKind.AgentTool, LinkKind.Traffic, LinkKind.Rbac, LinkKind.Association };
        var ok = order.Where(k => Error(k, from, to) is null).ToList();
        if (from.Service is "nsg" or "routeTable" or "natGateway" or "ddosProtection" or "managedIdentity" || to.Service == "managedIdentity") ok = [.. ok.OrderBy(k => k != LinkKind.Association)];
        if (from.Service == "managedIdentity" && to.Service is not ("vm" or "appService")) ok = [.. ok.OrderBy(k => k != LinkKind.Rbac)];
        return ok;
    }
}
