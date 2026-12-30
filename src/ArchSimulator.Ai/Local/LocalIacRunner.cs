using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Iac;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Ai.Local;

/// <summary>Rutas de las herramientas. Azure CLI puede necesitar argumentos previos.</summary>
public sealed record IacToolPaths(string? Bicep, string? Terraform, (string Executable, string[] Prefix)? AzureCli)
{
    public static IacToolPaths Detect()
    {
        // «az bicep install» lo deja aquí, fuera del PATH.
        var own = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".azure", "bin");
        return new(LocalProcess.Find("bicep", own), LocalProcess.Find("terraform"), FindAzureCli());
    }

    private static (string, string[])? FindAzureCli()
    {
        if (!OperatingSystem.IsWindows())
            return LocalProcess.Find("az") is { } az ? (az, []) : null;
        // En Windows «az» es un .cmd y sus argumentos pasarían por el intérprete de comandos: se llama al Python que trae.
        return
            LocalProcess
                .SearchPath()
                .Where(d => Path.IsPathFullyQualified(d) && File.Exists(Path.Join(d, "az.cmd")))
                .Select(d => Path.GetFullPath(Path.Join(d, "..", "python.exe")))
                .FirstOrDefault(File.Exists)
                is { } python
            ? (python, ["-X", "utf8", "-IBm", "azure.cli"])
            : null;
    }
}

/// <summary>
/// Compila el código generado y lo simula contra Azure con la sesión de Azure CLI del usuario.
/// Solo ejecuta órdenes que no crean recursos. El código se genera aquí a partir del diagrama: no se acepta código de fuera.
/// </summary>
public sealed partial class LocalIacRunner(
    Func<IacToolPaths> tools,
    string cacheDir,
    Func<ProcessSpec, CancellationToken, Task<ProcessResult>>? run = null,
    ICatalogUpdater? catalog = null
) : IIacRunner, IDisposable
{
    private const int MaxOutput = 200_000;
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);
    private readonly Func<ProcessSpec, CancellationToken, Task<ProcessResult>> _run = run ?? LocalProcess.RunAsync;
    private readonly SemaphoreSlim _one = new(1);

    public void Dispose() => _one.Dispose();

    public Task<IacTools?> ToolsAsync(CancellationToken ct = default)
    {
        var t = tools();
        return Task.FromResult<IacTools?>(new(t.Bicep is not null, t.Terraform is not null, t.AzureCli is not null));
    }

    public Task<IacRun> CompileAsync(IacCompileRequest request, CancellationToken ct = default) =>
        InFolder(
            new(request.Format),
            request.Arch,
            async (dir, _) =>
            {
                var r = request.Format == IacFormat.Bicep ? await BuildBicep(dir, ct) : await ValidateTerraform(dir, ct);
                return new(r.Ok, r.Output.Length > 0 ? r.Output : "Compila sin errores ni avisos.");
            },
            ct
        );

    public async Task<IacTarget> TargetAsync(string resourceGroup, CancellationToken ct = default)
    {
        resourceGroup = resourceGroup.Trim();
        if (!GroupName().IsMatch(resourceGroup) || resourceGroup.EndsWith('.'))
            throw new UserFacingException("Ese nombre no es válido para un resource group.");
        var account = await Az(["account", "show", "--output=json"], ct);
        if (account.ExitCode != 0)
            throw new UserFacingException("Azure CLI no tiene una sesión iniciada. Ejecuta «az login» en una terminal y vuelve a intentarlo.");
        try
        {
            using var doc = JsonDocument.Parse(account.Output);
            var a = doc.RootElement;
            var id = a.GetProperty("id").GetString()!;
            var group = await Az(["group", "show", $"--name={resourceGroup}", $"--subscription={id}", "--output=json"], ct);
            if (group.ExitCode != 0)
                throw new UserFacingException(
                    $"No se encuentra el resource group «{resourceGroup}» en la suscripción «{a.GetProperty("name").GetString()}», o no tienes acceso. La aplicación no lo crea."
                );
            using var g = JsonDocument.Parse(group.Output);
            return new(
                a.GetProperty("user").GetProperty("name").GetString() ?? "",
                a.GetProperty("name").GetString() ?? "",
                id,
                g.RootElement.GetProperty("name").GetString() ?? resourceGroup,
                g.RootElement.GetProperty("location").GetString() ?? ""
            );
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new UserFacingException("Azure CLI ha devuelto una respuesta que no se entiende. Actualízala con «az upgrade».");
        }
    }

    public async Task<IacRun> PreviewAsync(IacPreviewRequest request, CancellationToken ct = default)
    {
        var target = await TargetAsync(request.ResourceGroup, ct);
        if (!target.SubscriptionId.Equals(request.SubscriptionId, StringComparison.OrdinalIgnoreCase))
            throw new UserFacingException("La suscripción activa de Azure CLI ha cambiado. Comprueba otra vez el destino.");
        return await InFolder(
            new(request.Format, SingleGroup: true),
            request.Arch,
            async (dir, ps) =>
            {
                var values = Values(ps, request.Values, target);
                return request.Format == IacFormat.Bicep ? await WhatIf(dir, values, target, ct) : await Plan(dir, values, ct);
            },
            ct
        );
    }

    /// <summary>Valores de la prueba. Los secretos son desechables: no se despliega nada.</summary>
    private static JsonObject Values(IReadOnlyList<IacParam> ps, Dictionary<string, string> given, IacTarget target)
    {
        var o = new JsonObject();
        var missing = new List<string>();
        foreach (var p in ps)
        {
            var v =
                p.Name == "resource_group_name" ? target.ResourceGroup
                : p.Name == "suscripcion_id" ? target.SubscriptionId
                : p.Secure ? "Aa1-" + RandomNumberGenerator.GetHexString(28, lowercase: true)
                : given.GetValueOrDefault(p.Name)?.Trim() is { Length: > 0 } g ? g
                : p.Default;
            if (v is null)
                missing.Add(p.Description);
            else if (p.Number)
                o[p.Name] = int.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i)
                    ? i
                    : throw new UserFacingException($"{p.Description} «{v}» no es un número entero.");
            else
                o[p.Name] = v;
        }
        return missing.Count == 0 ? o : throw new UserFacingException("Faltan datos para la prueba: " + string.Join(" ", missing));
    }

    private async Task<IacRun> WhatIf(string dir, JsonObject values, IacTarget target, CancellationToken ct)
    {
        var built = await BuildBicep(dir, ct);
        if (!built.Ok)
            return built;
        var ps = new JsonObject();
        foreach (var (k, v) in values)
            ps[k] = new JsonObject { ["value"] = v!.DeepClone() };
        var file = new JsonObject
        {
            ["$schema"] = "https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#",
            ["contentVersion"] = "1.0.0.0",
            ["parameters"] = ps,
        };
        await File.WriteAllTextAsync(Path.Join(dir, "prueba.json"), file.ToJsonString(), ct);
        var r = await Az(
            [
                "deployment",
                "group",
                "what-if",
                $"--resource-group={target.ResourceGroup}",
                $"--subscription={target.SubscriptionId}",
                "--name=archsimulator-prueba",
                "--template-file=main.json",
                "--parameters=@prueba.json",
                "--no-prompt=true",
            ],
            ct,
            dir
        );
        return Result(r, dir);
    }

    private async Task<IacRun> Plan(string dir, JsonObject values, CancellationToken ct)
    {
        var valid = await ValidateTerraform(dir, ct);
        if (!valid.Ok)
            return valid;
        await File.WriteAllTextAsync(Path.Join(dir, "prueba.tfvars.json"), values.ToJsonString(), ct);
        return Result(await Terraform(["plan", "-input=false", "-no-color", "-lock=false", "-var-file=prueba.tfvars.json"], dir, ct), dir);
    }

    private async Task<IacRun> BuildBicep(string dir, CancellationToken ct)
    {
        var exe = tools().Bicep ?? throw new UserFacingException("No se encuentra Bicep. Instálalo y vuelve a intentarlo.");
        return Result(await _run(Spec(exe, ["build", "main.bicep", "--outfile", "main.json"], dir), ct), dir);
    }

    private async Task<IacRun> ValidateTerraform(string dir, CancellationToken ct)
    {
        var init = await Terraform(["init", "-input=false", "-no-color"], dir, ct);
        if (init.ExitCode != 0)
            return Result(init, dir);
        var r = await Terraform(["validate", "-no-color"], dir, ct);
        return r.ExitCode == 0 && !r.Output.Contains("Warning", StringComparison.Ordinal) ? new(true, "") : Result(r, dir);
    }

    private Task<ProcessResult> Terraform(string[] args, string dir, CancellationToken ct)
    {
        var exe = tools().Terraform ?? throw new UserFacingException("No se encuentra Terraform. Instálalo y vuelve a intentarlo.");
        // El proveedor de AzureRM ocupa cientos de megas: se descarga una vez.
        Directory.CreateDirectory(cacheDir);
        return _run(
            Spec(exe, args, dir) with
            {
                Environment = new Dictionary<string, string?>
                {
                    // Terraform busca «az» por su cuenta.
                    ["PATH"] = string.Join(Path.PathSeparator, LocalProcess.SearchPath()),
                    ["TF_PLUGIN_CACHE_DIR"] = cacheDir,
                    ["TF_PLUGIN_CACHE_MAY_BREAK_DEPENDENCY_LOCK_FILE"] = "true",
                    ["TF_IN_AUTOMATION"] = "true",
                    ["CHECKPOINT_DISABLE"] = "true",
                    // Podrían añadir órdenes, cambiar el destino o escribir los valores en un registro.
                    ["TF_CLI_ARGS"] = null,
                    ["TF_CLI_ARGS_init"] = null,
                    ["TF_CLI_ARGS_validate"] = null,
                    ["TF_CLI_ARGS_plan"] = null,
                    ["TF_WORKSPACE"] = null,
                    ["TF_DATA_DIR"] = null,
                    ["TF_LOG"] = null,
                    ["TF_LOG_PATH"] = null,
                },
            },
            ct
        );
    }

    private Task<ProcessResult> Az(string[] args, CancellationToken ct, string? dir = null)
    {
        var (exe, prefix) = tools().AzureCli ?? throw new UserFacingException("No se encuentra Azure CLI. Instálala y vuelve a intentarlo.");
        return _run(
            Spec(exe, [.. prefix, .. args], dir) with
            {
                Environment = new Dictionary<string, string?>
                {
                    ["AZURE_CORE_NO_COLOR"] = "true",
                    ["AZURE_CORE_ONLY_SHOW_ERRORS"] = "true",
                    ["AZURE_EXTENSION_USE_DYNAMIC_INSTALL"] = "no",
                },
            },
            ct
        );
    }

    private static ProcessSpec Spec(string exe, string[] args, string? dir) =>
        new(exe, args)
        {
            Directory = dir,
            Timeout = Limit,
            TimeoutMessage = $"{Path.GetFileNameWithoutExtension(exe)} no ha terminado en 10 minutos.",
        };

    private static IacRun Result(ProcessResult r, string dir)
    {
        var text = string.Join("\n", new[] { r.Output, r.Error }.Select(s => s.Trim()).Where(s => s.Length > 0));
        text = Ansi().Replace(text, "").Replace(dir + Path.DirectorySeparatorChar, "", StringComparison.OrdinalIgnoreCase);
        return new(r.ExitCode == 0, text.Length > MaxOutput ? text[..MaxOutput] + "\n(salida recortada)" : text);
    }

    private async Task<IacRun> InFolder(IacOptions options, Architecture arch, Func<string, IReadOnlyList<IacParam>, Task<IacRun>> work, CancellationToken ct)
    {
        if (!await _one.WaitAsync(0, ct))
            throw new UserFacingException("Ya hay una comprobación en marcha. Espera a que termine o cancélala.");
        try
        {
            var latest = catalog is null ? null : await catalog.LoadAsync(ct);
            var code = IacExporter.Export(arch, options with { Roles = latest?.Roles });
            var dir = Directory.CreateTempSubdirectory("archsimulator-");
            try
            {
                foreach (var f in code.Files)
                {
                    var path = Path.Join(dir.FullName, f.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await File.WriteAllTextAsync(path, f.Content, ct);
                }
                return await work(dir.FullName, code.Params);
            }
            finally
            {
                Delete(dir);
            }
        }
        finally
        {
            _one.Release();
        }
    }

    private static void Delete(DirectoryInfo dir)
    {
        // Windows tarda un momento en soltar los archivos de un proceso cancelado.
        for (var i = 0; i < 10; i++)
            try
            {
                dir.Delete(true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
    }

    [GeneratedRegex(@"^[\p{L}\p{Nd}_(][\p{L}\p{Nd}\-._()]{0,89}$")]
    private static partial Regex GroupName();

    [GeneratedRegex(@"\x1b\[[0-9;]*[A-Za-z]")]
    private static partial Regex Ansi();
}
