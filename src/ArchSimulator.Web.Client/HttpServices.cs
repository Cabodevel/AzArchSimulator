using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Cost;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Web.Client;

public sealed class HttpServices(HttpClient http) : IProjectStore, IAiGateway, IIacRunner, ICostEstimator, ICatalogUpdater
{
    private const string Projects = "api/projects",
        Drafts = "api/drafts";

    public async Task<IReadOnlyList<ProjectInfo>> ListAsync(CancellationToken ct = default) => await Get<List<ProjectInfo>>(Projects, ct);

    public Task<Architecture?> LoadAsync(string id, CancellationToken ct = default) => Load(Projects, id, ct);

    public Task SaveAsync(Architecture arch, CancellationToken ct = default) => Save(Projects, arch, ct);

    public Task DeleteAsync(string id, CancellationToken ct = default) => Delete(Projects, id, ct);

    public async Task<IReadOnlyList<ProjectInfo>> ListDraftsAsync(CancellationToken ct = default) => await Get<List<ProjectInfo>>(Drafts, ct);

    public Task<Architecture?> LoadDraftAsync(string id, CancellationToken ct = default) => Load(Drafts, id, ct);

    public Task SaveDraftAsync(Architecture arch, CancellationToken ct = default) => Save(Drafts, arch, ct);

    public Task DeleteDraftAsync(string id, CancellationToken ct = default) => Delete(Drafts, id, ct);

    private async Task<Architecture?> Load(string at, string id, CancellationToken ct) =>
        await Send(HttpMethod.Get, $"{at}/{Uri.EscapeDataString(id)}", null, ct, notFoundIsNull: true) is { } json ? ArchJson.Deserialize(json) : null;

    private async Task Save(string at, Architecture arch, CancellationToken ct) =>
        await Send(HttpMethod.Put, $"{at}/{Uri.EscapeDataString(arch.Id)}", JsonContent.Create(arch, options: ArchJson.Options), ct);

    private async Task Delete(string at, string id, CancellationToken ct) => await Send(HttpMethod.Delete, $"{at}/{Uri.EscapeDataString(id)}", null, ct);

    public async Task<string> LoadRulesAsync(CancellationToken ct = default) => await Get<string>("api/rules", ct);

    public Task SaveRulesAsync(string yaml, CancellationToken ct = default) => Send(HttpMethod.Put, "api/rules", JsonContent.Create(yaml), ct);

    public async Task<IReadOnlyList<ProviderInfo>> ProvidersAsync(CancellationToken ct = default) => await Get<List<ProviderInfo>>("api/ai/providers", ct);

    public Task<AiSettings> GetSettingsAsync(CancellationToken ct = default) => Get<AiSettings>("api/ai/settings", ct);

    public Task SaveSettingsAsync(AiSettings settings, CancellationToken ct = default) =>
        Send(HttpMethod.Put, "api/ai/settings", JsonContent.Create(settings), ct);

    public Task<DocumentText> ExtractAsync(string fileName, byte[] content, CancellationToken ct = default) =>
        Post<DocumentText>($"api/ai/extract?name={Uri.EscapeDataString(fileName)}", new ByteArrayContent(content), ct);

    public Task<ProposeResult> ProposeAsync(ProposeRequest request, CancellationToken ct = default) =>
        Post<ProposeResult>("api/ai/propose", JsonContent.Create(request, options: ArchJson.Options), ct);

    public Task<AdviceResult> AdviseAsync(AdviceRequest request, CancellationToken ct = default) =>
        Post<AdviceResult>("api/ai/advise", JsonContent.Create(request, options: ArchJson.Options), ct);

    public async Task<IacTools?> ToolsAsync(CancellationToken ct = default) =>
        // La web desplegada en Azure no tiene esta API: no ejecuta herramientas en el servidor.
        await Send(HttpMethod.Get, "api/iac/tools", null, ct, notFoundIsNull: true) is { } json
            ? JsonSerializer.Deserialize<IacTools>(json, ArchJson.Options)
            : null;

    public Task<IacTarget> TargetAsync(string resourceGroup, CancellationToken ct = default) =>
        Get<IacTarget>($"api/iac/target?resourceGroup={Uri.EscapeDataString(resourceGroup)}", ct);

    public Task<IacRun> CompileAsync(IacCompileRequest request, CancellationToken ct = default) =>
        Post<IacRun>("api/iac/compile", JsonContent.Create(request, options: ArchJson.Options), ct);

    public Task<IacRun> PreviewAsync(IacPreviewRequest request, CancellationToken ct = default) =>
        Post<IacRun>("api/iac/preview", JsonContent.Create(request, options: ArchJson.Options), ct);

    public async Task<IReadOnlyList<PriceAnswer>> PricesAsync(IReadOnlyList<PriceQuery> queries, CancellationToken ct = default) =>
        await Post<List<PriceAnswer>>("api/prices", JsonContent.Create(queries, options: ArchJson.Options), ct);

    // Nombre propio: IProjectStore también tiene un LoadAsync.
    async Task<CatalogData?> ICatalogUpdater.LoadAsync(CancellationToken ct) =>
        await Send(HttpMethod.Get, "api/catalog", null, ct, notFoundIsNull: true) is { } json
            ? JsonSerializer.Deserialize<CatalogData>(json, ArchJson.Options)
            : null;

    public Task<CatalogCheck> CheckAsync(string? region, CancellationToken ct = default) =>
        Post<CatalogCheck>("api/catalog/check" + (region is null ? "" : $"?region={Uri.EscapeDataString(region)}"), new ByteArrayContent([]), ct);

    public Task<CatalogData> ApplyAsync(string id, CancellationToken ct = default) =>
        Post<CatalogData>($"api/catalog/apply?id={Uri.EscapeDataString(id)}", new ByteArrayContent([]), ct);

    public Task ResetAsync(CancellationToken ct = default) => Send(HttpMethod.Post, "api/catalog/reset", new ByteArrayContent([]), ct);

    private async Task<T> Get<T>(string url, CancellationToken ct) =>
        JsonSerializer.Deserialize<T>((await Send(HttpMethod.Get, url, null, ct))!, ArchJson.Options)!;

    private async Task<T> Post<T>(string url, HttpContent body, CancellationToken ct) =>
        JsonSerializer.Deserialize<T>((await Send(HttpMethod.Post, url, body, ct))!, ArchJson.Options)!;

    private async Task<string?> Send(HttpMethod method, string url, HttpContent? body, CancellationToken ct, bool notFoundIsNull = false)
    {
        using var rq = new HttpRequestMessage(method, url) { Content = body };
        // Cabecera propia: obliga a CORS, así que otra página no puede llamar a esta API.
        rq.Headers.Add("X-ArchSimulator", "1");
        using var rs = await http.SendAsync(rq, ct);
        var text = await rs.Content.ReadAsStringAsync(ct);
        if (rs.IsSuccessStatusCode)
            return text;
        if (rs.StatusCode == HttpStatusCode.NotFound && notFoundIsNull)
            return null;
        string? detail = null;
        try
        {
            detail = JsonElement.Parse(text).TryGetProperty("detail", out var d) ? d.GetString() : null;
        }
        catch (JsonException)
        {
            // Un proxy puede responder con HTML: se usa el mensaje genérico.
        }
        throw new UserFacingException(
            detail
                ?? (
                    rs.StatusCode == HttpStatusCode.Unauthorized
                        ? "Tu sesión ha caducado. Recarga la página."
                        : $"El servidor ha devuelto el error {(int)rs.StatusCode}."
                )
        );
    }
}
