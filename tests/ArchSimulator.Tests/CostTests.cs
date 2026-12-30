using System.Net;
using System.Text.Json;
using ArchSimulator.Ai.Prices;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Cost;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Reports;
using ArchSimulator.Core.Rules;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

/// <summary>Usa respuestas grabadas de la API de precios (diciembre de 2026, spaincentral): los tests no salen a la red.</summary>
public sealed class CostTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    private readonly Recorded _api = new();
    private readonly Clock _clock = new();
    private readonly AzurePrices _prices;

    public CostTests() => _prices = new(_dir.FullName, _api, _clock);

    public void Dispose()
    {
        _prices.Dispose();
        _api.Dispose();
        _dir.Delete(true);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 30, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Aplica el filtro de la dirección a los precios grabados, como la API.</summary>
    private sealed class Recorded : HttpMessageHandler
    {
        private static readonly List<Dictionary<string, JsonElement>> Items = Load();
        public List<string> Calls { get; } = [];
        public Func<HttpResponseMessage>? Fail { get; set; }

        private static List<Dictionary<string, JsonElement>> Load()
        {
            using var s = typeof(CostTests).Assembly.GetManifestResourceStream("precios.json")!;
            return JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(s)!;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
            Calls.Add(url);
            if (Fail is { } fail)
                return Task.FromResult(fail());
            bool Match(Dictionary<string, JsonElement> i, string field) =>
                !url.Contains($"{field} eq ", StringComparison.Ordinal) || url.Contains($"{field} eq '{i[field].GetString()}'", StringComparison.Ordinal);
            var found = Items.Where(i => Match(i, "serviceName") && Match(i, "armRegionName") && Match(i, "armSkuName"));
            return Task.FromResult(Json(JsonSerializer.Serialize(new { Items = found, NextPageLink = (string?)null })));
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static ArchBuilder B(string? region = "spaincentral")
    {
        var b = new ArchBuilder("t");
        b.Arch.Meta.PrimaryRegion = region;
        return b;
    }

    private async Task<CostReport> Estimate(Architecture a) => CostReport.Of(a, await _prices.PricesAsync(CostReport.Queries(a)));

    private async Task<NodeCost> One(string service, params string[] props) =>
        Assert.Single((await Estimate(B().Node("n", service, null, "n", props).Arch)).Nodes);

    // Precio de la hora x cantidad x 730, a mano desde la lista grabada.
    [Theory]
    [InlineData("vpnGateway", 0.492229 * 730, "sku=VpnGw2AZ")]
    [InlineData("vpnGateway", 0.032815 * 730, "sku=Basic")]
    [InlineData("expressRouteGateway", 0.329064 * 730, "sku=ErGw1AZ")]
    [InlineData("azureFirewall", 1.595187 * 730, "sku=Premium")]
    [InlineData("azureFirewall", (1.139419 + 0.004558) * 730, "sku=Standard", "publicIp=true")]
    [InlineData("applicationGateway", 0.426599 * 730, "sku=WAF_v2")]
    [InlineData("bastion", 0.264345 * 730, "sku=Standard")]
    [InlineData("natGateway", 0.041019 * 730, "sku=StandardV2")]
    [InlineData("privateEndpoint", 0.009115 * 730)]
    [InlineData("loadBalancer", 0.022788 * 730, "sku=Standard")]
    [InlineData("ddosProtection", 3.675546 * 730)]
    [InlineData("dnsResolver", 164.076387)]
    [InlineData("privateDnsZone", 0.455768)]
    [InlineData("frontDoor", 300.806709, "sku=Premium")]
    [InlineData("appService", 0.173192 * 3 * 730, "sku=P1v4", "os=linux", "instances=3")]
    [InlineData("appService", 0.257053 * 730, "sku=P1v4", "os=windows", "instances=1")]
    [InlineData("appService", 0.162253 * 2 * 730, "sku=P1v3", "os=linux", "instances=2")]
    [InlineData("appService", 0, "sku=F1")]
    [InlineData("vm", 0.097534 * 2 * 730, "sku=Standard_D2s_v5", "os=linux", "instances=2")]
    [InlineData("vm", 0.181396 * 730, "sku=D2s_v5", "os=windows", "instances=1")]
    [InlineData("aks", (0.091154 + 0.097534 * 3) * 730, "sku=Standard", "nodeSize=Standard_D2s_v5", "instances=3")]
    [InlineData("aks", 0.546921 * 730, "sku=Premium")]
    [InlineData("sqlDatabase", (0.152627 + 0.091123) * 2 * 730, "sku=GP_Gen5_2", "zoneRedundant=false")]
    [InlineData("sqlDatabase", (0.152627 + 0.091576 + 0.091123) * 2 * 730, "sku=GP_Gen5_2", "zoneRedundant=true")]
    [InlineData("sqlDatabase", (0.305254 + 0.341826) * 4 * 730, "sku=BC_Gen5_4", "zoneRedundant=true")]
    [InlineData("sqlDatabase", 0.441092 * 730 / 24, "sku=S0")]
    [InlineData("sqlManagedInstance", (0.152627 + 0.091123) * 4 * 730 + 0.124744 * 224, "sku=GP_Gen5", "vcores=4", "storageGb=256", "zoneRedundant=false")]
    public async Task Calcula_el_precio_fijo(string service, double euros, params string[] props) => Assert.Equal(euros, (await One(service, props)).Amount, 4);

    [Fact]
    public async Task El_firewall_de_un_hub_usa_su_propio_medidor()
    {
        foreach (var sku in new[] { "Basic", "Standard", "Premium" })
        {
            var a = B().Node("w", "virtualWan", null, "w", "sku=Standard").Node("h", "virtualHub", "w").Node("f", "azureFirewall", "h", "f", "sku=" + sku).Arch;
            var r = await Estimate(a);
            Assert.All(r.Nodes, n => Assert.True(n.Known, n.Node.Name));
            Assert.Equal(["f", "h"], r.Nodes.Select(n => n.Node.Id));
        }
    }

    [Fact]
    public async Task El_consumo_sin_cantidad_no_suma_y_no_aparece_como_cero()
    {
        var a = B().Node("n", "natGateway", null, "n", "sku=Standard").Arch;
        var line = (await Estimate(a)).Nodes[0].Lines.Single(l => l.Usage == "dataGb");
        Assert.Null(line.Amount);
        Assert.Contains("indica la cantidad", line.Note);
        a.Nodes[0].Usage = new() { ["dataGb"] = 1000 };
        var r = await Estimate(a);
        Assert.Equal(0.041019 * (730 + 1000), r.Total, 4);
        // La IP pública del gateway sigue sin estar en el total, y se ve.
        Assert.Equal("IP pública", Assert.Single(r.Nodes[0].Lines, l => l.Amount is null).Label);
        a.Nodes[0].Usage!["dataGb"] = 0;
        Assert.Equal(0, (await Estimate(a)).Nodes[0].Lines.Single(l => l.Usage == "dataGb").Amount);
    }

    [Fact]
    public async Task Cada_tramo_paga_su_precio()
    {
        var a = B().Node("n", "trafficManager").Arch;
        a.Nodes[0].Usage = new() { ["queriesM"] = 1500 };
        Assert.Equal(1000 * 0.492229 + 500 * 0.341826, (await Estimate(a)).Total, 4);
    }

    [Fact]
    public async Task Si_encajan_dos_precios_distintos_no_elige()
    {
        var a = B().Node("n", "bastion", null, "n", "sku=Basic").Arch;
        var q = Assert.Single(CostReport.Queries(a));
        var p = (await _prices.PricesAsync([q]))[0].Prices.Single(x => x.Meter == "Basic Gateway");
        var line = CostReport.Of(a, [new(q, _clock.Now, [p, p with { Amount = 9 }])]).Nodes[0].Lines[0];
        Assert.Null(line.Amount);
        Assert.Contains("varios precios", line.Note);
        // Repetido con el mismo importe no hay duda.
        Assert.Equal(p.Amount * 730, CostReport.Of(a, [new(q, _clock.Now, [p, p])]).Total, 4);
    }

    [Theory]
    [InlineData("appService", "os", "sku=P1v4", "instances=2")]
    [InlineData("appService", "instances", "sku=P1v4", "os=linux")]
    [InlineData("vm", "sku", "os=linux", "instances=2")]
    [InlineData("aks", "nodeSize", "sku=Free")]
    [InlineData("azureFirewall", "sku")]
    [InlineData("sqlManagedInstance", "vcores", "sku=GP_Gen5")]
    public async Task Un_dato_sin_declarar_se_pide(string service, string key, params string[] props)
    {
        var n = await One(service, props);
        Assert.False(n.Complete);
        Assert.Contains(n.Lines, l => l.Missing == key && l.Amount is null);
    }

    [Fact]
    public async Task Un_plan_que_no_existe_se_explica()
    {
        var line = (await One("appService", "sku=P9v9", "os=linux", "instances=1")).Lines[0];
        Assert.Null(line.Amount);
        Assert.Contains("revisa el plan y la región", line.Note);
        Assert.Contains("no es un tamaño", (await One("vm", "sku=grande' or 1 eq 1", "os=linux", "instances=1")).Lines[0].Note);
    }

    [Theory]
    [InlineData(null, "Falta la región")]
    [InlineData("España'", "no es un código de región")]
    public async Task Sin_region_valida_no_pregunta(string? region, string why)
    {
        var a = B(region).Node("n", "bastion", null, "n", "sku=Basic").Arch;
        Assert.Empty(CostReport.Queries(a));
        Assert.Contains(why, (await Estimate(a)).Nodes[0].Lines[0].Note);
        Assert.Empty(_api.Calls);
    }

    [Fact]
    public async Task Solo_salen_la_region_el_servicio_y_el_tamano()
    {
        var a = B().Node("secreto-id", "vm", null, "nombre-secreto", "sku=Standard_D2s_v5", "os=linux", "instances=7", "ip=10.9.8.7").Arch;
        a.Name = "proyecto-secreto";
        a.Nodes[0].Usage = new() { ["dataGb"] = 987654 };
        await Estimate(a);
        var sent = Assert.Single(_api.Calls);
        Assert.StartsWith("https://prices.azure.com/api/retail/prices?", sent);
        Assert.Contains("armRegionName eq 'spaincentral'", sent);
        Assert.Contains("armSkuName eq 'Standard_D2s_v5'", sent);
        foreach (var x in new[] { "secreto", "10.9.8.7", "987654" })
            Assert.DoesNotContain(x, sent);
    }

    [Fact]
    public async Task Agrupa_las_consultas_y_las_recuerda_un_dia()
    {
        var a = Templates.All.First(t => t.Create().Nodes.Any(n => n.Service == "sqlDatabase")).Create();
        await Estimate(a);
        var calls = _api.Calls.Count;
        // Una por la región y las de los precios que no dependen de ella.
        Assert.InRange(calls, 1, 3);
        using var again = new AzurePrices(_dir.FullName, _api, _clock);
        Assert.True(CostReport.Of(a, await again.PricesAsync(CostReport.Queries(a))).Total > 0);
        Assert.Equal(calls, _api.Calls.Count);
        _clock.Now = _clock.Now.AddHours(25);
        await Estimate(a);
        Assert.Equal(calls * 2, _api.Calls.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "limita las consultas")]
    [InlineData(HttpStatusCode.InternalServerError, "No se ha podido consultar")]
    public async Task Si_la_lista_no_responde_se_dice_y_no_se_insiste(HttpStatusCode code, string text)
    {
        _api.Fail = () => new(code);
        var a = B()
            .Node("b", "bastion", null, "b", "sku=Basic")
            .Node("n", "natGateway")
            .Node("v", "vm", null, "v", "sku=Standard_D2s_v5", "os=linux", "instances=1")
            .Arch;
        var r = await Estimate(a);
        Assert.Single(_api.Calls);
        Assert.Equal((0, 0, null), (r.Total, r.Partial, r.At));
        Assert.Contains(text, Assert.Single(r.Problems));
        Assert.Contains(text, r.Nodes.Single(n => n.Node.Id == "b").Lines[0].Note);
    }

    [Fact]
    public async Task Sin_conexion_usa_los_precios_de_otro_dia_y_avisa()
    {
        var a = B().Node("b", "bastion", null, "b", "sku=Basic").Arch;
        var first = await Estimate(a);
        var read = _clock.Now;
        _clock.Now = read.AddDays(3);
        _api.Fail = () => throw new HttpRequestException("sin red");
        var later = await Estimate(a);
        Assert.Equal((first.Total, (DateTimeOffset?)read), (later.Total, later.At));
        Assert.Contains("otro día", Assert.Single(later.Problems));
    }

    [Theory]
    [InlineData("esto no es JSON")]
    [InlineData("{}")]
    [InlineData("""{"Items":[],"NextPageLink":"https://evil.example/api"}""")]
    public async Task Una_respuesta_rara_o_a_medias_no_da_precio(string body)
    {
        _api.Fail = () => Json(body);
        var r = await Estimate(B().Node("b", "bastion", null, "b", "sku=Basic").Arch);
        Assert.Equal(0, r.Total);
        Assert.Contains("no ha respondido bien", Assert.Single(r.Problems));
        Assert.All(_api.Calls, c => Assert.StartsWith("https://prices.azure.com/", c));
    }

    [Theory]
    [InlineData("Otro servicio", "spaincentral", null)]
    [InlineData("Azure Bastion", "x' or 'a' eq 'a", null)]
    [InlineData("Virtual Machines", "spaincentral", "D2' or 'a' eq 'a")]
    [InlineData("Virtual Machines", "spaincentral", null)]
    public async Task No_acepta_consultas_que_no_sean_de_la_aplicacion(string service, string region, string? size)
    {
        await Assert.ThrowsAsync<UserFacingException>(() => _prices.PricesAsync([new(service, region, size)]));
        Assert.Empty(_api.Calls);
    }

    [Fact]
    public async Task Dice_que_parte_del_diseno_esta_incluida()
    {
        var a = B()
            .Node("d", "dnsResolver")
            .Node("n", "natGateway")
            .Node("c", "cosmosDb")
            .Node("g", "nsg")
            .Node("u", "internet")
            .Node("r", "resourceGroup")
            .Arch;
        var r = await Estimate(a);
        Assert.Equal((1, 1, 1), (r.Complete, r.Partial, r.Unknown));
        Assert.Equal("c", Assert.Single(r.Pending).Id);
        Assert.StartsWith("De 3 elementos con coste", r.Coverage);
    }

    [Fact]
    public async Task El_editor_pregunta_solo_cuando_se_le_pide()
    {
        var s = new EditorState();
        s.Open(B().Node("n", "natGateway", null, "n", "sku=Standard").Arch);
        Assert.Null(s.Cost);
        await s.EstimateCostAsync(_prices);
        var before = s.Cost!.Total;
        s.SetUsage("n", "dataGb", 100);
        Assert.Equal(before + 4.1019, s.Cost!.Total, 4);
        s.Undo();
        Assert.Equal(before, s.Cost!.Total, 4);
        Assert.Single(_api.Calls);
        s.Open(new());
        Assert.Null(s.Cost);
    }

    [Fact]
    public void El_consumo_se_guarda_y_no_cambia_el_veredicto()
    {
        var a = Templates.All[0].Create();
        var today = new DateOnly(2026, 12, 30);
        var verdict = new Evaluator([]).Evaluate(a, today).Verdict;
        Assert.DoesNotContain("\"usage\"", ArchJson.Serialize(a), StringComparison.Ordinal);
        a.Nodes[0].Usage = new() { ["dataGb"] = 5, ["mal"] = -1 };
        Assert.Equal(["dataGb"], a.Clone().Nodes[0].Usage!.Keys);
        Assert.Equal(verdict, new Evaluator([]).Evaluate(a, today).Verdict);
    }

    [Fact]
    public async Task El_documento_lleva_el_coste_solo_si_se_ha_estimado()
    {
        var a = B().Node("n", "natGateway", null, "nat-web", "sku=Standard").Arch;
        var today = new DateOnly(2026, 12, 30);
        var r = new Evaluator([]).Evaluate(a, today);
        Assert.Contains("No se ha estimado", DesignDocument.Markdown(a, r, today, false));
        var md = DesignDocument.Markdown(a, r, today, false, await Estimate(a));
        Assert.Contains("29,94 €", md);
        Assert.Contains("precio de lista", md);
    }

    [Theory]
    [InlineData(0, "0,00 €")]
    [InlineData(1234567.891, "1.234.567,89 €")]
    public void Escribe_los_euros_en_espanol(double v, string text) => Assert.Equal(text, CostReport.Euros(v));
}
