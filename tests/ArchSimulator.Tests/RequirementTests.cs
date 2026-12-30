using ArchSimulator.Core.Model;
using ArchSimulator.Core.Rules;
using ArchSimulator.Core.Trace;
using ArchSimulator.Shared.Editor;
using static ArchSimulator.Core.Model.LinkKind;
using static ArchSimulator.Core.Model.RequirementKind;
using static ArchSimulator.Core.Rules.RuleStatus;

namespace ArchSimulator.Tests;

public class RequirementTests
{
    private static readonly DateOnly Today = new(2026, 12, 30);

    private static RequirementResult Check(ArchBuilder b, RequirementKind kind, string from, string to, int? port = null, bool allowProxy = false) =>
        new TraceEngine(b.Arch).Check(
            new()
            {
                Kind = kind,
                From = from,
                To = to,
                Port = port,
                AllowProxy = allowProxy,
            }
        );

    private static void Is(RuleStatus expected, RequirementResult r, string text = "")
    {
        Assert.True(r.Status == expected, $"{r.Status}: {r.Message}\n{string.Join("\n", r.Legs.SelectMany(l => l.Hops))}");
        Assert.Contains(text, r.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static ArchBuilder Sql(params string[] props) => new ArchBuilder("t").Node("net", "internet").Node("sql", "sqlDatabase", null, null, props);

    /// <summary>Dos VM en la misma VNet, con el NSG indicado en la de destino.</summary>
    private static ArchBuilder Vms(string? nsg = null, params string[] target)
    {
        var b = new ArchBuilder("t")
            .Node("v", "vnet", null, null, "addressSpace=10.0.0.0/16")
            .Node("s1", "subnet", "v", null, "prefix=10.0.1.0/24", "defaultOutboundAccess=disabled")
            .Node("s2", "subnet", "v", null, "prefix=10.0.2.0/24")
            .Node("a", "vm", "s1")
            .Node("b", "vm", "s2", null, target);
        return nsg is null ? b : b.Node("n", "nsg", null, null, "rules=" + nsg).Link(Association, "n", "s2");
    }

    /// <summary>VM y SQL con private endpoint, sin zona DNS.</summary>
    private static ArchBuilder PrivateSql(string approval = "approved") =>
        Vms()
            .Node("pe", "privateEndpoint", "s2", null, "approval=" + approval)
            .Node("sql", "sqlDatabase", null, null, "publicNetworkAccess=disabled")
            .Link(PrivateEndpoint, "pe", "sql");

    [Theory]
    [InlineData("enabled", Fail)]
    [InlineData("disabled", Pass)]
    [InlineData(null, Unknown)]
    public void Internet_no_debe_llegar_a_sql(string? access, RuleStatus expected) =>
        Is(expected, Check(Sql(access is null ? [] : ["publicNetworkAccess=" + access]), MustNotReach, "net", "sql"));

    [Fact]
    public void El_dato_que_falta_se_puede_declarar() => Assert.Equal("sql.publicNetworkAccess", Check(Sql(), MustNotReach, "net", "sql").Missing);

    [Theory]
    [InlineData("100 Deny Inbound * * * *", Pass, Fail)]
    [InlineData("100 Allow Inbound Tcp * * 443", Fail, Pass)]
    [InlineData(null, Fail, Pass)]
    public void Un_nsg_decide_en_los_dos_sentidos(string? nsg, RuleStatus forbidden, RuleStatus required)
    {
        Is(forbidden, Check(Vms(nsg, "listenPorts=443"), MustNotReach, "a", "b"));
        Is(required, Check(Vms(nsg, "listenPorts=443"), MustReach, "a", "b"));
    }

    [Fact]
    public void Lo_prohibido_mira_todos_los_puertos()
    {
        const string nsg = "100 Deny Inbound Tcp * * 443\n200 Allow Inbound Tcp * * 8080\n300 Deny Inbound * * * *";
        Is(Fail, Check(Vms(nsg, "listenPorts=443, 8080"), MustNotReach, "a", "b"), "8080");
        Is(Pass, Check(Vms(nsg, "listenPorts=443, 8080"), MustNotReach, "a", "b", 443));
        // De un rango no se conocen todos los puertos.
        Is(Unknown, Check(Vms("100 Deny Inbound * * * *", "listenPorts=443,8000-9000"), MustNotReach, "a", "b"), "puerto");
        Is(Unknown, Check(Vms("100 Deny Inbound * * * *"), MustNotReach, "a", "b"), "puerto");
    }

    [Fact]
    public void Que_nadie_escuche_no_es_aislamiento() => Is(Fail, Check(Vms(null, "listenPorts=443"), MustNotReach, "a", "b", 22), "La red lo permite");

    [Fact]
    public void Que_falte_un_rol_no_es_aislamiento()
    {
        var b = Sql("publicNetworkAccess=enabled", "localAuth=disabled")
            .Node("app", "appService", null, null, "identity=system")
            .Link(Traffic, "app", "sql", "auth=managedIdentity");
        Is(Fail, Check(b, MustNotReach, "app", "sql"));
        Is(Fail, Check(b, MustReach, "app", "sql"), "rol");
    }

    [Fact]
    public void Un_dns_sin_enlazar_no_aisla_el_private_endpoint()
    {
        Is(Fail, Check(PrivateSql(), MustNotReach, "a", "sql"), "a través de pe");
        Is(Pass, Check(PrivateSql("rejected"), MustNotReach, "a", "sql"));
    }

    [Fact]
    public void Un_diseno_a_medias_no_demuestra_nada()
    {
        var loose = new ArchBuilder("t").Node("a", "vm").Node("sql", "sqlDatabase", null, null, "publicNetworkAccess=enabled");
        Is(Unknown, Check(loose, MustNotReach, "a", "sql"), "subnet");
        Is(Fail, Check(loose, MustReach, "a", "sql"), "subnet");
    }

    [Fact]
    public void Una_nva_de_reglas_desconocidas_deja_la_duda()
    {
        var b = Vms(null, "listenPorts=443")
            .Node("s3", "subnet", "v", null, "prefix=10.0.3.0/24")
            .Node("nva", "vm", "s3", null, "ipForwarding=true", "ip=10.0.3.4")
            .Node("rt", "routeTable", null, null, "routes=10.0.2.0/24 VirtualAppliance 10.0.3.4")
            .Link(Association, "rt", "s1");
        Is(Unknown, Check(b, MustNotReach, "a", "b"), "NVA");
    }

    private static ArchBuilder Fronted(string? port = null)
    {
        var b = new ArchBuilder("t")
            .Node("net", "internet")
            .Node("afd", "frontDoor")
            .Node("app", "appService", null, null, "publicNetworkAccess=selected", "allowedNetworks=AzureFrontDoor.Backend")
            .Link(Traffic, "net", "afd");
        return port is null ? b.Link(Traffic, "afd", "app") : b.Link(Traffic, "afd", "app", "port=" + port);
    }

    [Fact]
    public void Llegar_a_traves_de_un_proxy_tambien_es_llegar()
    {
        Is(Fail, Check(Fronted(), MustNotReach, "net", "app"), "a través de afd");
        Is(Pass, Check(Fronted(), MustNotReach, "net", "app", allowProxy: true));
        Is(Pass, Check(Fronted(), MustReach, "net", "app"), "a través de afd");
        // Sin el proxy no hay camino.
        Is(
            Fail,
            Check(new ArchBuilder("t").Node("net", "internet").Node("app", "appService", null, null, "publicNetworkAccess=disabled"), MustReach, "net", "app")
        );
    }

    [Fact]
    public void El_proxy_solo_cuenta_en_el_puerto_que_publica() => Is(Fail, Check(Fronted("80"), MustReach, "net", "app", 443));

    [Fact]
    public void Es_critico_y_admite_una_excepcion_por_requisito()
    {
        var a = Sql("publicNetworkAccess=enabled").Node("st", "storage", null, null, "publicNetworkAccess=enabled").Arch;
        Assert.DoesNotContain(new Evaluator().Evaluate(a, Today).Findings, f => f.Rule.Id.StartsWith("REQ-", StringComparison.Ordinal));
        foreach (var to in new[] { "sql", "st" })
            a.Requirements.Add(
                new()
                {
                    Kind = MustNotReach,
                    From = "net",
                    To = to,
                }
            );
        a.Exemptions.Add(
            new()
            {
                RuleId = "REQ-002",
                ElementId = a.Requirements[0].Id,
                Justification = "x",
                Owner = "y",
                Expires = Today,
            }
        );
        var r = new Evaluator().Evaluate(a, Today);
        Assert.Equal(Verdict.NoApta, r.Verdict);
        Assert.Equal(["st"], r.Gaps.Where(g => g.Rule.Id == "REQ-002").Select(g => g.Check.Elements[2]));
    }

    [Fact]
    public void Sin_requisitos_el_archivo_no_cambia()
    {
        var a = Sql().Arch;
        Assert.DoesNotContain("requirements", ArchJson.Serialize(a));
        a.Requirements.Add(
            new()
            {
                Kind = MustNotReach,
                From = "net",
                To = "sql",
                Reason = "PCI",
            }
        );
        var back = Assert.Single(a.Clone().Requirements);
        Assert.Equal((a.Requirements[0].Id, MustNotReach, "PCI"), (back.Id, back.Kind, back.Reason));
        Assert.Null(back.Port);
    }

    [Fact]
    public void Un_archivo_con_requisitos_rotos_se_abre()
    {
        var a = Sql().Arch;
        a.Requirements.AddRange([
            new() { From = "net", To = "no-existe" },
            new() { From = "net", To = "net" },
            new()
            {
                From = "net",
                To = "sql",
                Port = 70000,
            },
            new()
            {
                Id = "sql",
                From = "net",
                To = "sql",
                Protocol = "raro",
            },
        ]);
        var r = Assert.Single(a.Clone().Requirements);
        Assert.Equal("Tcp", r.Protocol);
        Assert.NotEqual("sql", r.Id);
        Assert.Empty(
            ArchJson
                .Deserialize(ArchJson.Serialize(a).Replace("\"requirements\": [", "\"requirements\": null, \"x\": [", StringComparison.Ordinal))
                .Requirements
        );
    }

    [Fact]
    public void Eliminar_un_elemento_quita_sus_requisitos_y_deshacer_los_devuelve()
    {
        var s = new EditorState();
        s.Open(Sql("publicNetworkAccess=enabled").Arch);
        Assert.True(
            s.Require(
                new()
                {
                    Kind = MustNotReach,
                    From = "net",
                    To = "sql",
                }
            )
        );
        Assert.False(
            s.Require(
                new()
                {
                    Kind = MustNotReach,
                    From = "net",
                    To = "sql",
                }
            )
        );
        Assert.Equal(Verdict.NoApta, s.Report.Verdict);
        s.Mutate(a => a.Remove("sql"));
        Assert.Empty(s.Arch.Requirements);
        s.Undo();
        Assert.Single(s.Arch.Requirements);
    }

    [Fact]
    public void La_traza_del_requisito_ensena_el_camino_que_lo_incumple()
    {
        var s = new EditorState();
        var b = PrivateSql();
        s.Open(b.Arch);
        var r = new Requirement
        {
            Kind = MustNotReach,
            From = "a",
            To = "sql",
        };
        s.Require(r);
        s.StartTrace(r);
        Assert.Equal("pe", s.Trace[^1].Request.To);
        Assert.Equal(TraceOutcome.Allowed, s.Trace[^1].Outcome);
        // Al cambiar algo a mano vuelve a ser una traza normal.
        s.TraceIdentity = true;
        s.RunTrace();
        Assert.Equal("sql", s.Trace[^1].Request.To);
    }

    [Fact]
    public void Sugiere_aislar_los_datos_de_internet_una_sola_vez()
    {
        var s = new EditorState();
        s.Open(Sql("publicNetworkAccess=disabled").Node("st", "storage").Node("kv", "keyVault").Arch);
        Assert.Equal(["sql", "st"], s.UnprotectedData.Select(r => r.To));
        s.ProtectData();
        Assert.Empty(s.UnprotectedData);
        Assert.Equal(2, s.Arch.Requirements.Count);
        s.Undo();
        Assert.Empty(s.Arch.Requirements);
    }
}
