using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using ArchSimulator.Core.Abstractions;
using Microsoft.Extensions.AI;

namespace ArchSimulator.Ai.Providers;

/// <summary>
/// Llama al Claude Code instalado por el usuario, con la autenticación que tenga configurada. Solo para uso local y personal: no da servicio a terceros.
/// El modelo no recibe herramientas, ni MCP, ni configuración del proyecto.
/// </summary>
public sealed class ClaudeCliChatClient(string executable, string model) : IChatClient
{
    /// <summary>Con una clave en el entorno, Claude Code factura a la API y no al plan: el usuario debe saberlo antes de enviar.</summary>
    public static string Destination => DescribeDestination(HasValue("ANTHROPIC_API_KEY") || HasValue("ANTHROPIC_AUTH_TOKEN"));

    public static string DescribeDestination(bool apiKey) =>
        apiKey ? "Anthropic, con la clave de API de tu entorno (se factura a la API)" : "Anthropic, con tu propia sesión de Claude Code";

    private static bool HasValue(string variable) => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable));

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    public static string? FindExecutable()
    {
        var name = OperatingSystem.IsWindows() ? "claude.exe" : "claude";
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"));
        // Solo rutas absolutas: evita ejecutar un «claude» dejado en la carpeta actual.
        return dirs.Where(Path.IsPathFullyQualified).Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
    }

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        var list = messages.ToList();
        var psi = new ProcessStartInfo(executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetTempPath(),
        };
        foreach (
            var a in new[]
            {
                "-p",
                "--output-format",
                "json",
                "--tools",
                "",
                "--safe-mode",
                "--strict-mcp-config",
                "--no-session-persistence",
                "--model",
                model,
                "--system-prompt",
                string.Join("\n\n", list.Where(m => m.Role == ChatRole.System).Select(m => m.Text)),
            }
        )
            psi.ArgumentList.Add(a);
        if (options?.ResponseFormat is ChatResponseFormatJson { Schema: { } schema })
        {
            psi.ArgumentList.Add("--json-schema");
            psi.ArgumentList.Add(schema.GetRawText());
        }
        // Marcas de sesión anidada, por si la app se arranca desde Claude Code. La autenticación no se toca: la elige el usuario.
        foreach (var v in new[] { "CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT" })
            psi.Environment.Remove(v);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        using var p = Process.Start(psi) ?? throw new UserFacingException("No se ha podido iniciar Claude Code.");
        try
        {
            var stdout = p.StandardOutput.ReadToEndAsync(limit.Token);
            var stderr = p.StandardError.ReadToEndAsync(limit.Token);
            try
            {
                await p.StandardInput.WriteAsync(string.Join("\n\n", list.Where(m => m.Role != ChatRole.System).Select(m => m.Text)).AsMemory(), limit.Token);
                p.StandardInput.Close();
            }
            catch (IOException)
            { /* terminó antes de leer; el motivo está en la salida */
            }
            var output = await stdout;
            _ = await stderr;
            await p.WaitForExitAsync(limit.Token);
            return new(new ChatMessage(ChatRole.Assistant, Parse(output, p.ExitCode)));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UserFacingException("Claude no ha respondido en 10 minutos.");
        }
        finally
        {
            if (!p.HasExited)
                p.Kill(entireProcessTree: true);
        }
    }

    public static string Parse(string output, int exitCode)
    {
        try
        {
            using var doc = JsonDocument.Parse(output);
            var r = doc.RootElement;
            var text = r.TryGetProperty("result", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
            if (r.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True)
                throw new UserFacingException($"Claude ha devuelto un error: {(text.Length > 300 ? text[..300] : text)}");
            return r.TryGetProperty("structured_output", out var s) && s.ValueKind == JsonValueKind.Object ? s.GetRawText() : text;
        }
        catch (JsonException)
        {
            throw new UserFacingException(
                $"Claude Code ha terminado con el código {exitCode} sin una respuesta válida. Abre «claude» en una terminal y comprueba que has iniciado sesión."
            );
        }
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        foreach (var u in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
            yield return u;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}
