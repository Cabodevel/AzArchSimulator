using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Cost;

namespace ArchSimulator.Ai.Updates;

/// <summary>
/// Lee roles, planes, iconos, regiones y modelos de Foundry de las páginas públicas de Microsoft, sin identificarse. Del diseño solo sale el código de región.
/// Cada fuente falla por separado y conserva lo que había.
/// </summary>
/// <param name="appIcon">SVG que trae la app para un servicio, o nulo si no lo tiene.</param>
public sealed partial class AzureCatalog(
    string folder,
    Func<string, CancellationToken, Task<string?>> appIcon,
    HttpMessageHandler? handler = null,
    TimeProvider? time = null
) : ICatalogUpdater, IDisposable
{
    public const int MinRoles = 300,
        MaxSvg = 500_000;
    private const int MaxPage = 5_000_000,
        MaxZip = 30_000_000,
        MaxFile = 20_000_000,
        MaxPricePages = 15,
        AtOnce = 4;
    private const string RolePages = "https://learn.microsoft.com/en-us/azure/role-based-access-control/built-in-roles",
        IconPage = "https://learn.microsoft.com/en-us/azure/architecture/icons/?accept=text/markdown",
        RegionPage = "https://learn.microsoft.com/en-us/azure/reliability/regions-list?accept=text/markdown",
        ModelPages = "https://learn.microsoft.com/en-us/azure/foundry/foundry-models/concepts/",
        Prices = "https://prices.azure.com/api/retail/prices?api-version=2023-01-01-preview&$filter=";

    /// <summary>Los planes cambian poco entre regiones: sin una en el diseño, esta los tiene casi todos.</summary>
    private const string PlanRegion = "westeurope";
    private static readonly string[] Allowed = ["actions", "dataActions"];
    private static readonly string[] Hosts = ["learn.microsoft.com", "arch-center.azureedge.net", "prices.azure.com"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _turn = new(1);
    private (string Id, CatalogData Data)? _found;

    private string FilePath => Path.Join(folder, "datos.json");

    public async Task<CatalogData?> LoadAsync(CancellationToken ct = default)
    {
        try
        {
            if (new FileInfo(FilePath) is not { Exists: true, Length: < MaxFile })
                return CatalogData.Empty;
            var data = JsonSerializer.Deserialize<CatalogData>(await File.ReadAllTextAsync(FilePath, ct), Json);
            // Una versión nueva de la app trae sus propios datos.
            return
                data is { Roles: not null, ServiceRoles: not null, Plans: not null, Icons: not null, Regions: not null, Models: not null }
                && data.Base == CatalogData.AppBase
                ? data
                : CatalogData.Empty;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return CatalogData.Empty;
        }
    }

    public async Task<CatalogCheck> CheckAsync(string? region, CancellationToken ct = default)
    {
        if (region is not null && !CostCatalog.IsRegion(region))
            throw new UserFacingException("La región no es válida.");
        await _turn.WaitAsync(ct);
        try
        {
            var now = (await LoadAsync(ct))!;
            var problems = new ConcurrentQueue<string>();
            var roles = Source("los roles", () => RolesAsync(now, ct));
            var plans = Source("los planes", () => PlansAsync(now, region, ct));
            var icons = Source("los iconos", () => IconsAsync(now, ct));
            var regions = Source("las regiones", () => RegionsAsync(now, ct));
            var models = Source("los modelos de Foundry", () => ModelsAsync(now, ct));
            await Task.WhenAll(roles, plans, icons, regions, models);
            var next = now with
            {
                Roles = (await roles).Roles,
                ServiceRoles = (await roles).ServiceRoles,
                Plans = (await plans).Plans,
                Region = (await plans).Region,
                Icons = (await icons).Icons,
                Regions = (await regions).Regions,
                Models = (await models).Models,
                At = _time.GetUtcNow(),
                Base = CatalogData.AppBase,
            };
            var changes = CatalogData.Changes(now, next);
            _found = changes.Count == 0 ? null : (Guid.NewGuid().ToString("n"), next);
            return new(_found?.Id ?? "", changes, [.. problems]);

            async Task<CatalogData> Source(string what, Func<Task<CatalogData>> read)
            {
                try
                {
                    return await read();
                }
                catch (HttpRequestException)
                {
                    problems.Enqueue($"No se han podido descargar {what}. Comprueba la conexión.");
                }
                catch (Exception e)
                    when (e is JsonException or InvalidDataException or XmlException or InvalidOperationException or IOException
                        || e is OperationCanceledException && !ct.IsCancellationRequested
                    )
                {
                    problems.Enqueue($"Microsoft no ha devuelto {what} como se esperaba. Se conservan los que había.");
                }
                return now;
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    public async Task<CatalogData> ApplyAsync(string id, CancellationToken ct = default)
    {
        await _turn.WaitAsync(ct);
        try
        {
            if (_found is not { } found || found.Id != id)
                throw new UserFacingException("Esos cambios ya no están disponibles. Vuelve a buscarlos.");
            try
            {
                Directory.CreateDirectory(folder);
                var tmp = $"{FilePath}.{Guid.NewGuid():n}.tmp";
                await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(found.Data, Json), ct);
                File.Move(tmp, FilePath, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new UserFacingException("No se han podido guardar los datos en este equipo.", e);
            }
            _found = null;
            return found.Data;
        }
        finally
        {
            _turn.Release();
        }
    }

    public async Task ResetAsync(CancellationToken ct = default)
    {
        await _turn.WaitAsync(ct);
        try
        {
            _found = null;
            File.Delete(FilePath);
        }
        catch (DirectoryNotFoundException)
        {
            // Nunca se había actualizado.
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UserFacingException("No se han podido borrar los datos guardados.", e);
        }
        finally
        {
            _turn.Release();
        }
    }

    // Roles

    private async Task<CatalogData> RolesAsync(CatalogData now, CancellationToken ct)
    {
        const string text = "?accept=text/markdown";
        var index = await Text(RolePages + text, ct);
        var pages = RolePage().Matches(index).Select(m => m.Groups[1].Value).Distinct().Take(60).ToList();
        var all = new ConcurrentDictionary<string, (string Id, string[] Actions)>();
        await Parallel.ForEachAsync(pages, new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = ct }, async (page, t) =>
        {
            foreach (Match m in JsonBlock().Matches(await Text($"{RolePages}/{page}{text}", t)))
                if (Role(m.Groups[1].Value) is { } r)
                    all[r.Name] = (r.Id, r.Actions);
        });
        // Con una lista a medias parecería que Azure ha retirado los que faltan.
        if (all.Count < MinRoles)
            throw new InvalidDataException("Faltan roles.");
        var known = RoleCatalog.Ids.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return now with
        {
            Roles = all.OrderBy(r => r.Key, StringComparer.Ordinal).ToDictionary(r => r.Key, r => r.Value.Id),
            ServiceRoles = all.Where(r => !known.Contains(r.Value.Id))
                .SelectMany(r => RoleCatalog.ServicesFor(r.Value.Actions).Select(s => (Service: s, r.Key)))
                .GroupBy(r => r.Service, r => r.Key)
                .ToDictionary(g => g.Key, g => g.Order(StringComparer.Ordinal).ToArray()),
        };
    }

    private static (string Name, string Id, string[] Actions)? Role(string json)
    {
        using var doc = JsonDocument.Parse(json, new() { AllowTrailingCommas = true });
        var role = doc.RootElement;
        // En esas páginas puede haber otros ejemplos.
        if (!role.TryGetProperty("roleName", out var n) || !role.TryGetProperty("name", out var i) || !role.TryGetProperty("permissions", out var ps))
            return null;
        var name = n.GetString() ?? "";
        if (name.Length is 0 or > 128 || name.Any(char.IsControl) || !Guid.TryParseExact(i.GetString(), "D", out var id))
            throw new InvalidDataException("Rol no válido.");
        var actions =
            from p in ps.EnumerateArray()
            from key in Allowed
            where p.TryGetProperty(key, out _)
            from a in p.GetProperty(key).EnumerateArray()
            select a.GetString() ?? "";
        return (name, id.ToString("D"), [.. actions]);
    }

    // Planes

    private sealed record Item(string ServiceName, string? SkuName, string? ArmSkuName);

    private sealed record PricePage(List<Item>? Items, string? NextPageLink);

    private async Task<CatalogData> PlansAsync(CatalogData now, string? region, CancellationToken ct)
    {
        var items = await Items(
            region ?? PlanRegion,
            "(serviceName eq 'Azure App Service' or serviceName eq 'VPN Gateway' or serviceName eq 'ExpressRoute' or serviceName eq 'Redis Cache')",
            ct
        );
        var plans = new Dictionary<string, string[]>(now.Plans);
        // Solo se añade: que un plan no esté en la lista de precios de una región no quiere decir que ya no exista.
        void Keep(string key, IEnumerable<string> found)
        {
            var (service, prop) = (key.Split('.')[0], key.Split('.')[1]);
            var add = found.Except(ServiceCatalog.Get(service).Prop(prop)!.Suggestions);
            var list = plans.GetValueOrDefault(key, []).Union(add).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (list.Length > 0)
                plans[key] = list;
        }
        IEnumerable<string> Skus(string service) =>
            items.Where(i => i.ServiceName == service).Select(i => (i.SkuName ?? "").Replace(" ", "", StringComparison.Ordinal));
        Keep("appService.sku", Skus("Azure App Service").Where(s => AppPlan().IsMatch(s) && NetworkSupport.Tier("appService", s) is not null));
        Keep("vpnGateway.sku", Skus("VPN Gateway").Where(s => VpnPlan().IsMatch(s)));
        Keep("expressRouteGateway.sku", Skus("ExpressRoute").Where(s => ErPlan().IsMatch(s)));
        Keep(
            "redis.sku",
            items.Select(i => RedisPlan().Match(i.ArmSkuName ?? "")).Where(m => m.Success).Select(m => $"{m.Groups[1]}{m.Groups[2]}_{m.Groups[3]}")
        );
        if (region is null)
            return now with { Plans = plans };
        var sizes = (await Items(region, "serviceName eq 'Virtual Machines'", ct))
            .Select(i => i.ArmSkuName ?? "")
            .Where(s => MachinePlan().IsMatch(s))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (sizes.Length == 0)
            throw new InvalidDataException("Región sin máquinas.");
        plans[CatalogData.MachinePlans] = sizes;
        return now with { Plans = plans, Region = region };
    }

    private async Task<List<Item>> Items(string region, string services, CancellationToken ct)
    {
        var items = new List<Item>();
        var next = Prices + Uri.EscapeDataString($"priceType eq 'Consumption' and armRegionName eq '{region}' and {services}");
        for (var i = 0; i < MaxPricePages; i++)
        {
            var page = JsonSerializer.Deserialize<PricePage>(await Text(next, ct), Json);
            items.AddRange(page?.Items ?? throw new JsonException());
            if (string.IsNullOrEmpty(page.NextPageLink))
                return items;
            next = page.NextPageLink;
        }
        throw new InvalidDataException("La lista de precios no está completa.");
    }

    // Iconos

    private async Task<CatalogData> IconsAsync(CatalogData now, CancellationToken ct)
    {
        var link = IconZip().Match(await Text(IconPage, ct));
        if (!link.Success)
            throw new InvalidDataException("Sin enlace a los iconos.");
        using var zip = new ZipArchive(new MemoryStream(await Bytes(link.Value, MaxZip, ct)), ZipArchiveMode.Read);
        var byNumber = new Dictionary<string, ZipArchiveEntry>();
        foreach (var e in zip.Entries)
            // Se lee por su número: la ruta que diga el archivo no se usa para nada.
            if (IconName().Match(e.Name) is { Success: true } m)
                byNumber.TryAdd(m.Groups[1].Value, e);
        var wanted = ServiceCatalog.All.Where(s => s.Icon.Length > 0).ToList();
        var icons = new Dictionary<string, string>();
        var found = 0;
        foreach (var s in wanted)
        {
            if (!byNumber.TryGetValue(s.Icon, out var entry))
            {
                // Microsoft lo ha quitado de la colección: el dibujo que había sigue sirviendo.
                if (now.Icons.TryGetValue(s.Id, out var kept))
                    icons[s.Id] = kept;
                continue;
            }
            found++;
            await using var stream = await entry.OpenAsync(ct);
            var svg = Svg(await Read(stream, MaxSvg, ct));
            if (svg != (await appIcon(s.Id, ct))?.Trim().ReplaceLineEndings("\n"))
                icons[s.Id] = svg;
        }
        return found < wanted.Count / 2 ? throw new InvalidDataException("Faltan iconos.") : now with { Icons = icons };
    }

    private static string Svg(byte[] bytes)
    {
        var text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF').Trim().ReplaceLineEndings("\n");
        using var reader = XmlReader.Create(new StringReader(text), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader).Root?.Name.LocalName == "svg" ? text : throw new InvalidDataException("No es un SVG.");
    }

    // Regiones y modelos de Foundry

    private async Task<CatalogData> RegionsAsync(CatalogData now, CancellationToken ct)
    {
        var found = RegionCatalog.Read(await Text(RegionPage, ct));
        return Complete(found, RegionCatalog.Lines) ? now with { Regions = found } : throw new InvalidDataException("Faltan regiones.");
    }

    private async Task<CatalogData> ModelsAsync(CatalogData now, CancellationToken ct)
    {
        const string text = "?accept=text/markdown";
        var pages = await Task.WhenAll(
            Text($"{ModelPages}models-sold-directly-by-azure-region-availability{text}", ct),
            Text($"{ModelPages}models-from-partners{text}", ct)
        );
        // Por separado: si a una le faltan tablas, la otra no lo tapa.
        var (own, partners) = (ModelCatalog.Read(pages[0]), ModelCatalog.Read(pages[1]));
        string[] found = [.. own.Concat(partners).Order(StringComparer.Ordinal)];
        var types = ServiceCatalog.Get("foundryModel").Prop("deploymentType")!.Options!;
        return partners.Length > 0 && Complete(found, ModelCatalog.Lines) && types.All(t => found.Any(l => l.Split('|')[2] == t))
            ? now with
            {
                Models = found,
            }
            : throw new InvalidDataException("Faltan modelos.");
    }

    /// <summary>Con una página a medias parecería que Microsoft ha retirado lo que falta.</summary>
    private static bool Complete(string[] found, string[] own) => found.Length >= own.Length * 3 / 4;

    // Descargas

    private async Task<string> Text(string url, CancellationToken ct) => Encoding.UTF8.GetString(await Bytes(url, MaxPage, ct));

    private async Task<byte[]> Bytes(string url, int max, CancellationToken ct)
    {
        // Los enlaces vienen de páginas de fuera: solo se siguen los de Microsoft que se esperan.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !u.IsDefaultPort || !Hosts.Contains(u.Host))
            throw new InvalidDataException("Dirección no prevista.");
        using var rs = await _http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, ct);
        rs.EnsureSuccessStatusCode();
        await using var stream = await rs.Content.ReadAsStreamAsync(ct);
        return await Read(stream, max, ct);
    }

    /// <summary>Cuenta lo que lee: el tamaño que declara un ZIP o una respuesta puede ser falso.</summary>
    private static async Task<byte[]> Read(Stream stream, int max, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; (n = await stream.ReadAsync(buffer, ct)) > 0; )
        {
            if (ms.Length + n > max)
                throw new InvalidDataException("Demasiado grande.");
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    [GeneratedRegex(@"built-in-roles/([a-z][a-z0-9-]{1,60})")]
    private static partial Regex RolePage();

    [GeneratedRegex(@"```json\s*(\{.*?\})\s*```", RegexOptions.Singleline)]
    private static partial Regex JsonBlock();

    [GeneratedRegex(@"\A(F1|D1|B[1-3]|S[1-3]|P\dm?v[2-9]|I\dm?v[2-9])\z")]
    private static partial Regex AppPlan();

    [GeneratedRegex(@"\AVpnGw\dAZ\z")]
    private static partial Regex VpnPlan();

    [GeneratedRegex(@"\AErGw(\dAZ|Scale)\z")]
    private static partial Regex ErPlan();

    [GeneratedRegex(@"\AAzure_Managed_Redis_(Balanced|Memory|Compute|Flash)(?:_(Optimized))?_([A-Z]\d{1,4})\z")]
    private static partial Regex RedisPlan();

    [GeneratedRegex(@"\AStandard_[A-Za-z0-9_-]{1,60}\z")]
    private static partial Regex MachinePlan();

    [GeneratedRegex(@"https://[^""\s()<>]{1,200}Azure_Public_Service_Icons[^""\s()<>]{0,60}\.zip")]
    private static partial Regex IconZip();

    [GeneratedRegex(@"\A(\d{5,9})-icon-service")]
    private static partial Regex IconName();

    public void Dispose()
    {
        _http.Dispose();
        _turn.Dispose();
    }
}
