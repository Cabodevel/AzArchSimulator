#pragma warning disable OPENAI001 // Autenticación con token de Entra en el cliente OpenAI
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net.Http.Json;
using System.Text.Json;
using ArchSimulator.Ai.Documents;
using ArchSimulator.Ai.Providers;
using ArchSimulator.Core.Abstractions;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Chat;

namespace ArchSimulator.Ai;

public interface IAiSettingsStore
{
    Task<AiSettings> LoadAsync(CancellationToken ct);
    Task SaveAsync(AiSettings s, CancellationToken ct);
}

/// <summary>Qué modelos ofrece el anfitrión y con qué identidad.</summary>
/// <param name="AllowLocal">Claude y LM Studio. Falso en la web desplegada: el proveedor ni siquiera existe.</param>
/// <param name="Credential">Identidad con la que se llama a Foundry.</param>
public sealed record AiHostOptions(bool AllowLocal, Func<TokenCredential> Credential, string FoundryIdentity);

public sealed class AiGateway(IAiSettingsStore store, AiHostOptions host) : IAiGateway
{
    public const string FoundryScope = "https://ai.azure.com/.default";
    private static readonly string[] FoundryHosts = [".services.ai.azure.com", ".openai.azure.com", ".cognitiveservices.azure.com"];
    private static readonly HttpClient Probe = new() { Timeout = TimeSpan.FromSeconds(3) };

    public Task<AiSettings> GetSettingsAsync(CancellationToken ct = default) => store.LoadAsync(ct);

    public async Task SaveSettingsAsync(AiSettings settings, CancellationToken ct = default)
    {
        if ((await store.LoadAsync(ct)).Managed)
            throw new UserFacingException("La configuración la gestiona el despliegue.");
        if (settings.FoundryEndpoint.Trim().Length > 0)
            _ = FoundryUri(settings.FoundryEndpoint);
        _ = LmUri(settings.LmStudioUrl);
        if (settings.ClaudeModel.Trim() is not { Length: > 0 } m || m.StartsWith('-'))
            throw new UserFacingException("Indica un modelo de Claude, por ejemplo sonnet.");
        settings.Managed = false;
        await store.SaveAsync(settings, ct);
    }

    public async Task<IReadOnlyList<ProviderInfo>> ProvidersAsync(CancellationToken ct = default)
    {
        var s = await store.LoadAsync(ct);
        var list = new List<ProviderInfo>();
        if (host.AllowLocal)
        {
            var exe = ClaudeCliChatClient.FindExecutable();
            list.Add(
                new(
                    "claude",
                    "Claude Code",
                    ClaudeCliChatClient.Destination,
                    exe is not null,
                    exe is null ? "No se encuentra Claude Code. Instálalo e inicia sesión." : null
                )
            );
            string? model = null,
                problem = null;
            try
            {
                model = await LmModel(s, ct);
                problem = model is null ? "LM Studio no tiene ningún modelo de chat." : null;
            }
            catch (UserFacingException e)
            {
                problem = e.Message;
            }
            list.Add(
                new(
                    "lmstudio",
                    model is null ? "LM Studio" : $"LM Studio ({model})",
                    $"el servidor {(Uri.TryCreate(s.LmStudioUrl, UriKind.Absolute, out var u) ? u.Host : "local")}",
                    model is not null,
                    problem
                )
            );
        }
        var ready = s.FoundryEndpoint.Length > 0 && s.FoundryDeployment.Length > 0;
        list.Add(
            new(
                "foundry",
                ready ? $"Microsoft Foundry ({s.FoundryDeployment})" : "Microsoft Foundry",
                $"tu recurso de Azure, con {host.FoundryIdentity}",
                ready,
                ready ? null : "Indica el endpoint y el despliegue en «Configurar modelos»."
            )
        );
        return list;
    }

    public Task<DocumentText> ExtractAsync(string fileName, byte[] content, CancellationToken ct = default) =>
        Task.Run(() => DocumentReader.Read(fileName, content), ct);

    public Task<ProposeResult> ProposeAsync(ProposeRequest request, CancellationToken ct = default) =>
        With(request.Provider, c => Proposer.ProposeAsync(c, request, ct), ct);

    public Task<AdviceResult> AdviseAsync(AdviceRequest request, CancellationToken ct = default) =>
        With(request.Provider, c => Proposer.AdviseAsync(c, request, ct), ct);

    private async Task<T> With<T>(string provider, Func<IChatClient, Task<T>> f, CancellationToken ct)
    {
        using var chat = await Create(provider, ct);
        try
        {
            return await f(chat);
        }
        catch (ClientResultException e)
        {
            throw new UserFacingException(Explain(e.Status), e);
        }
        catch (AuthenticationFailedException e)
        {
            throw new UserFacingException("No se ha podido iniciar sesión en Entra ID para usar Foundry.", e);
        }
        catch (Exception e) when (e is HttpRequestException or AggregateException)
        {
            throw new UserFacingException("No se puede conectar con el modelo.", e);
        }
    }

    private static string Explain(int status) =>
        status switch
        {
            401 or 403 => "Foundry ha rechazado la identidad. Comprueba el rol Cognitive Services User sobre el recurso.",
            404 => "No existe ese modelo o despliegue.",
            429 => "El modelo ha alcanzado su límite de uso. Espera e inténtalo de nuevo.",
            400 => "El modelo ha rechazado la petición. Puede superar su contexto o no admitir salida estructurada.",
            0 => "No se puede conectar con el modelo.",
            _ => $"El modelo ha devuelto el error {status}.",
        };

    private async Task<IChatClient> Create(string provider, CancellationToken ct)
    {
        var s = await store.LoadAsync(ct);
        switch (provider)
        {
            case "claude" when host.AllowLocal:
                return new ClaudeCliChatClient(
                    ClaudeCliChatClient.FindExecutable() ?? throw new UserFacingException("No se encuentra Claude Code."),
                    s.ClaudeModel
                );
            case "lmstudio" when host.AllowLocal:
                var model = await LmModel(s, ct) ?? throw new UserFacingException("LM Studio no tiene ningún modelo de chat.");
                return new LocalModelClient(
                    new ChatClient(
                        model,
                        new ApiKeyCredential("lm-studio"),
                        new OpenAIClientOptions
                        {
                            Endpoint = LmUri(s.LmStudioUrl),
                            NetworkTimeout = TimeSpan.FromMinutes(10),
                            RetryPolicy = new ClientRetryPolicy(0),
                        }
                    ).AsIChatClient()
                );
            case "foundry" when s.FoundryEndpoint.Length > 0 && s.FoundryDeployment.Length > 0:
                return new ChatClient(
                    s.FoundryDeployment,
                    new BearerTokenPolicy(host.Credential(), FoundryScope),
                    new OpenAIClientOptions { Endpoint = FoundryUri(s.FoundryEndpoint), NetworkTimeout = TimeSpan.FromMinutes(5) }
                ).AsIChatClient();
            default:
                throw new UserFacingException("Ese modelo no está disponible.");
        }
    }

    /// <summary>El token de Entra solo puede viajar a un host de Azure por HTTPS.</summary>
    public static Uri FoundryUri(string endpoint)
    {
        if (
            !Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var u)
            || u.Scheme != "https"
            || !u.IsDefaultPort
            || u.UserInfo.Length > 0
            || !FoundryHosts.Any(h => u.Host.EndsWith(h, StringComparison.OrdinalIgnoreCase))
        )
            throw new UserFacingException("El endpoint de Foundry debe ser como https://recurso.services.ai.azure.com");
        return new($"https://{u.Host}/openai/v1/");
    }

    private static Uri LmUri(string url) =>
        Uri.TryCreate(url.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var u) && u.Scheme is "http" or "https"
            ? u!
            : throw new UserFacingException("La dirección de LM Studio debe ser como http://localhost:1234/v1");

    private static async Task<string?> LmModel(AiSettings s, CancellationToken ct)
    {
        var baseUri = LmUri(s.LmStudioUrl);
        try
        {
            var json = await Probe.GetFromJsonAsync<JsonElement>(new Uri(baseUri, "models"), ct);
            var ids = json.GetProperty("data").EnumerateArray().Select(m => m.GetProperty("id").GetString()!).ToList();
            if (s.LmStudioModel.Length > 0)
                return ids.Contains(s.LmStudioModel) ? s.LmStudioModel : throw new UserFacingException($"LM Studio no tiene el modelo {s.LmStudioModel}.");
            return ids.FirstOrDefault(i => !i.Contains("embed", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e)
            when (e is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException or TaskCanceledException
                && !ct.IsCancellationRequested
            )
        {
            throw new UserFacingException("LM Studio no responde. Ábrelo e inicia su servidor local.", e);
        }
    }
}
