using ArchSimulator.Core.Abstractions;
using ArchSimulator.Shared;
using ArchSimulator.Web.Client;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.Services.AddSingleton(_ => new HttpClient { BaseAddress = new(builder.HostEnvironment.BaseAddress), Timeout = Timeout.InfiniteTimeSpan });
builder.Services.AddSingleton(new HostFeatures());
builder.Services.AddSingleton<HostEvents>();
builder.Services.AddSingleton<HttpServices>();
builder.Services.AddSingleton<IProjectStore>(s => s.GetRequiredService<HttpServices>());
builder.Services.AddSingleton<IAiGateway>(s => s.GetRequiredService<HttpServices>());
builder.Services.AddSingleton<IIacRunner>(s => s.GetRequiredService<HttpServices>());
builder.Services.AddSingleton<ICostEstimator>(s => s.GetRequiredService<HttpServices>());
builder.Services.AddSingleton<ICatalogUpdater>(s => s.GetRequiredService<HttpServices>());
await builder.Build().RunAsync();
