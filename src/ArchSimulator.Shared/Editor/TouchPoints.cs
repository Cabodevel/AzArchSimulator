namespace ArchSimulator.Shared.Editor;

/// <summary>Cambio de un gesto de dos dedos desde el movimiento anterior, en píxeles de la pantalla.</summary>
/// <param name="X">Centro entre los dos dedos.</param>
/// <param name="Dx">Cuánto se ha desplazado ese centro.</param>
public readonly record struct Pinch(double Factor, double X, double Y, double Dx, double Dy);

/// <summary>Dedos que están tocando el lienzo.</summary>
public sealed class TouchPoints
{
    /// <summary>Con los dedos casi juntos, un píxel cambiaría mucho la escala.</summary>
    private const double MinSpread = 10;

    private readonly Dictionary<long, (double X, double Y)> _at = [];

    public int Count => _at.Count;

    public void Down(long id, double x, double y) => _at[id] = (x, y);

    public void Up(long id) => _at.Remove(id);

    public void Clear() => _at.Clear();

    /// <summary>Nulo si no hay exactamente dos dedos.</summary>
    public Pinch? Move(long id, double x, double y)
    {
        if (!_at.ContainsKey(id))
            return null;
        if (_at.Count != 2)
        {
            _at[id] = (x, y);
            return null;
        }
        var (bx, by, before) = Measure();
        _at[id] = (x, y);
        var (ax, ay, after) = Measure();
        return new(after / before, ax, ay, ax - bx, ay - by);
    }

    private (double X, double Y, double Spread) Measure()
    {
        var (a, b) = (_at.Values.First(), _at.Values.Last());
        return ((a.X + b.X) / 2, (a.Y + b.Y) / 2, Math.Max(MinSpread, Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2))));
    }
}
