using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Model;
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

    [Theory]
    [InlineData("Portal: pedidos/2027.json", "Portal--pedidos-2027.json")]
    [InlineData("Diseño.png", "Diseño.png")]
    [InlineData(".json", "arquitectura.json")]
    public void El_nombre_del_archivo_es_valido(string name, string safe) => Assert.Equal(safe, FileNames.Safe(name));

    [Fact]
    public void Un_nombre_largo_conserva_la_extension()
    {
        var safe = FileNames.Safe(new string('a', 300) + ".json");
        Assert.Equal(100, safe.Length);
        Assert.EndsWith(".json", safe);
    }

    [Fact]
    public void Un_nombre_largo_en_otro_alfabeto_cabe_en_el_disco() =>
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(FileNames.Safe(new string('網', 300) + ".json")), 1, 255);

    [Fact]
    public void Todas_las_plantillas_vuelven_iguales_de_un_archivo() => Assert.All(Templates.All, t =>
        {
            var json = ArchJson.Serialize(t.Create());
            Assert.Equal(json, ArchJson.Serialize(ArchJson.Deserialize(json)));
        });

    [Fact]
    public async Task Atras_solo_se_atiende_si_hay_algo_que_cerrar()
    {
        var host = new HostEvents();
        Assert.False(await host.GoBackAsync());
        host.Back = () => Task.FromResult(true);
        Assert.True(await host.GoBackAsync());
    }

    [Fact]
    public async Task Pausar_sin_interfaz_no_falla() => await new HostEvents().PauseAsync();

    [Fact]
    public async Task Pausar_avisa_a_la_interfaz()
    {
        var saved = false;
        var host = new HostEvents
        {
            Pause = () =>
            {
                saved = true;
                return Task.CompletedTask;
            },
        };
        await host.PauseAsync();
        Assert.True(saved);
    }
}
