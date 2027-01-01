using System.Text.Json;
using System.Text.Json.Serialization;

namespace ArchSimulator.Core.Model;

/// <summary>Documento completo de una arquitectura. Un dato que no figura en Props es "no declarado", nunca "correcto".</summary>
public sealed class Architecture : IJsonOnDeserialized
{
    public const int CurrentSchema = 1;

    /// <summary>Muy por encima de lo que se puede dibujar. Un servidor compartido no puede aceptar cualquier tamaño.</summary>
    public const int MaxNodes = 2000;

    /// <summary>Contenedores uno dentro de otro.</summary>
    public const int MaxDepth = 50;
    public int SchemaVersion { get; set; } = CurrentSchema;
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Name { get; set; } = "Arquitectura sin título";
    public ArchMetadata Meta { get; set; } = new();
    public List<Node> Nodes { get; set; } = [];
    public List<Link> Links { get; set; } = [];
    public List<Exemption> Exemptions { get; set; } = [];

    /// <summary>Qué tráfico debe llegar y cuál no. Se omite en el archivo si está vacío.</summary>
    public List<Requirement> Requirements { get; set; } = [];

    /// <summary>Por qué el diseño es así. Se omite en el archivo si está vacío.</summary>
    public List<Decision> Decisions { get; set; } = [];

    /// <summary>Notas y dibujos explicativos. Aparte de los nodos: no se validan.</summary>
    public List<Annotation> Annotations { get; set; } = [];

    /// <summary>Las líneas automáticas van en ángulos rectos y rodean los iconos.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CleanLines { get; set; }

    /// <summary>Así se revisa siempre, también cuando el diseño va dentro de una petición.</summary>
    void IJsonOnDeserialized.OnDeserialized() => ArchJson.Check(this);

    public Node? Find(string? id) => id is null ? null : Nodes.FirstOrDefault(n => n.Id == id);

    /// <summary>Copia independiente y saneada, igual que guardar y volver a abrir.</summary>
    public Architecture Clone()
    {
        var a = (Architecture)MemberwiseClone();
        a.Meta = Meta.Copy();
        a.Nodes = [.. Nodes.Select(n => n.Copy())];
        a.Links = [.. Links.Select(l => l.Copy())];
        a.Exemptions = [.. Exemptions.Select(e => e.Copy())];
        a.Requirements = [.. Requirements.Select(r => r.Copy())];
        a.Decisions = [.. Decisions.Select(d => d.Copy())];
        a.Annotations = [.. Annotations.Select(n => n.Copy())];
        return ArchJson.Clean(a);
    }

    public string NewId(string stem)
    {
        var used = Nodes.Select(n => n.Id).Concat(Links.Select(l => l.Id)).Concat(Annotations.Select(n => n.Id)).ToHashSet();
        for (var i = 1; ; i++)
            if (!used.Contains($"{stem}-{i}"))
                return $"{stem}-{i}";
    }

    /// <summary>Elimina el elemento; los hijos de un contenedor pasan a su padre.</summary>
    public void Remove(string id)
    {
        if (Find(id) is { } node)
        {
            foreach (var n in Nodes)
            {
                if (n.Parent == id)
                    n.Parent = node.Parent;
                if (n.Scope == id)
                    n.Scope = null;
            }
            Nodes.Remove(node);
            Links.RemoveAll(l => l.From == id || l.To == id);
            foreach (var r in Requirements.Where(r => r.From == id || r.To == id).ToList())
                RemoveRequirement(r.Id);
            foreach (var n in Annotations)
            {
                if (n.Start is { } start && start.Target == id)
                    n.Start = new(start.X, start.Y);
                if (n.End is { } end && end.Target == id)
                    n.End = new(end.X, end.Y);
            }
        }
        Links.RemoveAll(l => l.Id == id);
        Annotations.RemoveAll(n => n.Id == id);
        // La decisión se conserva: sigue explicando el diseño aunque ya no exista el elemento.
        foreach (var d in Decisions)
            d.Elements.RemoveAll(e => !Exists(e));
    }

    /// <summary>¿Es un nodo o una conexión de este diseño?</summary>
    public bool Exists(string id) => Find(id) is not null || Links.Any(l => l.Id == id);

    /// <summary>Quita el requisito y las excepciones que solo existían por él.</summary>
    public void RemoveRequirement(string id)
    {
        if (Requirements.RemoveAll(r => r.Id == id) > 0)
            Exemptions.RemoveAll(e => e.ElementId == id);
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

    /// <summary>Disponibilidad que se quiere alcanzar, en tanto por ciento.</summary>
    public double? TargetSlo { get; set; }

    internal ArchMetadata Copy() => (ArchMetadata)MemberwiseClone();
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

    /// <summary>Consumo que indica el usuario para estimar el coste, como los GB al mes. No describe el diseño ni se valida.</summary>
    public Dictionary<string, double>? Usage { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }

    /// <summary>Un servicio que se puede abrir se dibuja como contenedor.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Open { get; set; }

    /// <summary>Formato del texto. Nulo: el predeterminado.</summary>
    public TextStyle? Text { get; set; }

    /// <summary>Fondo del contenedor, #rrggbb. Nulo: el de su tipo.</summary>
    public string? Fill { get; set; }

    /// <summary>Borde del contenedor, #rrggbb. Nulo: el de su tipo.</summary>
    public string? Stroke { get; set; }

    /// <summary>Cita del documento del que salió, si se importó.</summary>
    public string? Source { get; set; }

    internal Node Copy()
    {
        var n = (Node)MemberwiseClone();
        n.Props = new(Props);
        n.Usage = Usage is null ? null : new(Usage);
        return n;
    }

    public string? Get(string key) => Props.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
}

public sealed record TextStyle
{
    public const double DefaultSize = 12,
        MinSize = 8,
        MaxSize = 28;

    /// <summary>Texto sobre las líneas cuando el usuario no lo cambia.</summary>
    public static readonly TextStyle LinkDefault = new() { Size = 11, Bold = false };
    public double Size { get; init; } = DefaultSize;
    public bool Bold { get; init; } = true;
    public bool Italic { get; init; }
    public bool Underline { get; init; }

    /// <summary>#rrggbb, o nulo para el color predeterminado.</summary>
    public string? Color { get; init; }

    /// <summary>Un archivo importado no puede introducir CSS ni tamaños que rompan el lienzo.</summary>
    public TextStyle Clean() => this with { Size = double.IsFinite(Size) ? Math.Clamp(Size, MinSize, MaxSize) : DefaultSize, Color = Hex(Color) };

    public static string? Hex(string? c) => c is { Length: 7 } && c[0] == '#' && c.Skip(1).All(char.IsAsciiHexDigit) ? c : null;
}

public sealed class Exemption
{
    public string RuleId { get; set; } = "";

    /// <summary>Null: toda la arquitectura.</summary>
    public string? ElementId { get; set; }
    public string Justification { get; set; } = "";
    public string Owner { get; set; } = "";
    public DateOnly Expires { get; set; }

    internal Exemption Copy() => (Exemption)MemberwiseClone();
}
