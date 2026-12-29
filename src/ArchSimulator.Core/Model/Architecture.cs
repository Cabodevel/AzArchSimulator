using System.Text.Json;
using System.Text.Json.Serialization;

namespace ArchSimulator.Core.Model;

/// <summary>Documento completo de una arquitectura. Un dato que no figura en Props es "no declarado", nunca "correcto".</summary>
public sealed class Architecture
{
    public const int CurrentSchema = 1;
    public int SchemaVersion { get; set; } = CurrentSchema;
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Name { get; set; } = "Arquitectura sin título";
    public ArchMetadata Meta { get; set; } = new();
    public List<Node> Nodes { get; set; } = [];
    public List<Link> Links { get; set; } = [];
    public List<Exemption> Exemptions { get; set; } = [];
    /// <summary>Notas y dibujos explicativos. Aparte de los nodos: no se validan.</summary>
    public List<Annotation> Annotations { get; set; } = [];

    public Node? Find(string? id) => id is null ? null : Nodes.FirstOrDefault(n => n.Id == id);
    public Architecture Clone() => ArchJson.Deserialize(ArchJson.Serialize(this));

    public string NewId(string stem)
    {
        var used = Nodes.Select(n => n.Id).Concat(Links.Select(l => l.Id)).Concat(Annotations.Select(n => n.Id)).ToHashSet();
        for (var i = 1; ; i++)
            if (!used.Contains($"{stem}-{i}")) return $"{stem}-{i}";
    }

    /// <summary>Elimina el elemento; los hijos de un contenedor pasan a su padre.</summary>
    public void Remove(string id)
    {
        if (Find(id) is { } node)
        {
            foreach (var n in Nodes)
            {
                if (n.Parent == id) n.Parent = node.Parent;
                if (n.Scope == id) n.Scope = null;
            }
            Nodes.Remove(node);
            Links.RemoveAll(l => l.From == id || l.To == id);
            foreach (var n in Annotations)
            {
                if (n.Start?.Target == id) n.Start = new(n.Start.X, n.Start.Y);
                if (n.End?.Target == id) n.End = new(n.End.X, n.End.Y);
            }
        }
        Links.RemoveAll(l => l.Id == id);
        Annotations.RemoveAll(n => n.Id == id);
    }
}

public sealed class ArchMetadata
{
    public string? Description { get; set; }
    public string? PrimaryRegion { get; set; }
    public string? SecondaryRegion { get; set; }
    /// <summary>low | medium | high | missionCritical</summary>
    public string? Criticality { get; set; }
    /// <summary>public | internal | confidential | restricted</summary>
    public string? DataClassification { get; set; }
    public double? RtoHours { get; set; }
    public double? RpoHours { get; set; }
}

public sealed class Node
{
    public string Id { get; set; } = "";
    public string Service { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Contenedor visual y de red.</summary>
    public string? Parent { get; set; }
    /// <summary>Ámbito de gobierno (resource group o suscripción) cuando no coincide con el contenedor visual.</summary>
    public string? Scope { get; set; }
    public Dictionary<string, string> Props { get; set; } = [];
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    /// <summary>Formato del texto. Nulo: el predeterminado.</summary>
    public TextStyle? Text { get; set; }
    /// <summary>Cita del documento del que salió, si se importó.</summary>
    public string? Source { get; set; }
    public string? Get(string key) => Props.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
}

public sealed record TextStyle
{
    public const double DefaultSize = 12, MinSize = 8, MaxSize = 28;
    /// <summary>Texto sobre las líneas cuando el usuario no lo cambia.</summary>
    public static readonly TextStyle LinkDefault = new() { Size = 11, Bold = false };
    public double Size { get; init; } = DefaultSize;
    public bool Bold { get; init; } = true;
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    /// <summary>#rrggbb, o nulo para el color predeterminado.</summary>
    public string? Color { get; init; }

    /// <summary>Un archivo importado no puede introducir CSS ni tamaños que rompan el lienzo.</summary>
    public TextStyle Clean() => this with
    {
        Size = double.IsFinite(Size) ? Math.Clamp(Size, MinSize, MaxSize) : DefaultSize,
        Color = Hex(Color),
    };

    public static string? Hex(string? c) => c is { Length: 7 } && c[0] == '#' && c.Skip(1).All(char.IsAsciiHexDigit) ? c : null;
}

public enum LinkKind { Traffic, Peering, VnetIntegration, PrivateEndpoint, DnsLink, Rbac, Diagnostics, AgentTool, Association }

public sealed class Link
{
    public string Id { get; set; } = "";
    public LinkKind Kind { get; set; }
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public Dictionary<string, string> Props { get; set; } = [];
    /// <summary>Trazado elegido por el usuario. Nulo: automático.</summary>
    public LinkRoute? Route { get; set; }
    public const int MaxLabel = 200;
    /// <summary>Texto libre sobre la línea. En el dibujo sustituye al puerto.</summary>
    public string? Label { get; set; }
    /// <summary>Formato del texto sobre la línea. Nulo: el predeterminado.</summary>
    public TextStyle? Text { get; set; }
    public string? Get(string key) => Props.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
}

public enum LinkShape { Curve, Straight, Elbow }

/// <summary>Posición en el borde del elemento, de 0 a 1 en cada eje. Relativa: aguanta mover y redimensionar.</summary>
public sealed record LinkAnchor(double X, double Y);
public sealed record LinkBend(double X, double Y);

public sealed record LinkRoute
{
    public const int MaxBends = 40;
    public static readonly LinkRoute Default = new();
    public LinkShape Shape { get; init; }
    /// <summary>Nulo: el lado más cercano al otro extremo.</summary>
    public LinkAnchor? Start { get; init; }
    public LinkAnchor? End { get; init; }
    /// <summary>Puntos por los que pasa la línea, en coordenadas del diagrama.</summary>
    public IReadOnlyList<LinkBend> Bends { get; init; } = [];

    /// <summary>Corrige valores imposibles de un archivo importado. Devuelve nulo si equivale al trazado automático.</summary>
    public LinkRoute? Clean()
    {
        static LinkAnchor? Edge(LinkAnchor? a)
        {
            if (a is null || !double.IsFinite(a.X) || !double.IsFinite(a.Y)) return null;
            double x = Math.Clamp(a.X, 0, 1), y = Math.Clamp(a.Y, 0, 1);
            return x is 0 or 1 || y is 0 or 1 ? new(x, y) : null;
        }
        var r = this with
        {
            Shape = Enum.IsDefined(Shape) ? Shape : LinkShape.Curve, Start = Edge(Start), End = Edge(End),
            Bends = [.. (Bends ?? []).Where(b => b is not null && Math.Abs(b.X) < 1e6 && Math.Abs(b.Y) < 1e6).Take(MaxBends)],
        };
        return r is { Shape: LinkShape.Curve, Start: null, End: null, Bends.Count: 0 } ? null : r;
    }
}

public sealed class Exemption
{
    public string RuleId { get; set; } = "";
    /// <summary>Null: toda la arquitectura.</summary>
    public string? ElementId { get; set; }
    public string Justification { get; set; } = "";
    public string Owner { get; set; } = "";
    public DateOnly Expires { get; set; }
}

public static class ArchJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
    public static string Serialize(Architecture a) => JsonSerializer.Serialize(a, Options);

    public static Architecture Deserialize(string json)
    {
        var a = JsonSerializer.Deserialize<Architecture>(json, Options) ?? throw new JsonException("Documento vacío.");
        if (a.SchemaVersion > Architecture.CurrentSchema)
            throw new JsonException($"El archivo usa el formato {a.SchemaVersion}; esta versión admite hasta el {Architecture.CurrentSchema}.");
        if (a.Nodes.Any(n => string.IsNullOrEmpty(n.Id)) || a.Nodes.GroupBy(n => n.Id).Any(g => g.Count() > 1))
            throw new JsonException("El archivo contiene identificadores vacíos o repetidos.");
        var ids = a.Nodes.ToDictionary(n => n.Id);
        a.Links.RemoveAll(l => !ids.ContainsKey(l.From) || !ids.ContainsKey(l.To));
        foreach (var l in a.Links) { l.Route = l.Route?.Clean(); l.Text = l.Text?.Clean(); if (l.Label?.Length > Link.MaxLabel) l.Label = l.Label[..Link.MaxLabel]; }
        a.Annotations = [.. (a.Annotations ?? []).Where(n => n is not null && n.Clean(ids.ContainsKey)).Take(Annotation.MaxCount)];
        var used = ids.Keys.Concat(a.Links.Select(l => l.Id)).ToHashSet();
        foreach (var n in a.Annotations.Where(n => string.IsNullOrEmpty(n.Id) || !used.Add(n.Id))) { n.Id = Guid.NewGuid().ToString("n"); used.Add(n.Id); }
        foreach (var n in a.Nodes)
        {
            n.Text = n.Text?.Clean();
            if (n.Parent is not null && !ids.ContainsKey(n.Parent)) n.Parent = null;
            // un ciclo de contenedores colgaría cualquier recorrido
            var seen = new HashSet<string> { n.Id };
            for (var p = n.Parent; p is not null; p = ids[p].Parent)
                if (!ids.ContainsKey(p) || !seen.Add(p)) { n.Parent = null; break; }
        }
        return a;
    }
}
