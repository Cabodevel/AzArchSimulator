using ArchSimulator.Ai;
using ArchSimulator.Ai.Local;
using ArchSimulator.Ai.Prices;
using ArchSimulator.Ai.Updates;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Shared;
using Microsoft.Extensions.Logging;

namespace ArchSimulator;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        builder.Services.AddMauiBlazorWebView();
        builder.Services.AddSingleton<HostEvents>();

        var root = Environment.GetEnvironmentVariable("ARCHSIMULATOR_DATA") ?? FileProjectStore.DefaultRoot;
        var store = new FileProjectStore(root);
        builder.Services.AddSingleton<ICostEstimator>(_ => new AzurePrices(FileProjectStore.PriceCache(root)));
        builder.Services.AddSingleton<IProjectStore>(store);
        var catalog = new AzureCatalog(FileProjectStore.CatalogFolder(root), AppIcon);
        builder.Services.AddSingleton<ICatalogUpdater>(catalog);
#if ANDROID
        // Sin IA ni compilación: dependen de programas de escritorio.
        builder.Services.AddSingleton(new HostFeatures(Assistant: false, FileSharer.ShareAsync));
        builder.Services.AddSingleton<IIacRunner, NoIacRunner>();
#else
        builder.Services.AddSingleton(new HostFeatures());
        builder.Services.AddSingleton<IAiSettingsStore>(store);
        builder.Services.AddSingleton(new AiHostOptions(true, LocalCredential.Get, "tu sesión de Entra ID"));
        builder.Services.AddSingleton<IAiGateway, AiGateway>();
        builder.Services.AddSingleton<IIacRunner>(new LocalIacRunner(IacToolPaths.Detect, FileProjectStore.TerraformCache, catalog: catalog));
#endif

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }

    private static async Task<string?> AppIcon(string service, CancellationToken ct)
    {
        try
        {
            await using var file = await FileSystem.OpenAppPackageFileAsync($"wwwroot/_content/ArchSimulator.Shared/icons/{service}.svg");
            using var text = new StreamReader(file);
            return await text.ReadToEndAsync(ct);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
