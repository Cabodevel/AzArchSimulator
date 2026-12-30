using System.Net;
using ArchSimulator.Ai;
using ArchSimulator.Ai.Local;
using ArchSimulator.Ai.Prices;
using ArchSimulator.Ai.Updates;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Web;
using ArchSimulator.Web.Components;

var builder = WebApplication.CreateBuilder(args);
var azure = builder.Configuration["Mode"] == "Azure";

builder.Services.AddRazorComponents().AddInteractiveWebAssemblyComponents();
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 25 * 1024 * 1024);
if (azure)
    builder.AddAzureMode();
else
{
    var port = builder.Configuration.GetValue("Port", 5166);
    builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
    // Host fijo: impide el DNS rebinding contra el servidor local.
    builder.Services.AddHostFiltering(o => o.AllowedHosts = ["localhost", "127.0.0.1"]);
    var root = builder.Configuration["DataDir"] ?? FileProjectStore.DefaultRoot;
    builder.Services.AddSingleton(new FileProjectStore(root));
    builder.Services.AddSingleton<ICostEstimator>(_ => new AzurePrices(FileProjectStore.PriceCache(root)));
    builder.Services.AddSingleton<IProjectStore>(s => s.GetRequiredService<FileProjectStore>());
    builder.Services.AddSingleton<IAiSettingsStore>(s => s.GetRequiredService<FileProjectStore>());
    builder.Services.AddSingleton(new AiHostOptions(true, LocalCredential.Get, "tu sesión de Entra ID"));
    builder.Services.AddSingleton<IAiGateway, AiGateway>();
    // Lanza programas del equipo: solo existe en local.
    builder.Services.AddSingleton<IIacRunner>(s => new LocalIacRunner(
        IacToolPaths.Detect,
        FileProjectStore.TerraformCache,
        catalog: s.GetRequiredService<ICatalogUpdater>()
    ));
    builder.Services.AddSingleton<ICatalogUpdater>(s =>
    {
        var files = s.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider;
        return new AzureCatalog(FileProjectStore.CatalogFolder(root), async (id, ct) =>
        {
            var icon = files.GetFileInfo($"_content/ArchSimulator.Shared/icons/{id}.svg");
            if (!icon.Exists)
                return null;
            using var text = new StreamReader(icon.CreateReadStream());
            return await text.ReadToEndAsync(ct);
        });
    });
}

var app = builder.Build();
if (app.Environment.IsDevelopment())
    app.UseWebAssemblyDebugging();
else
    app.UseExceptionHandler("/error");

if (azure)
    app.UseAzureMode();

// El mapa de importación de Blazor es un script en línea; lo que se impide es cargar o enviar datos a otros sitios.
var csp =
    "default-src 'self'; script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; "
    + "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'; connect-src 'self'"
    // La recarga en caliente usa otro puerto local.
    + (app.Environment.IsDevelopment() ? " ws://localhost:* wss://localhost:* http://localhost:*" : "");
app.Use(
    async (ctx, next) =>
    {
        var h = ctx.Response.Headers;
        h.XContentTypeOptions = "nosniff";
        h["Referrer-Policy"] = "no-referrer";
        h.XFrameOptions = "DENY";
        h.ContentSecurityPolicy = csp;
        await next();
    }
);
app.UseAntiforgery();

var assets = app.MapStaticAssets();
var api = app.MapArchApi(local: !azure);
var pages = app.MapRazorComponents<App>()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(ArchSimulator.Shared._Imports).Assembly, typeof(ArchSimulator.Web.Client._Imports).Assembly);
app.Map("/error", () => Results.Problem("Error interno.")).DisableAntiforgery();
if (azure)
{
    assets.AllowAnonymous();
    api.RequireAuthorization();
    pages.RequireAuthorization();
    app.MapGet("/healthz", () => "ok").AllowAnonymous();
    app.MapGet("/login", () => Results.Challenge(new() { RedirectUri = "/" })).AllowAnonymous();
}
app.Run();

public partial class Program;
