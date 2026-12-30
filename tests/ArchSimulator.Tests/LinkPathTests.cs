using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public class LinkPathTests
{
    private static Node At(string id, double x, double y, string service = "vm") =>
        new()
        {
            Id = id,
            Service = service,
            Name = id,
            X = x,
            Y = y,
            W = 104,
            H = 84,
        };

    private static Architecture Arch(LinkRoute? route = null) =>
        new()
        {
            Nodes = [At("a", 0, 0), At("b", 400, 100), At("c", 0, 400), At("kv", 400, 400, "keyVault")],
            Links =
            [
                new()
                {
                    Id = "l",
                    Kind = LinkKind.Traffic,
                    From = "a",
                    To = "b",
                    Route = route,
                },
            ],
        };

    private static List<List<(double X, double Y)>> Legs(Architecture a) => LinkPath.Legs(a.Find("a")!, a.Find("b")!, a.Links[0].Route);

    [Theory]
    [InlineData(LinkShape.Curve)]
    [InlineData(LinkShape.Straight)]
    [InlineData(LinkShape.Elbow)]
    public void Pasa_por_los_extremos_y_los_puntos_elegidos(LinkShape shape)
    {
        var a = Arch(
            new()
            {
                Shape = shape,
                Start = new(.5, 1),
                End = new(0, .5),
                Bends = [new(100, 300), new(250, 20)],
            }
        );
        var legs = Legs(a);
        Assert.Equal(3, legs.Count);
        Assert.Equal(LinkPath.Point(a.Find("a")!, new(.5, 1)), legs[0][0]);
        Assert.Equal((100, 300), legs[0][^1]);
        Assert.Equal((250, 20), legs[1][^1]);
        Assert.Equal(LinkPath.Point(a.Find("b")!, new(0, .5)), legs[2][^1]);
        foreach (var (l, n) in legs.Zip(legs.Skip(1)))
            Assert.Equal(l[^1], n[0]);
    }

    private static List<(double X, double Y)> Slide(Architecture a, int segment, double x, double y)
    {
        var bends = LinkPath.Slide(a.Find("a")!, a.Find("b")!, LinkPath.Corners(Legs(a)), segment, (x, y), 6);
        a.Links[0].Route = (a.Links[0].Route ?? LinkRoute.Default) with { Shape = LinkShape.Elbow, Bends = [.. bends.Select(p => new LinkBend(p.X, p.Y))] };
        return LinkPath.Corners(Legs(a));
    }

    private static Architecture Level()
    {
        var a = Arch(
            new()
            {
                Shape = LinkShape.Elbow,
                Start = new(1, .5),
                End = new(0, .5),
            }
        );
        a.Find("b")!.Y = 0;
        return a;
    }

    [Theory]
    [InlineData(-120)]
    [InlineData(90)]
    public void Arrastrar_una_linea_horizontal_la_mueve_entera(double y)
    {
        var a = Level();
        var before = LinkPath.Corners(Legs(a));
        Assert.Equal(2, before.Count);
        var after = Slide(a, 0, 250, before[0].Y + y);
        // Sale, sube, cruza, baja y llega: sin volver nunca por donde ha venido.
        Assert.Equal(6, after.Count);
        Assert.Equal((before[0], before[1]), (after[0], after[^1]));
        Assert.Equal((before[0].Y + y, before[0].Y + y), (after[2].Y, after[3].Y));
        Assert.True(after[3].X - after[2].X > 200);
        for (var i = 2; i < after.Count; i++)
        {
            var (p, q, r) = (after[i - 2], after[i - 1], after[i]);
            Assert.True((q.X - p.X) * (r.X - q.X) + (q.Y - p.Y) * (r.Y - q.Y) >= 0);
        }
    }

    [Fact]
    public void Con_salida_automatica_tampoco_se_forma_un_pico()
    {
        var a = Arch(new() { Shape = LinkShape.Elbow });
        a.Find("b")!.Y = 0;
        var after = Slide(a, 0, 250, -150);
        Assert.Contains(after.Zip(after.Skip(1)), s => s.First.Y == -150 && s.Second.Y == -150 && Math.Abs(s.First.X - s.Second.X) > 200);
        Assert.Equal(after.Count, after.Distinct().Count());
    }

    [Theory]
    [InlineData(-150)]
    [InlineData(180)]
    public void Devolver_la_linea_a_su_sitio_la_deja_como_estaba(double away)
    {
        var a = Arch(new() { Shape = LinkShape.Elbow });
        a.Find("b")!.Y = 0;
        var before = LinkPath.Corners(Legs(a));
        var moved = Slide(a, 0, 250, before[0].Y + away);
        var across = moved.FindIndex(p => p.Y == before[0].Y + away);
        Assert.Equal(before, Slide(a, across, 250, before[0].Y + 4));
        Assert.Empty(a.Links[0].Route!.Bends);
    }

    [Fact]
    public void Alinear_un_tramo_con_el_de_al_lado_quita_el_angulo()
    {
        var a = Level();
        var y = LinkPath.Corners(Legs(a))[0].Y;
        Slide(a, 0, 250, y - 120);
        Assert.Equal(2, Slide(a, 2, 250, y + 4).Count);
        Assert.Empty(a.Links[0].Route!.Bends);
    }

    [Fact]
    public void Mover_el_tramo_vertical_conserva_las_alturas()
    {
        var a = Arch(
            new()
            {
                Shape = LinkShape.Elbow,
                Start = new(1, .5),
                End = new(0, .5),
            }
        );
        var before = LinkPath.Corners(Legs(a));
        Assert.Equal(4, before.Count);
        var after = Slide(a, 1, before[1].X + 60, 999);
        Assert.Equal([before[0], (before[1].X + 60, before[1].Y), (before[2].X + 60, before[2].Y), before[3]], after);
    }

    [Fact]
    public void Angulos_rectos_no_tiene_tramos_inclinados()
    {
        LinkAnchor?[] sides = [null, new(0, .5), new(1, .5), new(.5, 0), new(.5, 1)];
        foreach (var s in sides)
        foreach (var e in sides)
        foreach (LinkBend[] bends in new[] { [], [new LinkBend(200, 300)], new LinkBend[] { new(-80, 50), new(200, 300) } })
        {
            var pts = LinkPath.Sample(
                Legs(
                    Arch(
                        new()
                        {
                            Shape = LinkShape.Elbow,
                            Start = s,
                            End = e,
                            Bends = bends,
                        }
                    )
                )
            );
            Assert.All(pts.Zip(pts.Skip(1)), t =>
                Assert.True(Math.Abs(t.First.X - t.Second.X) < .01 || Math.Abs(t.First.Y - t.Second.Y) < .01, $"{s} {e} {bends.Length} {t}")
            );
        }
    }

    [Fact]
    public void Extremo_va_al_borde_mas_cercano_y_se_centra()
    {
        var n = At("a", 0, 0);
        var b = LinkPath.Box(n);
        Assert.Equal(new(1, .5), LinkPath.Nearest(n, 900, n.H / 2 + 5));
        Assert.Equal(new(.5, 0), LinkPath.Nearest(n, n.W / 2, -50));
        var p = LinkPath.Nearest(n, b.X - 10, b.Y + 10);
        Assert.Equal(0, p.X);
        Assert.Equal(10 / b.H, p.Y, 6);
    }

    [Fact]
    public void Mover_conserva_la_forma_solo_si_van_los_dos_extremos()
    {
        var a = Arch(new() { Bends = [new(200, 200)] });
        a.Nodes.Add(
            new()
            {
                Id = "rg",
                Service = "resourceGroup",
                Name = "rg",
                W = 900,
                H = 900,
            }
        );
        Geometry.Move(a, a.Find("a")!, 50, 0);
        Assert.Equal(new(200, 200), a.Links[0].Route!.Bends[0]);
        a.Find("a")!.Parent = a.Find("b")!.Parent = "rg";
        Geometry.Move(a, a.Find("rg")!, 50, 10);
        Assert.Equal(new(250, 210), a.Links[0].Route!.Bends[0]);
    }

    [Fact]
    public void Se_guarda_y_un_archivo_no_rompe_el_lienzo()
    {
        var a = Arch(
            new()
            {
                Shape = LinkShape.Elbow,
                Start = new(0, .25),
                Bends = [new(1, 2)],
            }
        );
        var r = a.Clone().Links[0].Route!;
        Assert.Equal((LinkShape.Elbow, new LinkAnchor(0, .25), new LinkBend(1, 2)), (r.Shape, r.Start!, r.Bends[0]));
        const string nodes =
            """{"nodes":[{"id":"a","service":"vm"},{"id":"b","service":"vm"}],"links":[{"id":"l","kind":"traffic","from":"a","to":"b","route":""";
        Assert.Null(ArchJson.Deserialize(nodes + """{"start":{"x":0.4,"y":0.4},"bends":null}}]}""").Links[0].Route);
        Assert.Equal(new(1, 0), ArchJson.Deserialize(nodes + """{"start":{"x":50,"y":-3},"bends":[{"x":1e300,"y":0},null]}}]}""").Links[0].Route!.Start);
    }

    [Fact]
    public void Ordenar_quita_los_puntos_y_conserva_lados_y_forma()
    {
        var a = AutoLayout.Arrange(
            Arch(
                new()
                {
                    Shape = LinkShape.Elbow,
                    End = new(0, .5),
                    Bends = [new(200, 200)],
                }
            )
        );
        Assert.Empty(a.Links[0].Route!.Bends);
        Assert.Equal((LinkShape.Elbow, new LinkAnchor(0, .5)), (a.Links[0].Route!.Shape, a.Links[0].Route!.End!));
    }

    [Fact]
    public void Solo_cambia_a_extremos_compatibles()
    {
        var a = Arch();
        a.Nodes.Add(At("s", 0, 0, "subnet"));
        var l = a.Links[0];
        Node N(string id) => a.Find(id)!;
        Assert.True(LinkPath.CanReconnect(a, l, N("a"), N("kv")));
        Assert.False(LinkPath.CanReconnect(a, l, N("a"), N("a")));
        Assert.False(LinkPath.CanReconnect(a, l, N("a"), N("s")));
        a.Links.Add(
            new()
            {
                Id = "m",
                Kind = LinkKind.Traffic,
                From = "a",
                To = "kv",
            }
        );
        Assert.False(LinkPath.CanReconnect(a, l, N("a"), N("kv")));
    }

    [Fact]
    public void Formato_del_texto_se_guarda_se_copia_y_se_limpia()
    {
        var a = Arch();
        a.Links.Add(
            new()
            {
                Id = "m",
                Kind = LinkKind.Traffic,
                From = "a",
                To = "c",
            }
        );
        var st = new EditorState();
        st.Open(a);
        st.SetLinkText(
            "l",
            new()
            {
                Size = 99,
                Bold = true,
                Color = "red;x",
            }
        );
        Assert.Equal(new TextStyle { Size = TextStyle.MaxSize, Bold = true }, st.Arch.Clone().Links[0].Text);
        st.SpreadLinkText("l");
        Assert.Equal(TextStyle.MaxSize, st.Arch.Links[1].Text!.Size);
        st.Undo();
        Assert.Null(st.Arch.Links[1].Text);
        st.SetLinkText("l", TextStyle.LinkDefault);
        Assert.Null(st.Arch.Links[0].Text);
    }

    [Fact]
    public void Una_linea_larga_se_puede_pulsar_en_cualquier_punto()
    {
        var a = At("a", 0, 0);
        var b = At("b", 3000, 0);
        var legs = LinkPath.Legs(a, b, new() { Shape = LinkShape.Straight });
        var y = legs[0][0].Y;
        for (var x = 200d; x < 2800; x += 13)
            Assert.True(LinkPath.DistanceTo(legs, x, y + 3) < 3.1);
        Assert.Equal((legs[0][0].X + legs[0][^1].X) / 2, LinkPath.Middle(legs).X, 1);
    }
}
