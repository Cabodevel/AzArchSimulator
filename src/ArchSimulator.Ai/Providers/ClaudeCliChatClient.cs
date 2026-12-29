using System.Runtime.CompilerServices;
using System.Text.Json;
using ArchSimulator.Ai.Local;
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

    public static string? FindExecutable() =>
        LocalProcess.Find("claude", Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"));

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        var list = messages.ToList();
        List<string> args =
        [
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
        ];
        if (options?.ResponseFormat is ChatResponseFormatJson { Schema: { } schema })
            args.AddRange(["--json-schema", schema.GetRawText()]);
        var r = await LocalProcess.RunAsync(
            new(executable, args)
            {
                Input = string.Join("\n\n", list.Where(m => m.Role != ChatRole.System).Select(m => m.Text)),
                // Marcas de sesión anidada, por si la app se arranca desde Claude Code. La autenticación no se toca: la elige el usuario.
                Environment = new Dictionary<string, string?> { ["CLAUDECODE"] = null, ["CLAUDE_CODE_ENTRYPOINT"] = null },
                Timeout = Timeout,
                TimeoutMessage = "Claude no ha respondido en 10 minutos.",
            },
            cancellationToken
        );
        return new(new ChatMessage(ChatRole.Assistant, Parse(r.Output, r.ExitCode)));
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
