using ArchSimulator.Core.Model;
using ArchSimulator.Core.Rules;

namespace ArchSimulator.Tests;

public class TemplateTests
{
    public static TheoryData<string> Ids => [.. Templates.All.Select(t => t.Id)];
    private static readonly DateOnly Today = new(2026, 12, 29);

    [Theory, MemberData(nameof(Ids))]
    public void Plantillas_sin_gaps_criticos_ni_altos(string id)
    {
        var a = Templates.All.First(t => t.Id == id).Create();
        var r = new Evaluator().Evaluate(a, Today);
        Assert.Empty(r.Gaps.Where(g => g.Rule.Severity >= Severity.High).Select(g => $"{g.Rule.Id} {g.Check.Status}: {g.Check.Message}"));
        Assert.Equal(Verdict.Apta, r.Verdict);
    }

    [Theory, MemberData(nameof(Ids))]
    public void Plantillas_se_colocan_sin_solapes_y_dentro_de_su_contenedor(string id)
    {
        var a = Templates.All.First(t => t.Id == id).Create();
        foreach (var n in a.Nodes)
        {
            if (a.Find(n.Parent) is { } p)
                Assert.True(n.X >= p.X && n.Y >= p.Y && n.X + n.W <= p.X + p.W && n.Y + n.H <= p.Y + p.H, $"{n.Id} fuera de {p.Id}");
            foreach (var m in a.Nodes.Where(m => m != n && m.Parent == n.Parent))
                Assert.False(n.X < m.X + m.W && m.X < n.X + n.W && n.Y < m.Y + m.H && m.Y < n.Y + n.H, $"{n.Id} solapa {m.Id}");
        }
    }

    [Theory, MemberData(nameof(Ids))]
    public void Json_ida_y_vuelta(string id)
    {
        var json = ArchJson.Serialize(Templates.All.First(t => t.Id == id).Create());
        Assert.Equal(json, ArchJson.Serialize(ArchJson.Deserialize(json)));
    }
}
