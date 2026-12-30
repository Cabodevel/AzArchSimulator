using System.Net;
using System.Security.Claims;
using System.Xml.Linq;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Web;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace ArchSimulator.Tests;

public sealed class WebTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();

    public void Dispose() => _dir.Delete(true);

    private static HttpClient Client(WebApplicationFactory<Program> f, bool header = true)
    {
        var c = f.CreateClient(new() { AllowAutoRedirect = false });
        if (header)
            c.DefaultRequestHeaders.Add("X-ArchSimulator", "1");
        return c;
    }

    private sealed class App(Action<IWebHostBuilder> configure) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => configure(builder);
    }

    private static App Azure() =>
        new(b =>
        {
            const string id = "11111111-1111-1111-1111-111111111111";
            foreach (
                var (k, v) in new Dictionary<string, string>
                {
                    ["Mode"] = "Azure",
                    ["ManagedIdentityClientId"] = id,
                    ["Storage:BlobEndpoint"] = "https://x.blob.core.windows.net",
                    ["Foundry:Endpoint"] = "https://x.services.ai.azure.com",
                    ["Foundry:Deployment"] = "d",
                    ["Foundry:Auth"] = "User",
                    ["AzureAd:Instance"] = "https://login.microsoftonline.com/",
                    ["AzureAd:TenantId"] = id,
                    ["AzureAd:ClientId"] = id,
                }
            )
                b.UseSetting(k, v);
            b.ConfigureTestServices(s =>
            {
                // Sin red: al arrancar, ASP.NET leería las claves de un Storage que aquí no existe.
                s.PostConfigure<KeyManagementOptions>(o => o.XmlRepository = new MemoryKeys());
                s.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
                s.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
                    o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(
                        new() { AuthorizationEndpoint = "https://login.microsoftonline.com/authorize", Issuer = "https://i" }
                    )
                );
            });
        });

    [Theory]
    [InlineData("/api/projects")]
    [InlineData("/api/rules")]
    [InlineData("/api/ai/providers")]
    public async Task Desplegada_exige_login_en_la_api(string url)
    {
        using var f = Azure();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(f).GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Los_precios_exigen_login_y_consultas_validas()
    {
        const string bad = """[{"service":"Otro","region":"spaincentral"}]""";
        static StringContent Body() => new(bad, System.Text.Encoding.UTF8, "application/json");
        using var azure = Azure();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(azure).PostAsync("/api/prices", Body())).StatusCode);
        using var local = new App(b => b.UseSetting("DataDir", _dir.FullName));
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(local, false).PostAsync("/api/prices", Body())).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Client(local).PostAsync("/api/prices", Body())).StatusCode);
    }

    [Fact]
    public async Task Desplegada_lleva_al_login_y_no_registra_modelos_locales()
    {
        using var f = Azure();
        var r = await Client(f).GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.StartsWith("https://login.microsoftonline.com/authorize", r.Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.OK, (await Client(f).GetAsync("/healthz")).StatusCode);
        using var scope = f.Services.CreateScope();
        Assert.Equal(["foundry"], (await scope.ServiceProvider.GetRequiredService<IAiGateway>().ProvidersAsync()).Select(p => p.Id));
    }

    [Fact]
    public async Task Local_rechaza_peticiones_de_otras_paginas()
    {
        using var f = new App(b => b.UseSetting("DataDir", _dir.FullName));
        Assert.Equal(HttpStatusCode.OK, (await Client(f).GetAsync("/api/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(f, false).GetAsync("/api/projects")).StatusCode);
        foreach (var (h, v) in new[] { ("Origin", "https://evil.com"), ("Sec-Fetch-Site", "cross-site") })
        {
            var c = Client(f);
            c.DefaultRequestHeaders.Add(h, v);
            Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/api/projects")).StatusCode);
        }
    }

    [Fact]
    public async Task Actualizar_los_datos_solo_existe_en_local()
    {
        using var local = new App(b => b.UseSetting("DataDir", _dir.FullName));
        Assert.Equal(HttpStatusCode.OK, (await Client(local).GetAsync("/api/catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(local, false).GetAsync("/api/catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Client(local).PostAsync("/api/catalog/check?region=a'b", null)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Client(local).PostAsync("/api/catalog/apply?id=x", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Client(local).PostAsync("/api/catalog/reset", null)).StatusCode);
        using var azure = Azure();
        Assert.Null(azure.Services.GetService<ICatalogUpdater>());
        Assert.DoesNotContain(azure.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(), e =>
            e.RoutePattern.RawText!.Contains("catalog")
        );
    }

    [Fact]
    public async Task Comprobar_el_codigo_solo_existe_en_local()
    {
        using var local = new App(b => b.UseSetting("DataDir", _dir.FullName));
        Assert.Equal(HttpStatusCode.OK, (await Client(local).GetAsync("/api/iac/tools")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(local, false).GetAsync("/api/iac/tools")).StatusCode);
        using var azure = Azure();
        Assert.Null(azure.Services.GetService<IIacRunner>());
        Assert.DoesNotContain(azure.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(), e =>
            e.RoutePattern.RawText!.Contains("iac")
        );
    }

    [Fact]
    public async Task Las_paginas_no_pueden_cargar_ni_enviar_nada_a_otros_sitios()
    {
        using var f = new App(b => b.UseEnvironment("Production").UseSetting("DataDir", _dir.FullName));
        var csp = (await Client(f).GetAsync("/healthz")).Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'self'", csp);
        Assert.EndsWith("connect-src 'self'", csp);
    }

    [Fact]
    public void Cada_usuario_tiene_su_prefijo()
    {
        static ClaimsPrincipal U(string tid, string oid) => new(new ClaimsIdentity([new("tid", tid), new("oid", oid)], "x"));
        string t = Guid.NewGuid().ToString(),
            a = Guid.NewGuid().ToString(),
            b = Guid.NewGuid().ToString();
        Assert.NotEqual(BlobProjectStore.Prefix(U(t, a)), BlobProjectStore.Prefix(U(t, b)));
        Assert.Throws<UserFacingException>(() => BlobProjectStore.Prefix(null));
        Assert.Throws<UserFacingException>(() => BlobProjectStore.Prefix(U(t, "../" + a)));
    }

    private sealed class MemoryKeys : IXmlRepository
    {
        private readonly List<XElement> _keys = [];

        public IReadOnlyCollection<XElement> GetAllElements() => _keys;

        public void StoreElement(XElement element, string friendlyName) => _keys.Add(element);
    }
}
