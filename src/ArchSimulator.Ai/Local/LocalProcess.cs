using System.Diagnostics;
using System.Text;
using ArchSimulator.Core.Abstractions;

namespace ArchSimulator.Ai.Local;

public sealed record ProcessResult(int ExitCode, string Output, string Error);

/// <summary>Programa del usuario, sin intérprete de comandos: los argumentos van como lista y nada se interpreta.</summary>
public sealed record ProcessSpec(string Executable, IReadOnlyList<string> Arguments)
{
    public string? Input { get; init; }
    public string? Directory { get; init; }

    /// <summary>Variables que se cambian. Con valor nulo, se quitan.</summary>
    public IReadOnlyDictionary<string, string?> Environment { get; init; } = new Dictionary<string, string?>();
    public required TimeSpan Timeout { get; init; }
    public required string TimeoutMessage { get; init; }
}

public static class LocalProcess
{
    /// <summary>Solo rutas absolutas: evita ejecutar un programa dejado en la carpeta actual.</summary>
    public static string? Find(string name, params string[] extraDirs)
    {
        var file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        return SearchPath().Concat(extraDirs).Where(Path.IsPathFullyQualified).Select(d => Path.Join(d, file)).FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Carpetas del PATH. En Windows se añade el guardado en el sistema: el heredado es el de quien abrió la aplicación
    /// y no incluye lo instalado después.
    /// </summary>
    public static IEnumerable<string> SearchPath() =>
        Folders(
            Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User)
        );

    public static IEnumerable<string> Folders(params string?[] paths) =>
        paths
            .SelectMany(p => (p ?? "").Split(Path.PathSeparator))
            .Select(d => d.Trim().Trim('"'))
            .Where(d => d.Length > 0)
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static async Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(spec.Executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = spec.Directory ?? Path.GetTempPath(),
        };
        foreach (var a in spec.Arguments)
            psi.ArgumentList.Add(a);
        foreach (var (k, v) in spec.Environment)
            if (v is null)
                psi.Environment.Remove(k);
            else
                psi.Environment[k] = v;

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(spec.Timeout);
        using var p = Process.Start(psi) ?? throw new UserFacingException($"No se ha podido iniciar {Path.GetFileNameWithoutExtension(spec.Executable)}.");
        try
        {
            var stdout = p.StandardOutput.ReadToEndAsync(limit.Token);
            var stderr = p.StandardError.ReadToEndAsync(limit.Token);
            try
            {
                await p.StandardInput.WriteAsync((spec.Input ?? "").AsMemory(), limit.Token);
                p.StandardInput.Close();
            }
            catch (IOException)
            { /* terminó antes de leer; el motivo está en la salida */
            }
            var output = await stdout;
            var error = await stderr;
            await p.WaitForExitAsync(limit.Token);
            return new(p.ExitCode, output, error);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new UserFacingException(spec.TimeoutMessage);
        }
        finally
        {
            if (!p.HasExited)
                p.Kill(entireProcessTree: true);
        }
    }
}
