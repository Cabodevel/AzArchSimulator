using System.Diagnostics;
using System.Text.Json;
using ArchSimulator.Ai.Local;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Iac;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Tests;

public sealed class IacRunnerTests : IDisposable
{
    private const string Subscription = "22222222-2222-2222-2222-222222222222";
    private static readonly IacToolPaths AllTools = new("bicep", "terraform", ("python", ["-IBm", "azure.cli"]));
    private static readonly string[] Watched = ["prueba.json", "prueba.tfvars.json"];
    private readonly DirectoryInfo _cache = Directory.CreateTempSubdirectory();
    private readonly List<ProcessSpec> _calls = [];
    private readonly Dictionary<string, string> _files = [];

    public void Dispose() => _cache.Delete(true);

    /// <summary>Programas simulados: apuntan lo que se les pide y nunca salen del test.</summary>
    private LocalIacRunner Runner(IacToolPaths? tools = null, Func<ProcessSpec, ProcessResult?>? reply = null) =>
        new(
            () => tools ?? AllTools,
            _cache.FullName,
            (spec, _) =>
            {
                _calls.Add(spec);
                foreach (var f in Watched)
                    if (spec.Directory is { } d && File.Exists(Path.Join(d, f)))
                        _files[f] = File.ReadAllText(Path.Join(d, f));
                var args = string.Join(' ', spec.Arguments);
                return Task.FromResult(
                    reply?.Invoke(spec)
                        ?? new(
                            0,
                            args.Contains("account show") ? $$$"""{"id":"{{{Subscription}}}","name":"Pruebas","user":{"name":"ana@ejemplo.com"}}"""
                                : args.Contains("group show") ? """{"name":"rg-pruebas","location":"spaincentral"}"""
                                : "",
                            ""
                        )
                );
            }
        );

    private static IacPreviewRequest Request(IacFormat format, string subscription = Subscription)
    {
        var a = Templates.WebPaas();
        var values = IacExporter
            .Export(a, new(format, SingleGroup: true))
            .Params.Where(p => p.Required && !p.Secure && p.Name is not ("resource_group_name" or "suscripcion_id"))
            .ToDictionary(p => p.Name, p => p.Allowed.FirstOrDefault() ?? (p.Number ? "7" : "valor"));
        return new(format, a, "rg-pruebas", subscription, values);
    }

    [Theory]
    [InlineData(IacFormat.Bicep)]
    [InlineData(IacFormat.Terraform)]
    public async Task Solo_ejecuta_ordenes_que_no_despliegan(IacFormat format)
    {
        using var r = Runner();
        Assert.True((await r.CompileAsync(new(format, Templates.WebPaas()))).Ok);
        Assert.True((await r.PreviewAsync(Request(format))).Ok);
        string[] allowed =
        [
            "account show",
            "group show",
            "deployment group what-if",
            "build main.bicep",
            "init -input=false",
            "validate -no-color",
            "plan -input=false",
        ];
        Assert.All(_calls, c =>
        {
            var args = string.Join(' ', c.Arguments.SkipWhile(a => a is "-IBm" or "azure.cli"));
            Assert.Contains(allowed, a => args.StartsWith(a, StringComparison.Ordinal));
            Assert.DoesNotContain(c.Arguments, a =>
                a is "create" or "apply" or "destroy" or "delete"
                || a.StartsWith("-out", StringComparison.Ordinal) && a != "--outfile" && !a.StartsWith("--output", StringComparison.Ordinal)
            );
        });
        Assert.Contains(_calls, c => c.Arguments.Contains(format == IacFormat.Bicep ? "what-if" : "plan"));
    }

    [Theory]
    [InlineData(IacFormat.Bicep)]
    [InlineData(IacFormat.Terraform)]
    public async Task La_prueba_va_al_grupo_que_ha_visto_el_usuario(IacFormat format)
    {
        using var r = Runner();
        await r.PreviewAsync(Request(format));
        if (format == IacFormat.Bicep)
        {
            var args = _calls.Single(c => c.Arguments.Contains("what-if")).Arguments;
            Assert.Contains("--resource-group=rg-pruebas", args);
            Assert.Contains($"--subscription={Subscription}", args);
        }
        else
        {
            var values = JsonDocument.Parse(_files["prueba.tfvars.json"]).RootElement;
            Assert.Equal("rg-pruebas", values.GetProperty("resource_group_name").GetString());
            Assert.Equal(Subscription, values.GetProperty("suscripcion_id").GetString());
        }
    }

    [Fact]
    public async Task Si_cambia_la_suscripcion_no_hay_prueba()
    {
        using var r = Runner();
        var e = await Assert.ThrowsAsync<UserFacingException>(() => r.PreviewAsync(Request(IacFormat.Bicep, "33333333-3333-3333-3333-333333333333")));
        Assert.Contains("ha cambiado", e.Message);
        Assert.DoesNotContain(_calls, c => c.Arguments.Contains("what-if"));
    }

    [Fact]
    public async Task Lo_que_falta_se_pide_y_no_se_inventa()
    {
        using var r = Runner();
        var rq = Request(IacFormat.Terraform);
        rq.Values.Remove("budget_email");
        rq.Values.Remove("app_web_health_path");
        var e = await Assert.ThrowsAsync<UserFacingException>(() => r.PreviewAsync(rq));
        Assert.Contains("ruta de la comprobación de estado", e.Message);
        Assert.DoesNotContain(_calls, c => c.Arguments.Contains("plan"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("--debug")]
    [InlineData("rg pruebas")]
    [InlineData("rg.")]
    [InlineData("rg\" & calc")]
    public async Task Un_nombre_de_grupo_raro_no_llega_a_la_herramienta(string name)
    {
        using var r = Runner();
        await Assert.ThrowsAsync<UserFacingException>(() => r.TargetAsync(name));
        Assert.Empty(_calls);
    }

    [Fact]
    public async Task Sin_sesion_dice_como_iniciarla()
    {
        using var r = Runner(reply: _ => new(1, "", "Please run 'az login'"));
        Assert.Contains("az login", (await Assert.ThrowsAsync<UserFacingException>(() => r.TargetAsync("rg"))).Message);
    }

    [Fact]
    public async Task Sin_herramientas_dice_cual_falta()
    {
        using var r = Runner(new(null, null, null));
        Assert.Equal(new(false, false, false), await r.ToolsAsync());
        Assert.Contains("Bicep", (await Assert.ThrowsAsync<UserFacingException>(() => r.CompileAsync(new(IacFormat.Bicep, new())))).Message);
        Assert.Contains("Terraform", (await Assert.ThrowsAsync<UserFacingException>(() => r.CompileAsync(new(IacFormat.Terraform, new())))).Message);
        Assert.Contains("Azure CLI", (await Assert.ThrowsAsync<UserFacingException>(() => r.TargetAsync("rg"))).Message);
    }

    [Fact]
    public async Task Los_errores_salen_sin_la_carpeta_temporal()
    {
        using var r = Runner(reply: s => new(1, "", $"{s.Directory}{Path.DirectorySeparatorChar}main.bicep(1,1) : \u001b[31mError\u001b[0m"));
        var run = await r.CompileAsync(new(IacFormat.Bicep, new()));
        Assert.False(run.Ok);
        Assert.Equal("main.bicep(1,1) : Error", run.Output);
        Assert.False(Directory.Exists(_calls[0].Directory));
    }

    [Fact]
    public async Task Una_comprobacion_a_la_vez_y_cancelar_la_libera()
    {
        var started = new TaskCompletionSource();
        string? dir = null;
        using var r = new LocalIacRunner(
            () => AllTools,
            _cache.FullName,
            async (s, ct) =>
            {
                dir = s.Directory;
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return new(0, "", "");
            }
        );
        using var stop = new CancellationTokenSource();
        var first = r.CompileAsync(new(IacFormat.Bicep, new()), stop.Token);
        await started.Task;
        Assert.Contains("en marcha", (await Assert.ThrowsAsync<UserFacingException>(() => r.CompileAsync(new(IacFormat.Bicep, new())))).Message);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(Directory.Exists(dir));
        using var again = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => r.CompileAsync(new(IacFormat.Bicep, new()), again.Token));
    }

    [Fact]
    public async Task Un_proceso_se_detiene_al_cancelar_o_agotar_el_tiempo()
    {
        var (exe, args) = OperatingSystem.IsWindows() ? (LocalProcess.Find("ping"), new[] { "-n", "30", "127.0.0.1" }) : (LocalProcess.Find("sleep"), ["30"]);
        var spec = new ProcessSpec(exe!, args) { Timeout = TimeSpan.FromMinutes(1), TimeoutMessage = "Tarda demasiado." };
        var clock = Stopwatch.StartNew();
        using var stop = new CancellationTokenSource(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LocalProcess.RunAsync(spec, stop.Token));
        var e = await Assert.ThrowsAsync<UserFacingException>(() => LocalProcess.RunAsync(spec with { Timeout = TimeSpan.FromMilliseconds(200) }, default));
        Assert.Equal("Tarda demasiado.", e.Message);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public void Las_carpetas_del_PATH_se_juntan_sin_repetir()
    {
        var sep = Path.PathSeparator;
        Assert.Equal(["/a", "/b c", "/d"], LocalProcess.Folders($"/a{sep}{sep}\"/b c\"{sep}", null, $"/a{sep} /d"));
    }
}
