using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using ArchSimulator.Ai.Updates;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Iac;
using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public sealed class CatalogUpdateTests : IDisposable
{
    private const string NewId = "11111111-2222-3333-4444-555555555555",
        Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M0 0h1\"/></svg>",
        NewSvg = "<svg xmlns=\"http://www.w3.org/2000/svg\"><path d=\"M9 9h9\"/></svg>";
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();

    public void Dispose() => _dir.Delete(true);

    /// <summary>Páginas de Microsoft en pequeño, con el mismo formato.</summary>
    private sealed class Microsoft : HttpMessageHandler
    {
        public Dictionary<string, string> Roles { get; } = new(RoleCatalog.Ids);
        public Dictionary<string, string[]> Actions { get; } = [];
        public string RoleText { get; set; } = "";
        public string ZipUrl { get; set; } = "https://arch-center.azureedge.net/icons/Azure_Public_Service_Icons_V99.zip";
        public byte[] Zip { get; set; } = Pack(s => s.Id == "vm" ? NewSvg : Svg);
        public List<object> Prices { get; } =
        [
            new { serviceName = "Azure App Service", skuName = "P1 v3" },
            new { serviceName = "Azure App Service", skuName = "P5mv3" },
            new { serviceName = "Azure App Service", skuName = "SNI SSL" },
            new { serviceName = "VPN Gateway", skuName = "VpnGw1" },
            new { serviceName = "Redis Cache", armSkuName = "Azure_Managed_Redis_Memory_Optimized_M700" },
        ];
        public string Next { get; set; } = "";
        public string[] Regions { get; set; } = RegionCatalog.Lines;
        public string[] Models { get; set; } = ModelCatalog.Lines;
        public Func<string, string> Edit { get; set; } = page => page;
        public string? Down { get; set; }
        public List<Uri> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var u = request.RequestUri!;
            lock (Calls)
                Calls.Add(u);
            if (Down is not null && u.Host.Contains(Down, StringComparison.Ordinal))
                return Task.FromResult(Reply(HttpStatusCode.ServiceUnavailable));
            HttpContent body =
                u.Host == "prices.azure.com" ? new StringContent(JsonSerializer.Serialize(new { Items = Items(u), NextPageLink = Next }))
                : u.AbsolutePath.EndsWith("/built-in-roles", StringComparison.Ordinal)
                    ? new StringContent("[a](built-in-roles/compute#x) [b](built-in-roles/storage#y) [c](built-in-roles/compute#z)")
                : u.AbsolutePath.EndsWith("/built-in-roles/compute", StringComparison.Ordinal)
                    ? new StringContent(RoleText + string.Join('\n', Roles.Select(Block)))
                : u.AbsolutePath.EndsWith("/built-in-roles/storage", StringComparison.Ordinal) ? new StringContent("Sin roles.\n```json\n{ \"otro\": 1 }\n```")
                : u.AbsolutePath.Contains("/icons/", StringComparison.Ordinal) && u.Host == "learn.microsoft.com" ? new StringContent($"[Descargar]({ZipUrl})")
                : u.AbsolutePath.EndsWith("/regions-list", StringComparison.Ordinal) ? new StringContent(Edit(RegionPage()))
                : u.AbsolutePath.EndsWith("/models-sold-directly-by-azure-region-availability", StringComparison.Ordinal)
                    ? new StringContent(Edit(ModelPage(Models.Where(l => !l.StartsWith("claude", StringComparison.Ordinal)))))
                : u.AbsolutePath.EndsWith("/models-from-partners", StringComparison.Ordinal)
                    ? new StringContent(ModelPage(Models.Where(l => l.StartsWith("claude", StringComparison.Ordinal))))
                : new ByteArrayContent(Zip);
            return Task.FromResult(Reply(HttpStatusCode.OK, body));
        }

        // La respuesta la cierra el HttpClient que la recibe.
        private static HttpResponseMessage Reply(HttpStatusCode status, HttpContent? body = null) => new(status) { Content = body };

        private string RegionPage()
        {
            var tabs = new Dictionary<string, string>
            {
                ["Europa"] = "Europe",
                ["América"] = "Americas",
                ["Asia-Pacífico"] = "Asia Pacific",
                ["Oriente Medio"] = "Middle East",
                ["África"] = "Africa",
            };
            return string.Join(
                '\n',
                Regions
                    .Select(l => l.Split('|'))
                    .Select(f =>
                        $"# [{tabs[f[3]]}](#tab/x)\n| Region | Availability zones | Paired region | Physical location | Geography | Programmatic name |\n| --- | --- | --- | --- | --- | --- |\n"
                        + $"| {(f[5] == "restricted" ? "![Icon that shows that access to this region is restricted.](a.svg) " : f[5] == "preview" ? "![Icon that shows that this region is coming soon.](b.svg) " : "")}{f[1]} | 3 | N/A | X | Somewhere | {f[0]} |"
                    )
            );
        }

        private static string ModelPage(IEnumerable<string> lines)
        {
            var titles = new Dictionary<string, string>
            {
                ["globalStandard"] = "Global Standard",
                ["dataZoneStandard"] = "Data Zone Standard",
                ["standard"] = "Standard/Regional",
                ["globalProvisioned"] = "Global Provisioned Managed",
                ["dataZoneProvisioned"] = "Data Zone Provisioned Managed",
                ["provisioned"] = "Regional Provisioned Managed",
            };
            return string.Join(
                '\n',
                lines
                    .Select(l => l.Split('|'))
                    .Select(f =>
                        $"## {titles[f[2]]}\n| **Model** | **Version** | {string.Join(" | ", f[3].Split(',').Select(r => $"**{r}**"))} |\n| --- | --- |{string.Concat(f[3].Split(',').Select(_ => " --- |"))}\n"
                        + $"| {f[0]} | {f[1]} |{string.Concat(f[3].Split(',').Select(_ => " ✅ |"))}\n"
                    )
            );
        }

        private List<object> Items(Uri u) =>
            Uri.UnescapeDataString(u.Query).Contains("Virtual Machines", StringComparison.Ordinal)
                ?
                [
                    new { serviceName = "Virtual Machines", armSkuName = "Standard_D4s_v5" },
                    new { serviceName = "Virtual Machines", armSkuName = "Standard_Z9_v9" },
                ]
                : Prices;

        private string Block(KeyValuePair<string, string> r) =>
            "```json\n"
            + JsonSerializer.Serialize(
                new
                {
                    name = r.Value,
                    permissions = new[]
                    {
                        new { actions = Actions.GetValueOrDefault(r.Key, ["Microsoft.Authorization/*/read"]), dataActions = Array.Empty<string>() },
                    },
                    roleName = r.Key,
                }
            )
            + "\n```\n";
    }

    private static byte[] Pack(Func<ServiceDefinition, string> svg, int max = int.MaxValue)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var s in ServiceCatalog.All.Where(s => s.Icon.Length > 0).DistinctBy(s => s.Icon).Take(max))
            {
                using var w = new StreamWriter(zip.CreateEntry($"../../x/{s.Icon}-icon-service-X.svg").Open());
                w.Write(svg(s));
            }
        return ms.ToArray();
    }

    private AzureCatalog Updater(HttpMessageHandler web) => new(_dir.FullName, (_, _) => Task.FromResult<string?>(Svg + "\r\n"), web);

    private static Microsoft WithNews()
    {
        var web = new Microsoft();
        web.Roles["Virtual Machine Rebooter"] = NewId;
        web.Actions["Virtual Machine Rebooter"] = ["Microsoft.Authorization/*/read", "Microsoft.Compute/virtualMachines/restart/action"];
        var id = web.Roles["Virtual Machine Contributor"];
        web.Roles.Remove("Virtual Machine Contributor");
        web.Roles["VM Contributor"] = id;
        web.Roles.Remove("Website Contributor");
        return web;
    }

    [Fact]
    public async Task Sin_novedades_no_hay_nada_que_aplicar()
    {
        using var web = new Microsoft { Zip = Pack(_ => Svg) };
        web.Prices.Clear();
        using var u = Updater(web);
        var check = await u.CheckAsync(null, TestContext.Current.CancellationToken);
        Assert.Empty(check.Problems);
        Assert.Empty(check.Changes);
        Assert.Equal("", check.Id);
    }

    [Fact]
    public async Task Buscar_no_aplica_y_aplicar_se_conserva_al_volver_a_abrir()
    {
        var ct = TestContext.Current.CancellationToken;
        using var web = WithNews();
        using var u = Updater(web);
        var check = await u.CheckAsync("spaincentral", ct);
        Assert.Empty(check.Problems);
        Assert.Contains(check.Changes, c =>
            c is { Kind: UpdateKind.Added, Group: "Roles" } && c.Text.StartsWith("Virtual Machine Rebooter (", StringComparison.Ordinal)
        );
        Assert.Contains(check.Changes, c => c is { Kind: UpdateKind.Changed, Text: "Virtual Machine Contributor se llama ahora VM Contributor" });
        Assert.Contains(check.Changes, c => c is { Kind: UpdateKind.Removed, Text: "Website Contributor" });
        Assert.Contains(check.Changes, c => c.Group == "Planes" && c.Text.EndsWith(": P5mv3", StringComparison.Ordinal));
        Assert.Contains(check.Changes, c => c.Group == "Planes" && c.Text.Contains("MemoryOptimized_M700", StringComparison.Ordinal));
        Assert.Single(check.Changes, c => c.Group == "Iconos");
        Assert.Same(CatalogData.Empty, await u.LoadAsync(ct));

        await u.ApplyAsync(check.Id, ct);
        using var again = Updater(web);
        var data = (await again.LoadAsync(ct))!;
        Assert.Equal(NewSvg, Assert.Single(data.Icons).Value);
        Assert.Equal(["Standard_D4s_v5", "Standard_Z9_v9"], data.Plans[CatalogData.MachinePlans]);
        Assert.Empty((await again.CheckAsync("spaincentral", ct)).Changes);

        await again.ResetAsync(ct);
        Assert.Same(CatalogData.Empty, await again.LoadAsync(ct));
        await again.ResetAsync(ct);
    }

    [Fact]
    public async Task Solo_se_aplica_lo_que_se_ha_ensenado()
    {
        var ct = TestContext.Current.CancellationToken;
        using var web = WithNews();
        using var u = Updater(web);
        await u.CheckAsync(null, ct);
        await Assert.ThrowsAsync<UserFacingException>(() => u.ApplyAsync("otro", ct));
        await Assert.ThrowsAsync<UserFacingException>(() => u.CheckAsync("spain' or 1 eq 1", ct));
    }

    [Theory]
    [InlineData("learn", "Roles")]
    [InlineData("prices", "Planes")]
    [InlineData("azureedge", "Iconos")]
    public async Task Una_fuente_caida_no_estropea_las_demas_ni_lo_que_habia(string down, string group)
    {
        var ct = TestContext.Current.CancellationToken;
        using var web = WithNews();
        using var u = Updater(web);
        var before = await u.ApplyAsync((await u.CheckAsync("spaincentral", ct)).Id, ct);
        web.Down = down;
        web.Roles["Otro rol"] = "99999999-2222-3333-4444-555555555555";
        web.Prices.Add(new { serviceName = "Azure App Service", skuName = "P4mv3" });
        web.Zip = Pack(_ => NewSvg);
        var check = await u.CheckAsync("spaincentral", ct);
        Assert.NotEmpty(check.Problems);
        Assert.DoesNotContain(check.Changes, c => c.Group == group);
        Assert.NotEmpty(check.Changes);
        var after = await u.ApplyAsync(check.Id, ct);
        if (group == "Roles")
            Assert.Equal(before.Roles, after.Roles);
        if (group == "Iconos")
            Assert.Equal(before.Icons, after.Icons);
    }

    public static TheoryData<string> Broken() =>
        [
            "pocos roles",
            "rol sin GUID",
            "zip dañado",
            "pocos iconos",
            "svg enorme",
            "no es svg",
            "svg con entidades",
            "host ajeno",
            "sin https",
            "página ajena",
            "precios sin lista",
            "faltan regiones",
            "región rara",
            "faltan modelos",
            "columna de modelos rara",
        ];

    [Theory]
    [MemberData(nameof(Broken))]
    public async Task Una_respuesta_sospechosa_se_rechaza(string what)
    {
        var ct = TestContext.Current.CancellationToken;
        using var web = new Microsoft { Zip = Pack(_ => Svg) };
        web.Prices.Clear();
        switch (what)
        {
            case "pocos roles":
                foreach (var r in web.Roles.Keys.Skip(100).ToList())
                    web.Roles.Remove(r);
                break;
            case "rol sin GUID":
                web.Roles["Malo"] = "../../x";
                break;
            case "zip dañado":
                web.Zip = [1, 2, 3];
                break;
            case "pocos iconos":
                web.Zip = Pack(_ => Svg, 5);
                break;
            case "svg enorme":
                // Comprimido no ocupa casi nada.
                web.Zip = Pack(_ => $"<svg>{new string(' ', AzureCatalog.MaxSvg)}</svg>");
                break;
            case "no es svg":
                web.Zip = Pack(_ => "<html/>");
                break;
            case "svg con entidades":
                web.Zip = Pack(_ => "<!DOCTYPE svg [<!ENTITY a \"b\">]><svg>&a;</svg>");
                break;
            case "host ajeno":
                web.ZipUrl = "https://example.com/Azure_Public_Service_Icons_V99.zip";
                break;
            case "sin https":
                web.ZipUrl = "http://arch-center.azureedge.net/Azure_Public_Service_Icons_V99.zip";
                break;
            case "página ajena":
                web.Next = "https://example.com/";
                break;
            case "faltan regiones":
                web.Regions = [.. web.Regions.Take(20)];
                break;
            case "región rara":
                web.Edit = p => p.Replace("| Spain Central |", "| <b>Spain</b> |", StringComparison.Ordinal);
                break;
            case "faltan modelos":
                web.Models = [.. web.Models.Where(l => !l.Contains("|provisioned|", StringComparison.Ordinal))];
                break;
            case "columna de modelos rara":
                web.Edit = p => p.Replace("| **Version** |", "| **Lifecycle** |", StringComparison.Ordinal);
                break;
            case "precios sin lista":
                web.Next = "https://prices.azure.com/api/retail/prices?otra";
                break;
        }
        using var u = Updater(web);
        var check = await u.CheckAsync(null, ct);
        Assert.Single(check.Problems);
        Assert.Empty(check.Changes);
        Assert.DoesNotContain(web.Calls, c => c.Host == "example.com" || c.Scheme != "https");
    }

    [Fact]
    public async Task Los_modelos_y_regiones_nuevos_se_ensenan_y_se_ofrecen()
    {
        var ct = TestContext.Current.CancellationToken;
        using var web = new Microsoft { Zip = Pack(_ => Svg) };
        web.Prices.Clear();
        web.Regions = [.. web.Regions, "atlantisnorth|Atlantis North|x|Europa||"];
        web.Models =
        [
            .. web.Models.Select(l => l.StartsWith("gpt-5.1|2025-11-13|standard|", StringComparison.Ordinal) ? l + ",spaincentral" : l),
            "gpt-99|2027-01-01|standard|spaincentral",
        ];
        using var u = Updater(web);
        var a = Templates.All.First(t => t.Id == "agent-rag").Create();
        var before = new Core.Rules.Evaluator().Evaluate(a, new DateOnly(2026, 12, 31));
        var check = await u.CheckAsync(null, ct);
        Assert.Empty(check.Problems);
        Assert.Equal(
            [
                (UpdateKind.Added, "Atlantis North, Somewhere (atlantisnorth)"),
                (UpdateKind.Changed, "gpt-5.1 2025-11-13, Standard: ahora en Spain Central"),
                (UpdateKind.Added, "gpt-99 2027-01-01, Standard: Spain Central"),
            ],
            check.Changes.Select(c => (c.Kind, c.Text))
        );
        var data = await u.ApplyAsync(check.Id, ct);
        Assert.Contains("atlantisnorth", Suggestions.For(a, "foundry", ServiceCatalog.Get("foundryAccount").Prop("region")!, data).SelectMany(g => g.Values));
        Assert.Contains("gpt-99 2027-01-01", Suggestions.For(a, "model", ServiceCatalog.Get("foundryModel").Prop("model")!, data).SelectMany(g => g.Values));
        Assert.Equal(before.Verdict, new Core.Rules.Evaluator().Evaluate(a, new DateOnly(2026, 12, 31)).Verdict);
    }

    [Fact]
    public async Task Del_diseno_solo_sale_la_region()
    {
        using var web = WithNews();
        using var u = Updater(web);
        await u.CheckAsync(null, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(web.Calls, c => c.Query.Contains("Virtual", StringComparison.Ordinal));
        await u.CheckAsync("spaincentral", TestContext.Current.CancellationToken);
        Assert.Contains(web.Calls, c => c.Query.Contains("spaincentral", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{\"roles\":null,\"base\":\"x\"}")]
    [InlineData("{\"base\":\"de otra versión\",\"icons\":{\"vm\":\"<svg/>\"}}")]
    public async Task Un_archivo_danado_o_de_otra_version_no_se_usa(string text)
    {
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(Path.Join(_dir.FullName, "datos.json"), text, ct);
        using var web = new Microsoft();
        using var u = Updater(web);
        Assert.Same(CatalogData.Empty, await u.LoadAsync(ct));
    }

    [Fact]
    public async Task Las_listas_ofrecen_lo_nuevo_y_quitan_lo_retirado()
    {
        var ct = TestContext.Current.CancellationToken;
        using var web = WithNews();
        using var u = Updater(web);
        var data = await u.ApplyAsync((await u.CheckAsync("spaincentral", ct)).Id, ct);
        List<string> Offered(string service) => [.. RoleCatalog.For(service, data).SelectMany(g => g.Values)];
        Assert.Contains("Virtual Machine Rebooter", Offered("vm"));
        Assert.Contains("VM Contributor", Offered("vm"));
        Assert.DoesNotContain("Virtual Machine Contributor", Offered("vm"));
        Assert.DoesNotContain("Website Contributor", Offered("appService"));
        // Los permisos de Cosmos DB no son roles de Azure: no pueden faltar en la lista.
        Assert.Equal(RoleCatalog.For("cosmosDb")[0].Values, RoleCatalog.For("cosmosDb", data)[0].Values);

        var a = new ArchBuilder("t").Node("k", "aks").Node("app", "appService").Arch;
        var size = Suggestions.For(a, "k", ServiceCatalog.Get("aks").Prop("nodeSize")!, data);
        Assert.Equal(["Habituales", "Otros tamaños en spaincentral"], size.Select(g => g.Title));
        Assert.Equal(["Standard_Z9_v9"], size[1].Values);
        Assert.Equal(["P5mv3"], Suggestions.For(a, "app", ServiceCatalog.Get("appService").Prop("sku")!, data)[1].Values);
    }

    [Theory]
    [InlineData("Virtual Machine Rebooter", "Virtual Machine Rebooter", NewId)]
    [InlineData("Virtual Machine Contributor", "VM Contributor", null)]
    [InlineData("Un rol propio", "Un rol propio", null)]
    public async Task Al_exportar_salen_el_nombre_y_el_identificador_actuales(string role, string name, string? id)
    {
        var ct = TestContext.Current.CancellationToken;
        using var web = WithNews();
        using var u = Updater(web);
        var data = await u.ApplyAsync((await u.CheckAsync(null, ct)).Id, ct);
        var a = new ArchBuilder("t").Node("rg", "resourceGroup").Node("app", "managedIdentity", "rg").Node("kv", "keyVault", "rg").Arch;
        a.Links.Add(
            new Link
            {
                Id = "l",
                From = "app",
                To = "kv",
                Kind = LinkKind.Rbac,
                Props = { ["role"] = role },
            }
        );
        string Code(IacFormat f) => string.Join('\n', IacExporter.Export(a, new IacOptions(f) { Roles = data.Roles }).Files.Select(x => x.Content));
        Assert.Contains(
            $"role_definition_name = \"{name}\"",
            System.Text.RegularExpressions.Regex.Replace(Code(IacFormat.Terraform), " +=", " ="),
            StringComparison.Ordinal
        );
        if (role != "Un rol propio")
            Assert.Contains(id ?? RoleCatalog.Ids[role], Code(IacFormat.Bicep), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Actualizar_no_cambia_ningun_veredicto()
    {
        var ct = TestContext.Current.CancellationToken;
        using var web = WithNews();
        using var u = Updater(web);
        var data = await u.ApplyAsync((await u.CheckAsync("spaincentral", ct)).Id, ct);
        foreach (var t in Templates.All)
        {
            var state = new EditorState();
            state.Open(t.Create());
            string Report() =>
                string.Join('\n', state.Report.Findings.Select(f => $"{f.Rule.Id} {string.Join(",", f.Check.Elements)} {f.Check.Status}"))
                + state.Report.Verdict;
            var before = Report();
            var saved = ArchJson.Serialize(state.Arch);
            state.SetCatalog(data);
            state.Evaluate();
            Assert.Equal(before, Report());
            Assert.Equal(saved, ArchJson.Serialize(state.Arch));
        }
    }

    [Fact]
    public void Un_icono_actualizado_va_incrustado_y_el_resto_sale_de_la_app()
    {
        var state = new EditorState();
        state.SetCatalog(new() { Icons = { ["vm"] = Svg } });
        Assert.StartsWith("data:image/svg+xml", state.Icon("vm"), StringComparison.Ordinal);
        Assert.Equal("_content/ArchSimulator.Shared/icons/sqlDatabase.svg", state.Icon("sqlDatabase"));
        state.SetCatalog(CatalogData.Empty);
        Assert.Equal("_content/ArchSimulator.Shared/icons/vm.svg", state.Icon("vm"));
    }

    [Fact]
    public void Los_proveedores_apuntan_a_servicios_del_catalogo()
    {
        foreach (
            var p in new[]
            {
                "Compute",
                "Web",
                "Storage",
                "KeyVault",
                "Security",
                "Devices",
                "Cache",
                "App",
                "Sql",
                "CognitiveServices",
                "DesktopVirtualization",
                "SignalRService",
                "RecoveryServices",
                "DataFactory",
            }
        )
        {
            var on = RoleCatalog.ServicesFor([$"Microsoft.{p}/x/read", "Microsoft.Authorization/*/read"]);
            Assert.NotEmpty(on);
            Assert.All(on, s => Assert.NotNull(ServiceCatalog.Find(s)));
        }
        Assert.Equal(["azureFiles"], RoleCatalog.ServicesFor(["Microsoft.Storage/storageAccounts/fileServices/read"]));
        Assert.Empty(RoleCatalog.ServicesFor(["Microsoft.Compute/x", "Microsoft.Network/y"]));
    }
}
