using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Cost;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Proposals;

namespace ArchSimulator.Core.Abstractions;

public sealed record ProjectInfo(string Id, string Name, DateTimeOffset Modified);

public interface IProjectStore
{
    Task<IReadOnlyList<ProjectInfo>> ListAsync(CancellationToken ct = default);
    Task<Architecture?> LoadAsync(string id, CancellationToken ct = default);
    Task SaveAsync(Architecture arch, CancellationToken ct = default);
    Task DeleteAsync(string id, CancellationToken ct = default);

    /// <summary>Cambios sin guardar, aparte del proyecto con el mismo identificador.</summary>
    Task<IReadOnlyList<ProjectInfo>> ListDraftsAsync(CancellationToken ct = default);
    Task<Architecture?> LoadDraftAsync(string id, CancellationToken ct = default);
    Task SaveDraftAsync(Architecture arch, CancellationToken ct = default);
    Task DeleteDraftAsync(string id, CancellationToken ct = default);

    /// <summary>Reglas propias en YAML; vacío si no hay.</summary>
    Task<string> LoadRulesAsync(CancellationToken ct = default);
    Task SaveRulesAsync(string yaml, CancellationToken ct = default);
}

/// <summary>Modelo de IA que se puede elegir y si está listo para usarse.</summary>
/// <param name="Destination">Adónde viajan los datos, en palabras del usuario.</param>
public sealed record ProviderInfo(string Id, string Name, string Destination, bool Ready, string? Problem);

public sealed class AiSettings
{
    public string ClaudeModel { get; set; } = "sonnet";
    public string LmStudioUrl { get; set; } = "http://localhost:1234/v1";
    public string LmStudioModel { get; set; } = "";

    /// <summary>Ejemplo: https://recurso.services.ai.azure.com</summary>
    public string FoundryEndpoint { get; set; } = "";
    public string FoundryDeployment { get; set; } = "";

    /// <summary>La configura el despliegue y no se puede editar.</summary>
    public bool Managed { get; set; }
}

public sealed record DocumentText(string Name, string Text, List<string> Warnings);

public sealed record ProposeRequest(string Provider, Architecture Arch, string Instructions, DocumentText? Document);

public sealed record ProposeResult(Proposal Proposal, List<string> Errors, int Rounds);

public sealed record AdviceRequest(string Provider, Architecture Arch, string Question);

public sealed record Observation(string Title, string Detail, List<string> Elements);

public sealed record AdviceResult(string Summary, List<Observation> Observations);

public interface IAiGateway
{
    Task<IReadOnlyList<ProviderInfo>> ProvidersAsync(CancellationToken ct = default);
    Task<AiSettings> GetSettingsAsync(CancellationToken ct = default);
    Task SaveSettingsAsync(AiSettings settings, CancellationToken ct = default);
    Task<DocumentText> ExtractAsync(string fileName, byte[] content, CancellationToken ct = default);
    Task<ProposeResult> ProposeAsync(ProposeRequest request, CancellationToken ct = default);
    Task<AdviceResult> AdviseAsync(AdviceRequest request, CancellationToken ct = default);
}

/// <summary>Lista de precios de Azure. Recibe consultas y no el diseño, para que no pueda salir de aquí.</summary>
public interface ICostEstimator
{
    Task<IReadOnlyList<PriceAnswer>> PricesAsync(IReadOnlyList<PriceQuery> queries, CancellationToken ct = default);
}

/// <summary>Trae de Microsoft los roles, los planes y los iconos que han cambiado desde que salió esta versión de la app.</summary>
public interface ICatalogUpdater
{
    /// <summary>Lo aplicado la última vez. Nulo: aquí no se puede actualizar.</summary>
    Task<CatalogData?> LoadAsync(CancellationToken ct = default);

    /// <summary>Descarga y compara, sin aplicar nada.</summary>
    /// <param name="region">Región del diseño. Sin ella no se consultan los tamaños de máquina.</param>
    Task<CatalogCheck> CheckAsync(string? region, CancellationToken ct = default);
    Task<CatalogData> ApplyAsync(string id, CancellationToken ct = default);

    /// <summary>Vuelve a los datos de la app.</summary>
    Task ResetAsync(CancellationToken ct = default);
}

/// <summary>Fallo que el usuario puede entender y corregir.</summary>
public sealed class UserFacingException(string message, Exception? inner = null) : Exception(message, inner);
