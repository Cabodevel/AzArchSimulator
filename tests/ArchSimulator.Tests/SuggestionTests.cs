using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Iac;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Proposals;

namespace ArchSimulator.Tests;

public class SuggestionTests
{
    private static readonly string[] General = ["Reader", "Contributor", "User Access Administrator", "Owner"];

    public static TheoryData<string, string, string> Values()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var s in ServiceCatalog.All)
        {
            foreach (var p in s.Props)
            {
                foreach (var v in p.Suggestions)
                    data.Add(s.Id, p.Key, v);
            }
        }
        return data;
    }

    private static Architecture One(string service, string key, string value)
    {
        var a = new Architecture { Name = "x" };
        a.Nodes.Add(
            new Node
            {
                Id = "n",
                Name = "n",
                Service = service,
                Props = { [key] = value },
            }
        );
        return a;
    }

    [Fact]
    public void Todos_los_servicios_ofrecen_roles_y_lo_propio_va_primero()
    {
        foreach (var s in ServiceCatalog.All)
        {
            var groups = RoleCatalog.For(s.Id);
            Assert.NotEmpty(groups);
            Assert.Equal(RoleCatalog.GeneralTitle, groups[^1].Title);
            if (s.DataRoles.Length > 0)
                Assert.Equal(s.DataRoles, groups[0].Values);
        }
    }

    [Fact]
    public void Todo_rol_de_Azure_ofrecido_tiene_identificador()
    {
        var missing =
            from s in ServiceCatalog.All
            from g in RoleCatalog.For(s.Id)
            where g.Title != RoleCatalog.InnerTitle
            from r in g.Values
            where !r.StartsWith(RoleCatalog.CosmosPrefix, StringComparison.Ordinal)
            where !RoleCatalog.Ids.ContainsKey(RoleCatalog.Current(r))
            select $"{s.Id}: {r}";
        Assert.Empty(missing);
    }

    [Fact]
    public void Un_rol_no_sale_dos_veces_en_la_misma_lista()
    {
        foreach (var s in ServiceCatalog.All)
        {
            var all = RoleCatalog.For(s.Id).SelectMany(g => g.Values).ToList();
            Assert.Equal(all.Distinct(StringComparer.OrdinalIgnoreCase), all);
        }
    }

    [Fact]
    public void Las_sugerencias_de_un_rol_dependen_del_destino()
    {
        var a = One("vm", "sku", "Standard_D4s_v5");
        a.Nodes.Add(
            new Node
            {
                Id = "app",
                Name = "app",
                Service = "appService",
            }
        );
        a.Links.Add(
            new Link
            {
                Id = "l",
                From = "app",
                To = "n",
                Kind = LinkKind.Rbac,
            }
        );
        var role = ServiceCatalog.Links[LinkKind.Rbac].Props.First(p => p.Key == "role");
        var offered = Suggestions.For(a, "l", role);
        Assert.Contains("Virtual Machine Contributor", offered.SelectMany(g => g.Values));
        Assert.Equal(General, offered[^1].Values);
        a.Links[0].To = "nadie";
        Assert.Empty(Suggestions.For(a, "l", role));
    }

    [Theory]
    [MemberData(nameof(Values))]
    public void Cada_plan_sugerido_es_texto_libre_y_lo_acepta_el_exportador(string service, string key, string value)
    {
        var def = ServiceCatalog.Get(service).Prop(key)!;
        Assert.Equal(PropType.Text, def.Type);
        foreach (var format in Enum.GetValues<IacFormat>())
        {
            var made = IacExporter.Export(One(service, key, value), new IacOptions(format));
            // Lo que el exportador no reconoce se pide como dato, citando lo que pone el diagrama.
            Assert.DoesNotContain(made.Params, p => p.Description.Contains($"«{value}»", StringComparison.Ordinal));
        }
        if (service is "appService" or "aiSearch")
            Assert.NotNull(NetworkSupport.Tier(service, value));
    }

    [Fact]
    public void Un_valor_fuera_de_la_lista_se_sigue_aceptando()
    {
        var prop = ServiceCatalog.Get("vm").Prop("sku")!;
        Assert.DoesNotContain("Standard_M128s", prop.Suggestions);
        Assert.Null(ProposalApplier.Invalid(prop, "sku", "Standard_M128s"));
    }
}
