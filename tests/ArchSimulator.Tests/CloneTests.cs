using System.Collections;
using System.Reflection;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Tests;

public class CloneTests
{
    private static Architecture Full()
    {
        var a = new Architecture
        {
            Name = "todo",
            CleanLines = true,
            Meta = new()
            {
                Description = "d",
                PrimaryRegion = "spaincentral",
                SecondaryRegion = "swedencentral",
                Criticality = "high",
                DataClassification = "internal",
                RtoHours = 4,
                RpoHours = 1,
                TargetSlo = 99.9,
            },
        };
        a.Nodes.Add(
            new()
            {
                Id = "red",
                Service = "vnet",
                Name = "red",
                Scope = "red",
                Props = { ["addressSpace"] = "10.0.0.0/16" },
                Usage = new() { ["dataGb"] = 5 },
                X = 1,
                Y = 2,
                W = 3,
                H = 4,
                Open = true,
                Text = new() { Size = 14, Color = "#112233" },
                Fill = "#aabbcc",
                Stroke = "#ddeeff",
                Source = "cita",
            }
        );
        a.Nodes.Add(
            new()
            {
                Id = "sub",
                Service = "subnet",
                Name = "sub",
                Parent = "red",
            }
        );
        a.Links.Add(
            new()
            {
                Id = "l",
                Kind = LinkKind.Association,
                From = "red",
                To = "sub",
                Props = { ["port"] = "443" },
                Label = "texto",
                Text = new() { Size = 13 },
                Route = new()
                {
                    Shape = LinkShape.Elbow,
                    Start = new(0, .5),
                    End = new(1, .5),
                    Bends = [new(5, 6)],
                },
            }
        );
        a.Exemptions.Add(
            new()
            {
                RuleId = "NET-001",
                ElementId = "red",
                Justification = "j",
                Owner = "o",
                Expires = new(2030, 1, 2),
            }
        );
        a.Requirements.Add(
            new()
            {
                Id = "r",
                Kind = RequirementKind.MustNotReach,
                From = "red",
                To = "sub",
                Protocol = "Udp",
                Port = 53,
                Reason = "porque sí",
                AllowProxy = true,
            }
        );
        a.Decisions.Add(
            new()
            {
                Id = "d",
                Title = "t",
                Status = DecisionStatus.Accepted,
                Date = new(2026, 1, 2),
                Context = "c",
                Alternatives = "a",
                Choice = "e",
                Consequences = "s",
                Elements = ["red"],
            }
        );
        a.Annotations.Add(
            new()
            {
                Id = "n",
                Kind = AnnotationKind.Arrow,
                Text = "x",
                X = 1,
                Y = 2,
                W = 30,
                H = 40,
                Style = new() { Size = 15 },
                Align = NoteAlign.Right,
                Fill = "#aabbcc",
                Stroke = "#ddeeff",
                StrokeWidth = 3,
                Dashed = true,
                Behind = true,
                Start = new(1, 2, "red", new(0, .5)),
                End = new(3, 4),
                Bend = new(5, 6),
                Heads = ArrowHeads.Both,
            }
        );
        return a;
    }

    [Fact]
    public void La_copia_es_igual_que_guardar_y_volver_a_abrir()
    {
        foreach (var a in Templates.All.Select(t => t.Create()).Append(Full()))
            Assert.Equal(ArchJson.Serialize(ArchJson.Deserialize(ArchJson.Serialize(a))), ArchJson.Serialize(a.Clone()));
    }

    [Fact]
    public void La_copia_no_comparte_nada_que_se_pueda_modificar()
    {
        var a = Full();
        var mine = Reachable(a);
        Assert.True(mine.Count > 15, "El recorrido no llega a todo.");
        Assert.Empty(Reachable(a.Clone()).Intersect(mine, ReferenceEqualityComparer.Instance).Select(o => o!.GetType().Name));
    }

    /// <summary>Si alguien añade un campo al modelo, este ejemplo tiene que rellenarlo para que las otras pruebas lo cubran.</summary>
    [Fact]
    public void El_ejemplo_rellena_todos_los_campos()
    {
        var empty = Reachable(Full())
            .Where(o => o is not IEnumerable)
            .SelectMany(o => Fields(o).Where(p => p.GetValue(o) is null).Select(p => $"{o.GetType().Name}.{p.Name}"))
            .Distinct()
            .Order();
        // La subnet del ejemplo va casi vacía a propósito, así que se miran los campos que nadie rellena.
        var filled = Reachable(Full())
            .Where(o => o is not IEnumerable)
            .SelectMany(o => Fields(o).Where(p => p.GetValue(o) is not null).Select(p => $"{o.GetType().Name}.{p.Name}"))
            .ToHashSet();
        Assert.Equal([], empty.Except(filled));
    }

    private static IEnumerable<PropertyInfo> Fields(object o) =>
        o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && p.GetIndexParameters().Length == 0);

    /// <summary>Los objetos del modelo que se pueden modificar. Los record son inmutables y se pueden compartir.</summary>
    private static HashSet<object> Reachable(object root)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        void Visit(object? o)
        {
            if (o is null or string || o.GetType().IsValueType || o.GetType().GetMethod("<Clone>$") is not null || !seen.Add(o))
                return;
            if (o is IDictionary)
                return;
            if (o is IEnumerable items)
                foreach (var i in items)
                    Visit(i);
            else
                foreach (var p in Fields(o))
                    Visit(p.GetValue(o));
        }
        Visit(root);
        return seen;
    }
}
