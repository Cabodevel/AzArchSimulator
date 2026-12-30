using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Cost;
using ArchSimulator.Core.Rules;

namespace ArchSimulator.Shared.Editor;

public sealed partial class EditorState
{
    private Report? _costOf;
    private CostReport? _cost;
    private IReadOnlyList<PriceAnswer>? _prices;

    /// <summary>Nulo hasta que se piden los precios. Después sigue los cambios del diseño sin volver a preguntar.</summary>
    public CostReport? Cost
    {
        get
        {
            if (_prices is null)
                return null;
            if (_cost is null || !ReferenceEquals(_costOf, Report))
                (_cost, _costOf) = (CostReport.Of(Arch, _prices), Report);
            return _cost;
        }
    }

    public async Task EstimateCostAsync(ICostEstimator source)
    {
        var id = Arch.Id;
        var queries = CostReport.Queries(Arch);
        var prices = queries.Count == 0 ? [] : await source.PricesAsync(queries);
        // Mientras llegaban se puede haber abierto otro diseño.
        if (Arch.Id != id)
            return;
        (_prices, _cost) = (prices, null);
        Notify();
    }

    /// <summary>Cantidad que no está en el diseño, como los GB que pasan al mes. Nulo: no se sabe.</summary>
    public void SetUsage(string node, string key, double? value) =>
        Mutate(a =>
        {
            if (a.Find(node) is not { } n)
                return;
            n.Usage ??= [];
            if (value is { } v && double.IsFinite(v) && v >= 0)
                n.Usage[key] = v;
            else
                n.Usage.Remove(key);
            if (n.Usage.Count == 0)
                n.Usage = null;
        });
}
