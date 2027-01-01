namespace ArchSimulator.Core.Abstractions;

/// <summary>Para los equipos donde no se pueden ejecutar Bicep, Terraform ni Azure CLI.</summary>
public sealed class NoIacRunner : IIacRunner
{
    public Task<IacTools?> ToolsAsync(CancellationToken ct = default) => Task.FromResult<IacTools?>(null);

    public Task<IacRun> CompileAsync(IacCompileRequest request, CancellationToken ct = default) => throw Unavailable();

    public Task<IacTarget> TargetAsync(string resourceGroup, CancellationToken ct = default) => throw Unavailable();

    public Task<IacRun> PreviewAsync(IacPreviewRequest request, CancellationToken ct = default) => throw Unavailable();

    private static UserFacingException Unavailable() => new("En este dispositivo no se puede compilar ni simular el código.");
}
