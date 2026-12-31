using System.Text.Json;
using System.Text.Json.Serialization;

namespace ArchSimulator.Core.Model;

public enum LinkKind
{
    Traffic,
    Peering,
    VnetIntegration,
    PrivateEndpoint,
    DnsLink,
    Rbac,
    Diagnostics,
    AgentTool,
    Association,
}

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

    internal Link Copy()
    {
        var l = (Link)MemberwiseClone();
        l.Props = new(Props);
        return l;
    }

    public string? Get(string key) => Props.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;
}

public enum LinkShape
{
    Curve,
    Straight,
    Elbow,
}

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
            if (a is null || !double.IsFinite(a.X) || !double.IsFinite(a.Y))
                return null;
            double x = Math.Clamp(a.X, 0, 1),
                y = Math.Clamp(a.Y, 0, 1);
            return x is 0 or 1 || y is 0 or 1 ? new(x, y) : null;
        }
        var r = this with
        {
            Shape = Enum.IsDefined(Shape) ? Shape : LinkShape.Curve,
            Start = Edge(Start),
            End = Edge(End),
            Bends = [.. (Bends ?? []).Where(b => b is not null && Math.Abs(b.X) < 1e6 && Math.Abs(b.Y) < 1e6).Take(MaxBends)],
        };
        return r is { Shape: LinkShape.Curve, Start: null, End: null, Bends.Count: 0 } ? null : r;
    }
}
