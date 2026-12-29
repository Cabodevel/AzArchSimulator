using ArchSimulator.Ai;
using ArchSimulator.Ai.Local;
using ArchSimulator.Core.Abstractions;
using Microsoft.Extensions.Logging;

namespace ArchSimulator;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
            });

        builder.Services.AddMauiBlazorWebView();

        // Windows habla directamente con la IA. En móvil estas interfaces usarán el servidor web.
        var store = new FileProjectStore(Environment.GetEnvironmentVariable("ARCHSIMULATOR_DATA") ?? FileProjectStore.DefaultRoot);
        builder.Services.AddSingleton<IProjectStore>(store);
        builder.Services.AddSingleton<IAiSettingsStore>(store);
        builder.Services.AddSingleton(new AiHostOptions(true, LocalCredential.Get, "tu sesión de Entra ID"));
        builder.Services.AddSingleton<IAiGateway, AiGateway>();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
