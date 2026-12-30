namespace ArchSimulator.Core.Cost;

/// <summary>
/// Lo único que sale del equipo para saber un precio: ni el diseño, ni nombres, ni cantidades.
/// </summary>
/// <param name="Region">Código de región. Vacío: los precios que no dependen de ella.</param>
/// <param name="Size">Tamaño de máquina virtual. Hay miles, así que se piden de uno en uno.</param>
public sealed record PriceQuery(string Service, string Region = "", string? Size = null);

/// <summary>Un medidor de la lista de precios de Azure, en euros.</summary>
/// <param name="From">Cantidad a partir de la que se aplica este precio.</param>
public sealed record Price(string Product, string Sku, string Meter, string Unit, double From, double Amount);

/// <summary>Los precios de una consulta.</summary>
/// <param name="At">Cuándo se leyeron los precios. Nulo si no hay.</param>
/// <param name="Problem">Por qué faltan o no están al día.</param>
public sealed record PriceAnswer(PriceQuery Query, DateTimeOffset? At, List<Price> Prices, string? Problem = null);
