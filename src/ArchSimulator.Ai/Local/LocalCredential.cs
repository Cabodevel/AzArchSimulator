using Azure.Core;
using Azure.Identity;

namespace ArchSimulator.Ai.Local;

public static class LocalCredential
{
    private static readonly Lazy<TokenCredential> Shared = new(() =>
        new ChainedTokenCredential(new AzureCliCredential(), new VisualStudioCredential(), new InteractiveBrowserCredential())
    );

    /// <summary>Sesión de Entra del usuario: Azure CLI, Visual Studio o el navegador. Una sola instancia conserva el token en memoria.</summary>
    public static TokenCredential Get() => Shared.Value;
}
