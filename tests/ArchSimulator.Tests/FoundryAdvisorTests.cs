using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Proposals;

namespace ArchSimulator.Tests;

public class FoundryAdvisorTests
{
    /// <summary>Con el formato de las páginas de Microsoft.</summary>
    internal const string Page = """
        ## Global Standard

        #### Availability for Azure OpenAI in Foundry Models

        # [Europe](#tab/az-europe)
        | **Model** | **Version** | **francecentral** | **spaincentral** | **swedencentral** |
        | --- | --- | --- | --- | --- |
        | gpt-uno | 2026-01-01 | ✅ | ✅ | ✅ |
        | gpt-uno | 2025-01-01 | - | - | ✅ |
        | solo-global | 1 | - | ✅ | - |

        # [Americas](#tab/az-americas)
        | **Model** | **Version** | **eastus** |
        | --- | --- | --- |
        | gpt-uno | 2026-01-01 | ✅ |

        #### Flex processing for Global Standard (preview)
        | **Model** | **Version** | **westeurope** |
        | --- | --- | --- |
        | gpt-uno | 2026-01-01 | ✅ |

        ## Data Zone Standard
        #### Availability for other Foundry Models sold by Azure
        | **Model** | **Version** | **spaincentral** | **swedencentral** |
        | --- | --- | --- | --- |
        | gpt-uno | 2026-01-01 | ✅ | ✅ |

        ## Standard/Regional
        | **Model** | **Version** | **eastus** | **francecentral** | **swedencentral** |
        | --- | --- | --- | --- | --- |
        | gpt-uno | 2026-01-01 | ✅ | - | ✅ |
        | gpt-dos | 2026-02-02 | - | ✅ | ✅ |

        ## Otra cosa
        | **Model** | **Version** | **westeurope** |
        | --- | --- | --- |
        | gpt-uno | 2026-01-01 | ✅ |
        """;

    private static readonly CatalogData Data = new() { Models = ModelCatalog.Read(Page) };

    private static Architecture One(string? model, string? type, string? region = "spaincentral")
    {
        var b = new ArchBuilder("t").Node("rg", "resourceGroup").Node("f", "foundryAccount", "rg", "aif-corp").Node("m", "foundryModel", "f", "chat");
        b.Arch.Meta.PrimaryRegion = region;
        if (model is not null)
            b.Arch.Find("m")!.Props["model"] = model;
        if (type is not null)
            b.Arch.Find("m")!.Props["deploymentType"] = type;
        return b.Arch;
    }

    private static string Text(IEnumerable<NetworkHint> hints) => string.Join('\n', hints.Select(h => $"{h.Text} [{h.Action}]"));

    [Fact]
    public void Lee_las_tablas_de_Microsoft_y_salta_lo_que_no_es_disponibilidad()
    {
        Assert.Equal(
            [
                "gpt-dos|2026-02-02|standard|francecentral,swedencentral",
                "gpt-uno|2025-01-01|globalStandard|swedencentral",
                "gpt-uno|2026-01-01|dataZoneStandard|spaincentral,swedencentral",
                "gpt-uno|2026-01-01|globalStandard|eastus,francecentral,spaincentral,swedencentral",
                "gpt-uno|2026-01-01|standard|eastus,swedencentral",
                "solo-global|1|globalStandard|spaincentral",
            ],
            ModelCatalog.Read(Page)
        );
    }

    [Fact]
    public void Los_datos_de_la_app_estan_completos()
    {
        var types = ServiceCatalog.Get("foundryModel").Prop("deploymentType")!.Options!;
        Assert.Equal(types.Order(), ModelCatalog.Of(null).Select(o => o.Type).Distinct().Order());
        Assert.True(ModelCatalog.Of(null).Count > 200);
        // Lo que se ofrece se tiene que poder exportar.
        Assert.All(ModelCatalog.Of(null), o => Assert.Equal((o.Model, o.Version), ModelCatalog.Split($"{o.Model} {o.Version}")));
        Assert.All(ModelCatalog.Of(null).SelectMany(o => o.Regions).Distinct(), r => Assert.NotNull(RegionCatalog.Find(r)));
    }

    [Theory]
    [InlineData("gpt-5.1 2025-11-13", "gpt-5.1", "2025-11-13")]
    [InlineData("gpt-5.1, 2025-11-13", "gpt-5.1", "2025-11-13")]
    [InlineData("gpt-5.1", "gpt-5.1", null)]
    public void Separa_modelo_y_version(string text, string model, string? version) => Assert.Equal((model, version), ModelCatalog.Split(text));

    [Fact]
    public void Un_modelo_disponible_solo_dice_donde_van_los_datos()
    {
        var h = Assert.Single(FoundryAdvisor.Hints(One("gpt-uno 2026-01-01", "dataZoneStandard"), "m", Data));
        Assert.Equal("Las peticiones se procesan en la zona de datos de la UE. Lo que se guarda queda en España.", h.Text);
    }

    [Fact]
    public void Si_falta_ofrece_alternativas_y_la_global_va_al_final()
    {
        var a = One("gpt-uno 2026-01-01", "standard");
        var hints = FoundryAdvisor.Hints(a, "m", Data);
        Assert.StartsWith("gpt-uno 2026-01-01 no figura en Spain Central como Standard.", hints[0].Text, StringComparison.Ordinal);
        Assert.Equal(
            ["Usar Data Zone Standard", "Llevar a Sweden Central", "Usar Global Standard"],
            hints.Where(h => h.Proposal is not null).Select(h => h.Action)
        );

        var moved = ProposalApplier.Apply(a, hints.First(h => h.Action != null && h.Action.StartsWith("Llevar", StringComparison.Ordinal)).Proposal!).Result;
        Assert.Equal("swedencentral", moved.Find("f")!.Get("region"));
        Assert.Single(FoundryAdvisor.Hints(moved, "m", Data));
        var global = ProposalApplier.Apply(a, hints.First(h => h.Action == "Usar Global Standard").Proposal!).Result;
        Assert.Contains("cualquier región del mundo", Text(FoundryAdvisor.Hints(global, "m", Data)), StringComparison.Ordinal);
    }

    [Fact]
    public void Un_despliegue_global_tampoco_se_lleva_a_otra_zona_si_no_hace_falta()
    {
        var hints = FoundryAdvisor.Hints(One("gpt-uno 2025-01-01", "globalStandard"), "m", Data);
        Assert.Equal(["Llevar a Sweden Central"], hints.Select(h => h.Action).OfType<string>());
    }

    [Fact]
    public void Cambiar_la_region_avisa_de_los_modelos_que_se_perderian()
    {
        var a = One("gpt-uno 2026-01-01", "standard");
        a.Nodes.Add(
            new Node
            {
                Id = "m2",
                Service = "foundryModel",
                Name = "otro",
                Parent = "f",
                Props = { ["model"] = "solo-global 1", ["deploymentType"] = "globalStandard" },
            }
        );
        var move = FoundryAdvisor.Hints(a, "m", Data).First(h => h.Action == "Llevar a Sweden Central");
        Assert.Contains("toda la cuenta aif-corp", move.Text, StringComparison.Ordinal);
        Assert.Contains("solo-global 1 dejaría de estar", move.Text, StringComparison.Ordinal);
        Assert.Contains(move.Proposal!.Assumptions, x => x.Contains("solo-global 1", StringComparison.Ordinal));
    }

    [Fact]
    public void La_cuenta_dice_que_falta_y_que_region_los_tiene_todos()
    {
        var a = One("gpt-uno 2026-01-01", "standard");
        a.Nodes.Add(
            new Node
            {
                Id = "m2",
                Service = "foundryModel",
                Name = "otro",
                Parent = "f",
                Props = { ["model"] = "gpt-dos 2026-02-02", ["deploymentType"] = "standard" },
            }
        );
        var hints = FoundryAdvisor.Hints(a, "f", Data);
        Assert.Contains("gpt-uno 2026-01-01", hints[0].Text, StringComparison.Ordinal);
        Assert.Contains("gpt-dos 2026-02-02", hints[0].Text, StringComparison.Ordinal);
        // En Francia solo está uno de los dos.
        Assert.Equal(["Llevar a Sweden Central"], hints.Select(h => h.Action).OfType<string>());
    }

    [Theory]
    [InlineData("modelo-raro 1", "standard", "No conozco «modelo-raro»")]
    [InlineData("gpt-uno 1999-01-01", "standard", "No conozco la versión 1999-01-01")]
    [InlineData("(indica modelo y versión)", "standard", "modelo y versión")]
    public void Lo_desconocido_no_se_da_por_inexistente(string model, string type, string says)
    {
        var text = Text(FoundryAdvisor.Hints(One(model, type), "m", Data));
        Assert.Contains(says, text, StringComparison.Ordinal);
        Assert.DoesNotContain("no figura", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Sin_region_o_sin_tipo_dice_que_falta()
    {
        Assert.Contains("Falta la región", Text(FoundryAdvisor.Hints(One("gpt-uno 2026-01-01", "standard", null), "m", Data)), StringComparison.Ordinal);
        Assert.Contains("Global Standard", Text(FoundryAdvisor.Hints(One("gpt-uno 2026-01-01", null), "m", Data)), StringComparison.Ordinal);
        Assert.Empty(FoundryAdvisor.Hints(One(null, null), "m", Data));
        Assert.Empty(FoundryAdvisor.Hints(One(null, null), "rg", Data));
    }

    [Fact]
    public void El_campo_ofrece_primero_los_de_la_region()
    {
        var prop = ServiceCatalog.Get("foundryModel").Prop("model")!;
        var groups = Suggestions.For(One(null, "globalStandard"), "m", prop, Data);
        Assert.Equal("En Spain Central como Global Standard", groups[0].Title);
        Assert.Equal(["gpt-uno 2026-01-01", "solo-global 1"], groups[0].Values);
        Assert.Equal(["gpt-dos 2026-02-02", "gpt-uno 2025-01-01"], groups[1].Values);
        Assert.Equal(4, Suggestions.For(One(null, null, null), "m", prop, Data).Sum(g => g.Values.Count));
    }
}
