using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ArchSimulator.Ai;
using ArchSimulator.Ai.Local;
using ArchSimulator.Ai.Prices;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Model;
using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Identity.Web;

namespace ArchSimulator.Web;

/// <summary>Web desplegada: login de Entra, proyectos por usuario en Blob Storage y Foundry con MI o con la identidad del usuario.</summary>
public static class AzureMode
{
    public static void AddAzureMode(this WebApplicationBuilder b)
    {
        var c = b.Configuration;
        string Need(string key) => c[key] is { Length: > 0 } v ? v : throw new InvalidOperationException($"Falta la configuración «{key}» para Mode=Azure.");
        var miClientId = Need("ManagedIdentityClientId");
        var delegated = Need("Foundry:Auth") switch
        {
            "User" => true,
            "ManagedIdentity" => false,
            var v => throw new InvalidOperationException($"Foundry:Auth debe ser User o ManagedIdentity, no «{v}»."),
        };
        var mi = new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(miClientId));
        var blobs = new BlobServiceClient(new Uri(Need("Storage:BlobEndpoint")), mi);

        b.Services.AddDataProtection()
            .SetApplicationName("ArchSimulator")
            .PersistKeysToAzureBlobStorage(blobs.GetBlobContainerClient("keys").GetBlobClient("dataprotection.xml"));
        b.Services.AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
            .AddMicrosoftIdentityWebApp(c.GetSection("AzureAd"))
            .EnableTokenAcquisitionToCallDownstreamApi(delegated ? [AiGateway.FoundryScope] : [])
            .AddInMemoryTokenCaches();
        b.Services.AddMicrosoftIdentityAzureTokenCredential();
        b.Services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
        {
            var previous = o.Events.OnRedirectToIdentityProvider;
            o.Events.OnRedirectToIdentityProvider = async ctx =>
            {
                // Una llamada a la API no puede seguir la redirección al login.
                if (ctx.Request.Path.StartsWithSegments("/api"))
                {
                    ctx.Response.StatusCode = 401;
                    ctx.HandleResponse();
                    return;
                }
                await previous(ctx);
            };
        });
        b.Services.AddAuthorization();
        b.Services.AddHttpContextAccessor();
        // Container Apps termina TLS y es el único camino de entrada al contenedor.
        b.Services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
            o.KnownIPNetworks.Clear();
            o.KnownProxies.Clear();
        });

        b.Services.AddSingleton<IAiSettingsStore>(
            new ManagedSettings(
                new()
                {
                    FoundryEndpoint = Need("Foundry:Endpoint"),
                    FoundryDeployment = Need("Foundry:Deployment"),
                    Managed = true,
                    LmStudioUrl = "",
                }
            )
        );
        // Precios públicos, iguales para todos los usuarios: basta el disco temporal del contenedor.
        b.Services.AddSingleton<ICostEstimator>(_ => new AzurePrices(Path.Join(Path.GetTempPath(), "archsimulator-precios")));
        b.Services.AddSingleton(blobs);
        b.Services.AddScoped<IProjectStore, BlobProjectStore>();
        b.Services.AddScoped<IAiGateway>(s =>
        {
            TokenCredential Credential() => delegated ? s.GetRequiredService<MicrosoftIdentityTokenCredential>() : mi;
            return new SignInAwareGateway(
                new AiGateway(
                    s.GetRequiredService<IAiSettingsStore>(),
                    new(false, Credential, delegated ? "tus permisos de usuario" : "la identidad de la aplicación")
                )
            );
        });
    }

    public static void UseAzureMode(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.UseHsts();
        app.UseAuthentication();
        app.UseAuthorization();
    }
}

public sealed class ManagedSettings(AiSettings value) : IAiSettingsStore
{
    public Task<AiSettings> LoadAsync(CancellationToken ct) => Task.FromResult(value);

    public Task SaveAsync(AiSettings s, CancellationToken ct) => throw new UserFacingException("La configuración la gestiona el despliegue.");
}

/// <summary>La caché de tokens está en memoria: tras un reinicio la cookie sigue viva pero hay que volver a entrar.</summary>
public sealed class SignInAwareGateway(IAiGateway inner) : IAiGateway
{
    public Task<IReadOnlyList<ProviderInfo>> ProvidersAsync(CancellationToken ct) => inner.ProvidersAsync(ct);

    public Task<AiSettings> GetSettingsAsync(CancellationToken ct) => inner.GetSettingsAsync(ct);

    public Task SaveSettingsAsync(AiSettings settings, CancellationToken ct) => inner.SaveSettingsAsync(settings, ct);

    public Task<DocumentText> ExtractAsync(string fileName, byte[] content, CancellationToken ct) => inner.ExtractAsync(fileName, content, ct);

    public Task<ProposeResult> ProposeAsync(ProposeRequest request, CancellationToken ct) => Guard(() => inner.ProposeAsync(request, ct));

    public Task<AdviceResult> AdviseAsync(AdviceRequest request, CancellationToken ct) => Guard(() => inner.AdviseAsync(request, ct));

    private static async Task<T> Guard<T>(Func<Task<T>> f)
    {
        try
        {
            return await f();
        }
        catch (Exception e) when (Challenge(e))
        {
            throw new UserFacingException("Vuelve a iniciar sesión para usar Foundry: abre /login en esta ventana. Guarda antes tu trabajo.", e);
        }
    }

    private static bool Challenge(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is MicrosoftIdentityWebChallengeUserException)
                return true;
        return false;
    }
}

/// <summary>Cada usuario solo accede a su prefijo, calculado en el servidor a partir de su token.</summary>
public sealed class BlobProjectStore(BlobServiceClient blobs, IHttpContextAccessor http) : IProjectStore
{
    private readonly BlobContainerClient _c = blobs.GetBlobContainerClient("projects");

    public static string Prefix(ClaimsPrincipal? user)
    {
        if (Guid.TryParse(user?.GetTenantId(), out var tid) && Guid.TryParse(user?.GetObjectId(), out var oid))
            return $"{tid:n}/{oid:n}/";
        throw new UserFacingException("No se puede identificar al usuario.");
    }

    private string Root => Prefix(http.HttpContext?.User);

    // Carpetas dentro del prefijo del usuario.
    private const string Projects = "p/",
        Drafts = "d/";

    private BlobClient At(string folder, string id) => _c.GetBlobClient($"{Root}{folder}{ProjectIds.Check(id)}.json");

    private BlobClient Rules => _c.GetBlobClient(Root + "reglas.yaml");

    public Task<IReadOnlyList<ProjectInfo>> ListAsync(CancellationToken ct = default) => List(Projects, ct);

    public Task<Architecture?> LoadAsync(string id, CancellationToken ct = default) => Load(Projects, id, ct);

    public Task SaveAsync(Architecture arch, CancellationToken ct = default) => Save(Projects, arch, ct);

    public Task DeleteAsync(string id, CancellationToken ct = default) => At(Projects, id).DeleteIfExistsAsync(cancellationToken: ct);

    public Task<IReadOnlyList<ProjectInfo>> ListDraftsAsync(CancellationToken ct = default) => List(Drafts, ct);

    public Task<Architecture?> LoadDraftAsync(string id, CancellationToken ct = default) => Load(Drafts, id, ct);

    public Task SaveDraftAsync(Architecture arch, CancellationToken ct = default) => Save(Drafts, arch, ct);

    public Task DeleteDraftAsync(string id, CancellationToken ct = default) => At(Drafts, id).DeleteIfExistsAsync(cancellationToken: ct);

    private async Task<IReadOnlyList<ProjectInfo>> List(string folder, CancellationToken ct)
    {
        var prefix = Root + folder;
        var list = new List<ProjectInfo>();
        await foreach (var b in _c.GetBlobsAsync(new GetBlobsOptions { Prefix = prefix, Traits = BlobTraits.Metadata }, ct))
        {
            var id = b.Name[prefix.Length..^5];
            list.Add(
                new(
                    id,
                    b.Metadata.TryGetValue("name", out var n) ? Encoding.UTF8.GetString(Convert.FromBase64String(n)) : id,
                    b.Properties.LastModified ?? default
                )
            );
        }
        return [.. list.OrderByDescending(p => p.Modified)];
    }

    private async Task<Architecture?> Load(string folder, string id, CancellationToken ct) =>
        await Text(At(folder, id), ct) is { } t ? ArchJson.Deserialize(t) : null;

    private async Task Save(string folder, Architecture arch, CancellationToken ct) =>
        await At(folder, arch.Id)
            .UploadAsync(
                BinaryData.FromString(ArchJson.Serialize(arch)),
                new BlobUploadOptions
                {
                    Metadata = new Dictionary<string, string>
                    {
                        ["name"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(arch.Name.Length > 200 ? arch.Name[..200] : arch.Name)),
                    },
                },
                ct
            );

    public async Task<string> LoadRulesAsync(CancellationToken ct = default) => await Text(Rules, ct) ?? "";

    public Task SaveRulesAsync(string yaml, CancellationToken ct = default) => Rules.UploadAsync(BinaryData.FromString(yaml), true, ct);

    private static async Task<string?> Text(BlobClient b, CancellationToken ct)
    {
        try
        {
            return (await b.DownloadContentAsync(ct)).Value.Content.ToString();
        }
        catch (RequestFailedException e) when (e.Status == 404)
        {
            return null;
        }
    }
}
