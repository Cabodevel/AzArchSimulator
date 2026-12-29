using ArchSimulator.Core.Iac;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Abstractions;

/// <summary>Herramientas instaladas en el equipo.</summary>
public sealed record IacTools(bool Bicep, bool Terraform, bool AzureCli);

/// <summary>Dónde se haría la prueba, para que el usuario lo confirme antes.</summary>
public sealed record IacTarget(string User, string Subscription, string SubscriptionId, string ResourceGroup, string Location);

public sealed record IacCompileRequest(IacFormat Format, Architecture Arch);

/// <summary>Simulación en un resource group que ya existe.</summary>
/// <param name="SubscriptionId">La que ha visto el usuario: si la sesión ha cambiado, la prueba no se hace.</param>
/// <param name="Values">Parámetros obligatorios que no son secretos.</param>
public sealed record IacPreviewRequest(IacFormat Format, Architecture Arch, string ResourceGroup, string SubscriptionId, Dictionary<string, string> Values);

public sealed record IacRun(bool Ok, string Output);

/// <summary>Comprueba el código generado con las herramientas del usuario. Nunca despliega.</summary>
public interface IIacRunner
{
    /// <summary>Nulo si la aplicación no se ejecuta en el equipo del usuario.</summary>
    Task<IacTools?> ToolsAsync(CancellationToken ct = default);
    Task<IacRun> CompileAsync(IacCompileRequest request, CancellationToken ct = default);
    Task<IacTarget> TargetAsync(string resourceGroup, CancellationToken ct = default);
    Task<IacRun> PreviewAsync(IacPreviewRequest request, CancellationToken ct = default);
}
