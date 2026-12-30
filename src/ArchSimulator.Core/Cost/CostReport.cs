using System.Globalization;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Cost;

/// <summary>Una parte del coste de un elemento, con su precio o con lo que falta para saberlo.</summary>
/// <param name="Amount">Euros al mes. Nulo: no está incluido en el total, y Note dice por qué.</param>
/// <param name="Usage">Clave de la cantidad que puede dar el usuario.</param>
/// <param name="Missing">Propiedad del diseño que falta.</param>
public sealed record CostLine(string Label, double? Amount, string Note, string? Usage = null, string? Ask = null, string? Missing = null);

public sealed record NodeCost(Node Node, IReadOnlyList<CostLine> Lines)
{
    public double Amount => Lines.Sum(l => l.Amount ?? 0);

    /// <summary>¿Hay al menos una parte con precio?</summary>
    public bool Known => Lines.Any(l => l.Amount is not null);
    public bool Complete => Lines.All(l => l.Amount is not null);
}

/// <summary>Precio de lista de lo que el diseño declara. Lo que no se sabe no suma, y se dice.</summary>
/// <param name="Nodes">Elementos que se saben estimar, del más caro al más barato.</param>
/// <param name="Pending">Elementos con coste que aún no se saben estimar.</param>
/// <param name="At">Fecha del precio más antiguo de los usados.</param>
/// <param name="Problems">Consultas que han fallado o que usan precios de otro día.</param>
public sealed record CostReport(IReadOnlyList<NodeCost> Nodes, IReadOnlyList<Node> Pending, DateTimeOffset? At, IReadOnlyList<string> Problems)
{
    /// <summary>Las que usa Azure para pasar de horas a meses.</summary>
    public const double HoursPerMonth = 730;
    public const string Url = "https://azure.microsoft.com/pricing/calculator/";
    public const string Caution =
        "Es precio de lista en euros, orientativo: Azure fija sus precios en dólares. No tiene en cuenta descuentos, reservas ni impuestos. "
        + "Tampoco copias de seguridad, registros ni salida de datos a Internet.";

    public double Total => Nodes.Sum(n => n.Amount);
    public int Complete => Nodes.Count(n => n.Complete);
    public int Partial => Nodes.Count(n => n.Known && !n.Complete);

    /// <summary>Elementos con coste de los que no hay ningún precio.</summary>
    public int Unknown => Nodes.Count(n => !n.Known) + Pending.Count;

    /// <summary>Qué parte del diseño está en el total.</summary>
    public string Coverage
    {
        get
        {
            var all = Nodes.Count + Pending.Count;
            return $"De {all} {(all == 1 ? "elemento" : "elementos")} con coste: {Complete} con todo su precio, {Partial} con una parte y {Unknown} sin incluir.";
        }
    }

    private static readonly NumberFormatInfo Spanish = new()
    {
        NumberDecimalSeparator = ",",
        NumberGroupSeparator = ".",
        NumberGroupSizes = [3],
    };

    public static string Euros(double v) => v.ToString("#,##0.00", Spanish) + " €";

    /// <summary>Los precios que hacen falta para este diseño, sin repetir.</summary>
    public static IReadOnlyList<PriceQuery> Queries(Architecture a)
    {
        var ix = new ArchIndex(a);
        return [.. a.Nodes.Where(n => CostCatalog.Billed(ix, n)).SelectMany(n => CostCatalog.Of(ix, n)).Select(x => x.Query).OfType<PriceQuery>().Distinct()];
    }

    public static CostReport Of(Architecture a, IEnumerable<PriceAnswer> answers)
    {
        var ix = new ArchIndex(a);
        var prices = answers.DistinctBy(x => x.Query).ToDictionary(x => x.Query);
        var nodes = new List<NodeCost>();
        var pending = new List<Node>();
        var used = new HashSet<PriceAnswer>();
        foreach (var n in a.Nodes.Where(n => CostCatalog.Billed(ix, n)))
        {
            var needs = CostCatalog.Of(ix, n);
            if (needs.Count == 0)
            {
                pending.Add(n);
                continue;
            }
            foreach (var q in needs.Select(x => x.Query).OfType<PriceQuery>())
                if (prices.TryGetValue(q, out var answer))
                    used.Add(answer);
            nodes.Add(new(n, [.. needs.Select(x => Line(ix, n, x, prices))]));
        }
        return new(
            [.. nodes.OrderByDescending(n => n.Amount).ThenBy(n => n.Node.Name, StringComparer.CurrentCultureIgnoreCase)],
            pending,
            used.Min(x => x.At),
            [.. used.Select(x => x.Problem).OfType<string>().Distinct()]
        );
    }

    private static CostLine Line(ArchIndex ix, Node n, Need x, Dictionary<PriceQuery, PriceAnswer> prices)
    {
        if (x.Free)
            return new(x.Label, 0, "Sin coste.");
        if (x.Missing is { } key)
            return new(x.Label, null, $"Falta un dato: {ix.Def(n)?.Prop(key)?.Label ?? key}.", Missing: key);
        if (x.Query is not { } query)
            return new(x.Label, null, x.Out ?? "");
        var count = x.Count;
        if (x.Usage is { } usage)
        {
            if (n.Usage?.TryGetValue(usage, out var quantity) != true)
                return new(x.Label, null, "No incluido: indica la cantidad.", usage, x.Ask);
            count *= quantity;
        }
        if (!prices.TryGetValue(query, out var answer))
            return new(x.Label, null, "Es nuevo en el diseño: vuelve a estimar el coste.", x.Usage, x.Ask);
        var found = answer.Prices.Where(x.Is).ToList();
        if (found.Count == 0)
            return new(
                x.Label,
                null,
                answer.At is null ? answer.Problem ?? "No se ha podido consultar."
                    : query.Region == "" ? "La lista de precios no lo tiene."
                    : $"La lista de precios no lo tiene en {query.Region}: revisa el plan y la región.",
                x.Usage,
                x.Ask
            );
        return Tiered(found, count) is { } amount
            ? new(x.Label, amount, x.Note, x.Usage, x.Ask)
            : new(x.Label, null, "La lista tiene varios precios para esto y no está claro cuál se aplica.", x.Usage, x.Ask);
    }

    /// <summary>Aplica cada tramo a su parte. Nulo si dos medidores distintos encajan: elegir uno daría una cifra falsa.</summary>
    private static double? Tiered(List<Price> found, double count)
    {
        var tiers = found.GroupBy(p => p.From).OrderBy(g => g.Key).ToList();
        if (tiers[0].Key != 0 || tiers.Any(t => t.Select(p => p.Amount).Distinct().Count() > 1) || found.Select(p => Months(p.Unit)).Distinct().Count() > 1)
            return null;
        double sum = 0;
        for (var i = 0; i < tiers.Count; i++)
        {
            var end = i + 1 < tiers.Count ? tiers[i + 1].Key : double.PositiveInfinity;
            if (count > tiers[i].Key)
                sum += (Math.Min(count, end) - tiers[i].Key) * tiers[i].First().Amount;
        }
        return sum * Months(found[0].Unit);
    }

    /// <summary>Veces que se cobra en un mes: la API usa «1 Hour», «1/Day», «1/Month», «1 GB»…</summary>
    private static double Months(string unit) =>
        unit.EndsWith("Hour", StringComparison.Ordinal) ? HoursPerMonth
        : unit.EndsWith("Day", StringComparison.Ordinal) ? HoursPerMonth / 24
        : 1;
}
