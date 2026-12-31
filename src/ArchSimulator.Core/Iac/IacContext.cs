using System.Globalization;
using System.Text;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Iac;

/// <summary>Lo que comparten los emisores: nombres, grupos, parámetros, referencias y lo que queda pendiente.</summary>
internal sealed class IacContext
{
    private readonly Dictionary<string, string> _symbols = [];
    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IacParam> _params = [];
    private readonly Dictionary<string, string> _original = [];
    private readonly HashSet<(string Node, string Key)> _read = [];
    private readonly HashSet<(string Node, string Key)> _ignored = [];
    private readonly HashSet<string> _doneLinks = [];
    private readonly Dictionary<string, object> _names = [];
    private readonly HashSet<string> _usedNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Group> _groupOf = [];
    private readonly Dictionary<string, Resource> _bySymbol = [];
    private readonly Architecture _source;

    public IacOptions Options { get; }
    public bool Bicep => Options.Format == IacFormat.Bicep;
    public ArchIndex Ix { get; }
    public Architecture Arch => Ix.Arch;
    public List<Resource> Resources { get; } = [];
    public List<IacNote> Notes { get; } = [];
    public List<Sub> Subs { get; } = [];
    public List<Group> Groups { get; } = [];
    public int GroupCount => Options.SingleGroup ? 0 : Groups.Count;

    public IacContext(Architecture arch, IacOptions options)
    {
        Options = options;
        _source = arch;
        Ix = new(ExpandVms(arch.Clone()));
        foreach (var n in Arch.Nodes)
            _symbols[n.Id] = Unique(Identifier(n.Name) is var s && s.Contains('_') ? s : $"{s}_{Identifier(n.Service)}");
        BuildGroups();
    }

    // ---- Preparación

    /// <summary>Una VM con varias instancias son varias máquinas: se copia con sus conexiones.</summary>
    private Architecture ExpandVms(Architecture a)
    {
        foreach (var vm in a.Nodes.Where(n => n.Service == "vm").ToList())
        {
            if (!int.TryParse(vm.Get("instances"), out var count) || count < 2)
                continue;
            if (count > 20)
            {
                Note(IacNoteKind.Partial, vm, $"Se genera una máquina de las {count} declaradas. Para tantas usa un VM Scale Set.");
                continue;
            }
            var zones = int.TryParse(vm.Get("zones"), out var z) ? Math.Clamp(z, 1, 3) : 0;
            var at = a.Nodes.IndexOf(vm);
            for (var i = 2; i <= count; i++)
            {
                var copy = new Node
                {
                    Id = $"{vm.Id}\u0001{i}",
                    Service = "vm",
                    Name = $"{vm.Name}-{i}",
                    Parent = vm.Parent,
                    Scope = vm.Scope,
                    Props = new(vm.Props),
                };
                copy.Props.Remove("ip");
                if (zones > 0)
                    copy.Props["\u0001zone"] = ((i - 1) % zones + 1).ToString(CultureInfo.InvariantCulture);
                _original[copy.Id] = vm.Id;
                a.Nodes.Insert(at + i - 1, copy);
                foreach (var l in a.Links.Where(l => l.From == vm.Id || l.To == vm.Id).ToList())
                    a.Links.Add(
                        new Link
                        {
                            Id = $"{l.Id}\u0001{i}",
                            Kind = l.Kind,
                            From = l.From == vm.Id ? copy.Id : l.From,
                            To = l.To == vm.Id ? copy.Id : l.To,
                            Props = l.Props,
                        }
                    );
            }
            vm.Name += "-1";
        }
        return a;
    }

    private void BuildGroups()
    {
        AssignGroups();
        // Una subnet siempre vive en el grupo de su VNet.
        foreach (var n in Ix.Of("subnet"))
            if (Ix.Vnet(n) is { } vnet)
                _groupOf[n.Id] = _groupOf[vnet.Id];
    }

    private void AssignGroups()
    {
        var subNodes = Ix.Of("subscription").ToList();
        if (Options.SingleGroup || subNodes.Count == 0)
            Subs.Add(new("suscripcion", "la suscripción de destino", true));
        else
            // La primera que aloje recursos es la de despliegue.
            foreach (var s in subNodes.OrderByDescending(s => Ix.Of("resourceGroup").Any(g => Ix.Governance(g, "subscription") == s)))
                Subs.Add(new(_symbols[s.Id], s.Name, Subs.Count == 0));

        if (Options.SingleGroup)
        {
            var only = new Group("destino", "", Subs[0], Location(Arch.Meta.PrimaryRegion), null);
            Groups.Add(only);
            foreach (var n in Arch.Nodes)
                _groupOf[n.Id] = only;
            return;
        }
        var byNode = new Dictionary<string, Group>();
        foreach (var g in Ix.Of("resourceGroup"))
        {
            var sub = Ix.Governance(g, "subscription") is { } s ? Subs.First(x => x.Symbol == _symbols[s.Id]) : Subs[0];
            Ignore(g, "region");
            var name = Clean(g, g.Name, 90, "_.-", sub.Symbol + "/rg");
            Groups.Add(byNode[g.Id] = new(_symbols[g.Id], name, sub, Location(Ix.Region(g)), g) { Tags = Tags(g) });
        }
        foreach (var n in Arch.Nodes)
            if (Ix.Governance(n, "resourceGroup") is { } g)
                _groupOf[n.Id] = byNode[g.Id];
        // Lo que no tiene grupo va al del elemento con el que se relaciona.
        for (var again = true; again; )
        {
            again = false;
            foreach (var n in Arch.Nodes.Where(n => !_groupOf.ContainsKey(n.Id) && Emitters.InGroup(n.Service)))
                if (Ix.LinksOf(n).Select(l => l.From == n.Id ? l.To : l.From).FirstOrDefault(o => _groupOf.ContainsKey(o) && o != n.Id) is { } near)
                {
                    _groupOf[n.Id] = _groupOf[near];
                    Moved(n);
                    again = true;
                }
        }
        var rest = Arch.Nodes.Where(n => !_groupOf.ContainsKey(n.Id) && Emitters.InGroup(n.Service)).ToList();
        if (rest.Count == 0)
            return;
        if (Groups.Count == 0)
        {
            var stem = Slug(Arch.Name, "_.-");
            Groups.Add(
                new(Unique("rg_principal"), "rg-" + (stem.Length > 80 ? stem[..80] : stem).Trim('-', '.'), Subs[0], Location(Arch.Meta.PrimaryRegion), null)
            );
        }
        foreach (var n in rest)
        {
            _groupOf[n.Id] = Groups[0];
            Moved(n);
        }
        void Moved(Node n) => Note(IacNoteKind.Changed, n, $"No está en ningún resource group. Se crea en «{_groupOf[n.Id].Name}».");
    }

    private Obj? Tags(Node g)
    {
        if (Get(g, "tags") is not { } text)
            return null;
        var o = new Obj();
        foreach (var t in text.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (
                t.Split('=', 2, StringSplitOptions.TrimEntries) is [{ Length: > 0 } k, var v]
                && o.All(x => !k.Equals((string)x.Key, StringComparison.OrdinalIgnoreCase))
            )
                o.Add(k, v);
            else
                Note(IacNoteKind.Partial, g, $"La etiqueta «{t}» no tiene la forma nombre=valor.");
        return o.IsEmpty ? null : o;
    }

    // ---- Nombres

    private static string Plain(string s)
    {
        var b = new StringBuilder();
        foreach (var ch in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                b.Append(ch);
        return b.ToString();
    }

    private static string Slug(string s, string extra)
    {
        var b = new StringBuilder();
        foreach (var ch in Plain(s))
            if (char.IsAsciiLetterOrDigit(ch) || extra.Contains(ch))
                b.Append(ch);
            else if (extra.Contains('-') && b.Length > 0 && b[^1] != '-')
                b.Append('-');
        return b.ToString().Trim('-', '.');
    }

    private static string Identifier(string s)
    {
        var id = string.Join(
            '_',
            Plain(s)
                .ToLowerInvariant()
                .Split([.. Plain(s).ToLowerInvariant().Where(c => !char.IsAsciiLetterOrDigit(c)).Distinct()], StringSplitOptions.RemoveEmptyEntries)
        );
        if (id.Length == 0 || char.IsAsciiDigit(id[0]))
            id = "r_" + id;
        return id.Length > 50 ? id[..50].Trim('_') : id.Trim('_');
    }

    private string Unique(string s)
    {
        var id = s;
        for (var i = 2; !_used.Add(id); i++)
            id = $"{s}_{i}";
        return id;
    }

    /// <summary>Símbolo del recurso principal de un elemento o de una de sus piezas (IP pública, plan...).</summary>
    public string Sym(Node n, string? part = null)
    {
        if (part is null)
            return _symbols[n.Id];
        var key = $"{n.Id}\u0001{part}";
        return _symbols.TryGetValue(key, out var s) ? s : _symbols[key] = Unique($"{_symbols[n.Id]}_{part}");
    }

    public string LinkSym(Link l, string part)
    {
        var key = $"link\u0001{l.Id}\u0001{part}";
        return _symbols.TryGetValue(key, out var s) ? s : _symbols[key] = Unique($"{Sym(Ix.Node(l.From)!)}_{part}_{Sym(Ix.Node(l.To)!)}");
    }

    private string Clean(Node n, string wanted, int max, string extra, string space, bool lower = false)
    {
        var s = Slug(lower ? wanted.ToLowerInvariant() : wanted, extra);
        if (s.Length > max)
            s = s[..max].TrimEnd('-', '.', '_');
        if (s.Length == 0)
            s = n.Service.ToLowerInvariant();
        var unique = s;
        for (var i = 2; !_usedNames.Add($"{space}/{unique}"); i++)
        {
            var tail = i.ToString(CultureInfo.InvariantCulture);
            unique = (s.Length + tail.Length > max ? s[..(max - tail.Length)] : s) + tail;
        }
        if (unique != wanted)
            Note(IacNoteKind.Changed, n, $"En Azure se llama «{unique}»: el nombre del diagrama no cumple los límites del servicio o está repetido.");
        return unique;
    }

    /// <summary>Límites de nombre: longitud, signos admitidos, minúsculas y si debe ser único en todo Azure.</summary>
    private static (int Min, int Max, string Extra, bool Lower, bool Global) NameRule(string service) =>
        service switch
        {
            "storage" or "azureFiles" or "batch" => (3, 24, "", true, true),
            "dataExplorer" => (4, 22, "", true, true),
            "fabric" => (3, 63, "", true, true),
            "keyVault" => (3, 24, "-", false, true),
            "acr" => (5, 50, "", false, true),
            "vm" => (1, 64, "-", false, false),
            "sqlDatabase" or "sqlManagedInstance" or "postgres" or "mysql" or "redis" => (3, 60, "-", true, true),
            "cosmosDb" => (3, 44, "-", true, true),
            "appService" or "functionApp" or "logicApp" => (2, 60, "-", false, true),
            "staticWebApp" => (1, 40, "-", false, false),
            "containerApps" or "containerApp" => (2, 32, "-", true, false),
            "containerInstance" => (1, 63, "-", true, false),
            "databricks" => (3, 64, "-_", false, false),
            "dataFactory" or "signalR" or "webPubSub" or "trafficManager" => (3, 63, "-", false, true),
            "iotHub" => (3, 50, "-", false, true),
            "netAppFiles" => (1, 64, "-_", false, false),
            "apim" or "aiGateway" or "appConfig" or "eventGrid" => (3, 50, "-", false, true),
            "serviceBus" or "eventHubs" => (6, 50, "-", false, true),
            "aiSearch" => (2, 60, "-", true, true),
            "foundryAccount" or "contentSafety" => (2, 64, "-", true, true),
            "frontDoor" => (1, 46, "-", false, true),
            "foundryProject" => (2, 64, "-", false, false),
            "foundryModel" => (2, 64, "-_.", false, false),
            "aks" => (1, 63, "-_", false, false),
            "recoveryVault" => (2, 50, "-", false, false),
            "logAnalytics" => (4, 63, "-", false, false),
            "vnet" => (2, 64, "-_.", false, false),
            _ => (1, 80, "-_.", false, false),
        };

    private const int SuffixLength = 4;

    /// <summary>Nombre en Azure. Los que deben ser únicos en todo Azure admiten un sufijo.</summary>
    public object Name(Node n)
    {
        if (_names.TryGetValue(n.Id, out var known))
            return known;
        var (min, max, extra, lower, global) = NameRule(n.Service);
        var space = n.Service == "subnet" ? Ix.Vnet(n)?.Id ?? "" : $"{(global ? "" : GroupOf(n).Symbol)}/{n.Service}";
        var text = Clean(n, n.Name, global ? max - SuffixLength : max, extra, space, lower);
        if (text.Length < min)
            Note(IacNoteKind.Partial, n, $"El nombre «{text}» es demasiado corto: Azure exige al menos {min} caracteres.");
        return _names[n.Id] = global ? Cat(text, Suffix()) : text;
    }

    /// <summary>Nombre de una pieza del elemento, con el mismo punto de partida que el suyo.</summary>
    public object Name(Node n, string prefix, int max = 80)
    {
        var stem = Name(n) is string s ? s : Slug(n.Name, "-_.");
        var name = $"{prefix}-{stem}";
        return name.Length > max ? name[..max].TrimEnd('-', '_', '.') : name;
    }

    private Expr Suffix() =>
        Param(
            new("sufijo", $"Texto que se añade a los nombres que deben ser únicos en todo Azure. Hasta {SuffixLength} letras minúsculas o números.")
            {
                Default = "",
            }
        );

    // ---- Grupos y regiones

    public Group GroupOf(Node n) => _groupOf[n.Id];

    private object Location(string? region)
    {
        var primary = RegionCatalog.Code(Arch.Meta.PrimaryRegion);
        region = RegionCatalog.Code(region);
        if (region is not null && region != primary)
            return region;
        return Param(new("location", "Región principal.") { Default = primary });
    }

    public object Loc(Node n)
    {
        Ignore(n, "region");
        return Ix.Region(n) is { } r ? Location(r) : GroupOf(n).Location;
    }

    // ---- Propiedades del diagrama

    public string? Get(Node n, string key)
    {
        _read.Add((n.Id, key));
        return n.Get(key);
    }

    /// <summary>Dato informativo: no corresponde a ninguna configuración de Azure y no hay nada que avisar.</summary>
    public void Ignore(Node n, params string[] keys)
    {
        foreach (var k in keys)
            _ignored.Add((n.Id, k));
    }

    public object NeedInt(Node n, string key, string description) => Int(n, key) is { } i ? i : Number(n, key, description);

    public Expr Number(Node n, string part, string description)
    {
        var e = NodeParam(n, part, description);
        _params[e.Params[0]] = _params[e.Params[0]] with { Number = true };
        return e;
    }

    public Expr Secret(Node n, string part, string description)
    {
        var e = NodeParam(n, part, description);
        _params[e.Params[0]] = _params[e.Params[0]] with { Secure = true };
        return e;
    }

    public bool? Flag(Node n, string key) => Get(n, key) is { } v ? v == "true" : null;

    public int? Int(Node n, string key)
    {
        if (Get(n, key) is not { } t)
            return null;
        if (int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var i))
            return i;
        Note(IacNoteKind.Partial, n, $"{Label(n, key)}: «{t}» no es un número.");
        return null;
    }

    public string[]? Zones(Node n, string key = "zoneRedundant") =>
        key == "zoneRedundant"
            ? Flag(n, key) == true
                ? ["1", "2", "3"]
                : null
            : Int(n, key) is > 0 and var z
                ? [.. Enumerable.Range(1, Math.Min(z, 3)).Select(i => i.ToString(CultureInfo.InvariantCulture))]
                : null;

    public string Label(Node n, string key) => Ix.Def(n)?.Prop(key)?.Label ?? key;

    /// <summary>Valor declarado o, si falta, un parámetro obligatorio.</summary>
    public object Need(Node n, string key, string description, params string[] allowed)
    {
        if (Get(n, key) is not { } v)
            return NodeParam(n, key, description, allowed);
        if (allowed.Length == 0 || allowed.Contains(v))
            return v;
        // Un archivo importado puede traer cualquier texto.
        Note(IacNoteKind.Partial, n, $"{Label(n, key)}: «{v}» no es un valor admitido, así que pasa a ser un dato que debes dar.");
        return NodeParam(n, key, description, allowed);
    }

    public Expr NodeParam(Node n, string part, string description, params string[] allowed)
    {
        var origin = _original.GetValueOrDefault(n.Id, n.Id);
        return Param(
            new($"{_symbols[origin]}_{Snake(part)}", $"{_source.Find(origin)?.Name ?? n.Name}: {description}") { ElementId = origin, Allowed = allowed }
        );
    }

    private static string Snake(string s) => string.Concat(s.Select(c => char.IsAsciiLetterUpper(c) ? $"_{char.ToLowerInvariant(c)}" : c.ToString()));

    public Expr Param(IacParam p)
    {
        _params.TryAdd(p.Name, p);
        return new(Bicep ? p.Name : $"var.{p.Name}", [], [p.Name]);
    }

    public IacParam ParamInfo(string name) => _params[name];

    public List<IacParam> UsedParams()
    {
        var used = Resources
            .SelectMany(r => V.Walk(r.Name).Concat(V.Walk(r.Body)))
            .Concat(Options.SingleGroup ? [] : Groups.SelectMany(g => V.Walk(g.Location)))
            .SelectMany(e => e.Params)
            .ToHashSet();
        foreach (var s in Subs.Where(s => !Bicep || !s.Primary))
            used.Add(SubscriptionParam(s));
        if (Options.SingleGroup && !Bicep)
            used.Add(Param(new("resource_group_name", "Resource group de la prueba.")).Params[0]);
        return [.. _params.Values.Where(p => used.Contains(p.Name)).OrderBy(p => !p.Required).ThenBy(p => p.Name, StringComparer.Ordinal)];
    }

    public string SubscriptionParam(Sub s)
    {
        Param(new(s.IdParam, $"Identificador de {(s.Label.StartsWith("la ", StringComparison.Ordinal) ? s.Label : $"la suscripción «{s.Label}»")}."));
        return s.IdParam;
    }

    // ---- Expresiones

    private static string Mark(string symbol) => $"\u0001{symbol}\u0002";

    /// <summary>¿Se ha generado? Los emisores se ejecutan en orden de dependencia.</summary>
    public bool Has(Node? n) => n is not null && (n.Service == "subnet" ? Has(Ix.Vnet(n)) : _bySymbol.ContainsKey(Sym(n)));

    public bool Exists(string symbol) => _bySymbol.ContainsKey(symbol);

    public Resource Find(string symbol) => _bySymbol[symbol];

    /// <summary>Atributo de un recurso ya generado.</summary>
    public Expr P(string symbol, string bicep, string terraform) => new($"{Mark(symbol)}.{(Bicep ? bicep : terraform)}", [symbol], []);

    public Expr Id(string symbol) => P(symbol, "id", "id");

    public Expr Id(Node n) => n.Service == "subnet" && Bicep ? Cat(Id(Sym(Ix.Vnet(n)!)), "/subnets/", Name(n)) : Id(Sym(n));

    /// <summary>Texto con partes literales y expresiones.</summary>
    public Expr Cat(params object[] parts)
    {
        var body = string.Concat(parts.Select(p => p is Expr e ? e.Inner ?? $"${{{e.Code}}}" : Escape((string)p)));
        var ex = parts.OfType<Expr>().ToList();
        return new(Bicep ? $"'{body}'" : $"\"{body}\"", [.. ex.SelectMany(e => e.Refs)], [.. ex.SelectMany(e => e.Params)]) { Inner = body };
    }

    public Expr Call(string function, params object[] args)
    {
        var ex = args.OfType<Expr>().ToList();
        return new(
            $"{function}({string.Join(", ", args.Select(a => a is Expr e ? e.Code : a is string s ? Quote(s) : Convert.ToString(a, CultureInfo.InvariantCulture)))})",
            [.. ex.SelectMany(e => e.Refs)],
            [.. ex.SelectMany(e => e.Params)]
        );
    }

    public static Expr Raw(string code) => new(code, [], []);

    public string Quote(string s) => Bicep ? $"'{Escape(s)}'" : $"\"{Escape(s)}\"";

    /// <summary>El texto del usuario no puede cerrar la cadena ni abrir una interpolación.</summary>
    private string Escape(string s)
    {
        var b = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            var interpolates = i + 1 < s.Length && s[i + 1] == '{';
            b.Append(
                ch switch
                {
                    '\\' => "\\\\",
                    '\n' => "\\n",
                    '\r' => "\\r",
                    '\t' => "\\t",
                    '\'' when Bicep => "\\'",
                    '"' when !Bicep => "\\\"",
                    '$' when interpolates => Bicep ? "\\$" : "$$",
                    '%' when interpolates && !Bicep => "%%",
                    _ when char.IsControl(ch) || ch is '\u2028' or '\u2029' => Bicep ? $"\\u{{{(int)ch:x}}}" : $"\\u{(int)ch:x4}",
                    _ => ch.ToString(),
                }
            );
        }
        return b.ToString();
    }

    // ---- Recursos

    public void Add(Resource r)
    {
        Resources.Add(r);
        _bySymbol[r.Symbol] = r;
    }

    /// <summary>Recurso de Bicep en el grupo del elemento.</summary>
    public string Arm(
        Node n,
        string? part,
        string type,
        object? name,
        Obj body,
        string? parent = null,
        string? scope = null,
        bool relation = false,
        string[]? after = null
    ) => ArmAs(n, part is null ? Sym(n) : Sym(n, part), type, name, body, parent, scope, relation, after);

    public string ArmAs(Node home, string symbol, string type, object? name, Obj body, string? parent, string? scope, bool relation, string[]? after)
    {
        var g = GroupOf(home);
        Add(
            new(symbol, type, name, body)
            {
                Group = g,
                Sub = g.Sub,
                Parent = parent,
                Scope = scope,
                Relation = relation,
                DependsOn = after ?? [],
            }
        );
        return symbol;
    }

    /// <summary>Recurso de Terraform.</summary>
    public string Tf(Node n, string? part, string type, Obj body, bool relation = false, string[]? after = null) =>
        TfAs(n, part is null ? Sym(n) : Sym(n, part), type, body, relation, after);

    public string TfAs(Node home, string symbol, string type, Obj body, bool relation, string[]? after)
    {
        var g = GroupOf(home);
        Add(
            new(symbol, type, null, body)
            {
                Group = g,
                Sub = g.Sub,
                Family = relation ? "relaciones" : FamilyOf(home),
                DependsOn = after ?? [],
            }
        );
        return symbol;
    }

    private string FamilyOf(Node n) =>
        Ix.Def(n)!.Category switch
        {
            Category.Red or Category.Contenedor => "red",
            Category.Computo => "computo",
            Category.Datos or Category.Analitica => "datos",
            Category.Integracion => "integracion",
            Category.IA => "ia",
            Category.Identidad => "identidad",
            _ => "operacion",
        };

    /// <summary>Nombre, grupo y región: lo que abre casi todos los recursos de AzureRM.</summary>
    public Obj Base(Node n, object? name = null, bool location = true)
    {
        var o = V.O(("name", name ?? Name(n)), ("resource_group_name", GroupName(GroupOf(n))));
        return location ? o.Add("location", Loc(n)) : o;
    }

    public Expr GroupName(Group g) => Options.SingleGroup ? Raw("data.azurerm_resource_group.destino.name") : Raw($"azurerm_resource_group.{g.Symbol}.name");

    public Expr GroupId(Group g) => Options.SingleGroup ? Raw("data.azurerm_resource_group.destino.id") : Raw($"azurerm_resource_group.{g.Symbol}.id");

    // ---- Pendientes

    public void Note(IacNoteKind kind, Node? n, string text)
    {
        var id = n is null ? null : _original.GetValueOrDefault(n.Id, n.Id);
        var note = new IacNote(kind, id, _source.Find(id)?.Name ?? n?.Name ?? "", text);
        if (!Notes.Contains(note))
            Notes.Add(note);
    }

    public void Partial(Node n, string text) => Note(IacNoteKind.Partial, n, text);

    public void Done(Link l) => _doneLinks.Add(l.Id);

    public bool IsDone(Link l) => _doneLinks.Contains(l.Id);

    /// <summary>Lo declarado que ningún emisor ha leído no está en el código: hay que decirlo.</summary>
    public void Leftovers()
    {
        foreach (var n in Arch.Nodes.Where(n => Emitters.Skipped(n.Service) is null && (Has(n) || Groups.Any(g => g.Node == n))))
        {
            var def = Ix.Def(n)!;
            var lost = def
                .Props.Where(p =>
                    n.Get(p.Key) is not null and not "false" and not "none" and not "off" && !_read.Contains((n.Id, p.Key)) && !_ignored.Contains((n.Id, p.Key))
                )
                .ToList();
            if (lost.Count > 0)
                Partial(n, $"Declarado en el diagrama y sin generar: {string.Join(", ", lost.Select(p => p.Label))}.");
            var empty = def.Props.Where(p => n.Get(p.Key) is null && _read.Contains((n.Id, p.Key)) && !HasParam(n, p.Key)).ToList();
            if (empty.Count > 0)
                Note(IacNoteKind.Undeclared, n, string.Join(", ", empty.Select(p => p.Label)) + ".");
        }
        foreach (var l in Arch.Links.Where(l => l.Kind is not (LinkKind.Traffic or LinkKind.AgentTool) && !IsDone(l)))
            if (Ix.Node(l.From) is { } from && Ix.Node(l.To) is { } to)
                Partial(from, $"{ServiceCatalog.Links[l.Kind].Label} con «{to.Name}»: sin generar.");
    }

    private bool HasParam(Node n, string key) => _params.ContainsKey($"{_symbols[_original.GetValueOrDefault(n.Id, n.Id)]}_{Snake(key)}");

    // ---- Consultas compartidas

    private static string Address(Cidr c) => c.Prefix == 32 ? Cidr.Ip(c.Base) : c.ToString();

    /// <summary>Redes permitidas: subnets por un lado y direcciones públicas por otro.</summary>
    public (List<Node> Subnets, List<object> Ips) Allowed(Node n)
    {
        var subnets = new List<Node>();
        var ips = new List<object>();
        foreach (var t in (Get(n, "allowedNetworks") ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Cidr.TryParse(t, out var c))
                ips.Add(Address(c));
            else if (Arch.Nodes.FirstOrDefault(x => x.Name.Equals(t, StringComparison.OrdinalIgnoreCase) || x.Id == t) is { } x)
            {
                if (x.Service == "subnet" && Has(Ix.Vnet(x)))
                    subnets.Add(x);
                else if (_bySymbol.ContainsKey(Sym(x, "pip")))
                    ips.Add(P(Sym(x, "pip"), "properties.ipAddress", "ip_address"));
                else
                    Partial(n, $"Redes permitidas: «{t}» no tiene una subnet ni una IP pública que autorizar.");
            }
            else
                Partial(n, $"Redes permitidas: no se reconoce «{t}».");
        return (subnets, ips);
    }
}
