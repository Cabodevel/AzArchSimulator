using ArchSimulator.Core.Abstractions;
using ArchSimulator.Shared;
using ArchSimulator.Shared.Editor;
using ArchSimulator.Shared.Pages;

namespace ArchSimulator.Tests;

/// <summary>Lo que cambia según dónde se ejecuta la aplicación.</summary>
public class HostTests
{
    [Fact]
    public async Task Sin_herramientas_no_se_ofrece_compilar() => Assert.Null(await new NoIacRunner().ToolsAsync());

    [Fact]
    public void Sin_asistente_no_hay_pestana()
    {
        Assert.DoesNotContain(Home.TabsFor(new(Assistant: false)), t => t.Item1 == SidePanel.Assistant);
        Assert.Equal(6, Home.TabsFor(new()).Count);
    }
}
