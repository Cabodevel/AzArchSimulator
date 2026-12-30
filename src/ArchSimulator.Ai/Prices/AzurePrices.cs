using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Cost;

namespace ArchSimulator.Ai.Prices;

/// <summary>
/// Lista pública de precios de Azure. No pide identificarse y admite unas diez consultas por minuto:
/// se agrupan las que van juntas y cada respuesta se guarda un día en disco.
/// </summary>
public sealed class AzurePrices(string folder, HttpMessageHandler? handler = null, TimeProvider? time = null) : ICostEstimator, IDisposable
{
    public const int MaxQueries = 60;
    private const int MaxPages = 5,
        PerRequest = 10;
    private const string Endpoint = "https://prices.azure.com/api/retail/prices?api-version=2023-01-01-preview&currencyCode='EUR'&$filter=";
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = 20_000_000,
    };
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    // De uno en uno: dos ventanas a la vez no gastan el doble de consultas.
    private readonly SemaphoreSlim _turn = new(1);

    private sealed record Item(
        string ServiceName,
        string ProductName,
        string SkuName,
        string MeterName,
        string UnitOfMeasure,
        double TierMinimumUnits,
        double RetailPrice,
        string? ArmSkuName
    );

    private sealed record Page(List<Item> Items, string? NextPageLink);

    private sealed record Saved(DateTimeOffset At, List<Price> Prices);

    public async Task<IReadOnlyList<PriceAnswer>> PricesAsync(IReadOnlyList<PriceQuery> queries, CancellationToken ct = default)
    {
        if (queries.Count > MaxQueries || !queries.All(CostCatalog.Valid))
            throw new UserFacingException("La consulta de precios no es válida.");
        await _turn.WaitAsync(ct);
        try
        {
            var wanted = queries.Distinct().ToList();
            var known = new Dictionary<PriceQuery, Saved>();
            foreach (var q in wanted)
                if (await Load(q, ct) is { } s)
                    known[q] = s;
            var now = _time.GetUtcNow();
            var problems = new Dictionary<PriceQuery, string>();
            string? stop = null;
            var groups = wanted
                .Where(q => !known.TryGetValue(q, out var s) || now - s.At > Fresh || s.At > now)
                .GroupBy(q => (q.Region, Sized: q.Size is not null))
                .SelectMany(g => g.Chunk(PerRequest));
            foreach (var group in groups)
            {
                if (stop is null)
                    try
                    {
                        var items = await Fetch(group, ct);
                        foreach (var q in group)
                        {
                            known[q] = new(now, [.. items.Where(i => i.ServiceName == q.Service && (q.Size is null || i.ArmSkuName == q.Size)).Select(Slim)]);
                            await Save(q, known[q], ct);
                        }
                        continue;
                    }
                    catch (HttpRequestException e)
                    {
                        // Seguir preguntando solo alargaría la espera.
                        stop =
                            e.StatusCode == HttpStatusCode.TooManyRequests
                                ? "Azure limita las consultas de precios. Vuelve a intentarlo en un minuto."
                                : "No se ha podido consultar la lista de precios de Azure. Comprueba la conexión.";
                    }
                    catch (Exception e) when (e is JsonException || e is OperationCanceledException && !ct.IsCancellationRequested)
                    {
                        stop = "La lista de precios de Azure no ha respondido bien. Vuelve a intentarlo más tarde.";
                    }
                foreach (var q in group)
                    problems[q] = stop;
            }
            return
            [
                .. wanted.Select(q =>
                    known.TryGetValue(q, out var s)
                        ? new PriceAnswer(q, s.At, s.Prices, problems.TryGetValue(q, out var old) ? $"{old} Hay precios de otro día." : null)
                        : new PriceAnswer(q, null, [], problems[q])
                ),
            ];
        }
        finally
        {
            _turn.Release();
        }
    }

    private static Price Slim(Item i) => new(i.ProductName, i.SkuName, i.MeterName, i.UnitOfMeasure, i.TierMinimumUnits, i.RetailPrice);

    private async Task<List<Item>> Fetch(PriceQuery[] group, CancellationToken ct)
    {
        string Any(string field, IEnumerable<string> values) => "(" + string.Join(" or ", values.Distinct().Select(v => $"{field} eq '{v}'")) + ")";
        // Los precios sin región están repartidos entre estas tres; los de Front Door son iguales en todas sus zonas.
        var filter = string.Join(
            " and ",
            "priceType eq 'Consumption'",
            Any("armRegionName", group[0].Region == "" ? ["Global", "", "Zone 1"] : [group[0].Region]),
            Any("serviceName", group.Select(q => q.Service))
        );
        if (group[0].Size is not null)
            filter += " and " + Any("armSkuName", group.Select(q => q.Size!));
        var items = new List<Item>();
        var next = Endpoint + Uri.EscapeDataString(filter);
        for (var i = 0; i < MaxPages; i++)
        {
            using var rs = await _http.GetAsync(new Uri(next), ct);
            rs.EnsureSuccessStatusCode();
            var page = JsonSerializer.Deserialize<Page>(await rs.Content.ReadAsStringAsync(ct), Json) ?? throw new JsonException();
            items.AddRange(page.Items ?? throw new JsonException());
            if (string.IsNullOrEmpty(page.NextPageLink))
                return items;
            if (!Uri.TryCreate(page.NextPageLink, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || u.Host != "prices.azure.com")
                break;
            next = page.NextPageLink;
        }
        // Una lista a medias podría dar un precio equivocado.
        throw new JsonException("La lista de precios no está completa.");
    }

    private string FileOf(PriceQuery q) =>
        Path.Join(folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{q.Service}|{q.Region}|{q.Size}"))) + ".json");

    private async Task<Saved?> Load(PriceQuery q, CancellationToken ct)
    {
        try
        {
            return File.Exists(FileOf(q))
                ? JsonSerializer.Deserialize<Saved>(await File.ReadAllTextAsync(FileOf(q), ct), Json) is { Prices: not null } s
                    ? s
                    : null
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private async Task Save(PriceQuery q, Saved s, CancellationToken ct)
    {
        // Vacío puede ser una región mal escrita o un servicio recién llegado: no se recuerda.
        if (s.Prices.Count == 0)
            return;
        try
        {
            Directory.CreateDirectory(folder);
            var tmp = $"{FileOf(q)}.{Guid.NewGuid():n}.tmp";
            await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(s, Json), ct);
            File.Move(tmp, FileOf(q), true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Solo es una copia: sin ella se vuelve a preguntar.
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _turn.Dispose();
    }
}
