using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public class GeometryTests
{
    private static Architecture Arch() =>
        AutoLayout.Arrange(new ArchBuilder("t").Node("v", "vnet").Node("s", "subnet", "v").Node("a", "vm", "s").Node("b", "vm", "s").Arch);

    [Theory]
    [InlineData(208, 10, 2)]
    [InlineData(10, 168, 2)]
    [InlineData(1, 1, Geometry.MinScale)]
    [InlineData(9999, 9999, Geometry.MaxScale)]
    public void Icono_mantiene_la_proporcion_y_los_limites(double dx, double dy, double scale)
    {
        var a = Arch();
        var n = a.Find("a")!;
        Geometry.Resize(a, n, n.X + dx, n.Y + dy);
        Assert.Equal((AutoLayout.NodeW * scale, AutoLayout.NodeH * scale), (n.W, n.H));
    }

    [Fact]
    public void Contenedor_no_encoge_por_debajo_de_su_contenido()
    {
        var a = Arch();
        var s = a.Find("s")!;
        Geometry.Resize(a, s, s.X, s.Y);
        Assert.All(a.Nodes.Where(n => n.Parent == "s"), n => Assert.True(n.X + n.W <= s.X + s.W && n.Y + n.H <= s.Y + s.H));
    }

    [Fact]
    public void Ordenar_respeta_el_tamano_y_no_solapa()
    {
        var a = Arch();
        var n = a.Find("a")!;
        var b = a.Find("b")!;
        Geometry.Resize(a, n, n.X + 312, n.Y);
        AutoLayout.Arrange(a);
        Assert.Equal(312, n.W);
        Assert.True(b.X >= n.X + n.W || n.X >= b.X + b.W || b.Y >= n.Y + n.H || n.Y >= b.Y + b.H);
        Assert.True(n.X + n.W <= a.Find("s")!.X + a.Find("s")!.W);
    }

    [Fact]
    public void Texto_grande_en_icono_no_encoge_el_dibujo_y_se_puede_revertir()
    {
        var a = Arch();
        var n = a.Find("a")!;
        var (w, h) = (n.W, n.H);
        var icon = Geometry.IconSize(n.H, 12);
        Geometry.SetText(a, n, new() { Size = 24, Italic = true });
        Assert.Equal(icon, Geometry.IconSize(n.H, 24));
        Assert.Equal(w * 2, n.W);
        var s = a.Find("s")!;
        Assert.True(n.X >= s.X && n.X + n.W <= s.X + s.W && n.Y + n.H <= s.Y + s.H);
        Geometry.SetText(a, n, null);
        Assert.Equal((w, h), (n.W, n.H));
        Assert.Null(n.Text);
    }

    [Fact]
    public void Titulo_grande_de_contenedor_no_tapa_el_contenido()
    {
        var a = Arch();
        var s = a.Find("s")!;
        var v = a.Find("v")!;
        Geometry.SetText(a, s, new() { Size = 28 });
        Assert.All(a.Nodes.Where(n => n.Parent == "s"), n => Assert.True(n.Y >= s.Y + AutoLayout.Header(s)));
        Assert.True(s.Y >= v.Y + AutoLayout.Header(v));
        AutoLayout.Arrange(a);
        Assert.All(a.Nodes.Where(n => n.Parent == "s"), n => Assert.True(n.Y >= s.Y + 50));
    }

    [Fact]
    public void Formato_se_guarda_y_un_archivo_no_inyecta_css()
    {
        var a = Arch();
        Geometry.SetText(
            a,
            a.Find("a")!,
            new()
            {
                Size = 16,
                Bold = false,
                Color = "#b0271f",
            }
        );
        Assert.Equal(
            new TextStyle
            {
                Size = 16,
                Bold = false,
                Color = "#b0271f",
            },
            a.Clone().Find("a")!.Text
        );
        var bad = ArchJson
            .Deserialize("""{"nodes":[{"id":"a","service":"vm","name":"a","text":{"size":9999,"color":"red;background:url(//x)"}}]}""")
            .Find("a")!
            .Text!;
        Assert.Equal(TextStyle.MaxSize, bad.Size);
        Assert.Null(bad.Color);
        Assert.True(bad.Bold);
    }

    [Fact]
    public void Copiar_formato_solo_a_los_de_su_clase()
    {
        var st = new EditorState();
        st.Open(Arch());
        st.SetText("a", new() { Size = 18 });
        st.SpreadText("a");
        Assert.Equal(18, st.Arch.Find("b")!.Text!.Size);
        Assert.Null(st.Arch.Find("s")!.Text);
        st.Undo();
        Assert.Null(st.Arch.Find("b")!.Text);
    }

    [Theory]
    [InlineData("managementGroup")]
    [InlineData("subscription")]
    [InlineData("resourceGroup")]
    [InlineData("region")]
    [InlineData("vnet")]
    [InlineData("subnet")]
    public void Cualquier_contenedor_cambia_de_color(string service)
    {
        var a = new Architecture();
        foreach (var id in new[] { "uno", "dos" })
            a.Nodes.Add(
                new()
                {
                    Id = id,
                    Service = service,
                    Name = id,
                }
            );
        a.Nodes.Add(
            new()
            {
                Id = "otro",
                Service = "vm",
                Name = "otro",
            }
        );
        var st = new EditorState();
        st.Open(a, true);
        st.SetColors("uno", "#ffe0b2", "#d27a1c");
        st.SpreadColors("uno");
        var saved = st.Arch.Clone();
        Assert.Equal(("#ffe0b2", "#d27a1c"), (saved.Find("dos")!.Fill, saved.Find("dos")!.Stroke));
        Assert.Null(saved.Find("otro")!.Fill);
        st.SetColors("uno", "red;}", null);
        Assert.Null(st.Arch.Find("uno")!.Fill);
        st.Undo();
        st.Undo();
        Assert.Null(st.Arch.Find("dos")!.Fill);
    }

    [Fact]
    public void Un_archivo_no_puede_meter_css_en_el_color()
    {
        var a = new Architecture
        {
            Nodes =
            [
                new()
                {
                    Id = "rg",
                    Service = "resourceGroup",
                    Name = "rg",
                    Fill = "url(x)",
                    Stroke = "#12345g",
                },
            ],
        };
        var n = a.Clone().Nodes[0];
        Assert.Null(n.Fill);
        Assert.Null(n.Stroke);
    }

    [Fact]
    public void Tras_guardar_como_deshacer_no_vuelve_al_original()
    {
        var st = new EditorState();
        st.Open(Arch(), true);
        var original = st.Arch.Id;
        st.SetProp("a", "sku", "x");
        var copy = st.Arch.Clone();
        copy.Id = "copia";
        copy.Name = "t v2";
        st.BecomeCopy(copy);
        Assert.False(st.Dirty);
        st.Undo();
        Assert.Equal(("copia", "t v2"), (st.Arch.Id, st.Arch.Name));
        Assert.Null(st.Arch.Find("a")!.Get("sku"));
        st.Redo();
        Assert.NotEqual(original, st.Arch.Id);
    }

    [Theory]
    [InlineData("Portal", "Portal v2")]
    [InlineData("Portal v2", "Portal v4")]
    [InlineData("v2", "v2 v2")]
    public void Nombre_de_la_siguiente_version(string name, string expected) =>
        Assert.Equal(expected, ArchSimulator.Shared.Pages.Home.NextName(name, ["Portal v3"]));

    private static Architecture Cluster() =>
        AutoLayout.Arrange(
            new ArchBuilder("t").Node("v", "vnet").Node("s", "subnet", "v").Node("k", "aks", "s").Node("vm", "vm", "s").Node("fuera", "storage").Arch
        );

    [Fact]
    public void Aks_sin_pods_sigue_siendo_un_icono()
    {
        var a = ArchJson.Deserialize(ArchJson.Serialize(Cluster()));
        var k = a.Find("k")!;
        Assert.False(AutoLayout.IsContainer(k));
        Assert.Equal((AutoLayout.NodeW, AutoLayout.NodeH), (k.W, k.H));
        Assert.DoesNotContain("open", ArchJson.Serialize(a));
    }

    [Fact]
    public void Meter_un_pod_abre_el_cluster_y_aparta_lo_demas()
    {
        var a = Cluster();
        var k = a.Find("k")!;
        for (var i = 0; i < 6; i++)
        {
            var p = new Node
            {
                Id = "p" + i,
                Service = "pod",
                Name = "p" + i,
                W = AutoLayout.NodeW,
                H = AutoLayout.NodeH,
            };
            Assert.Equal(k, Geometry.DropTarget(a, "pod", k.X + 5, k.Y + 5));
            a.Nodes.Add(p);
            Geometry.PutInside(a, k, p);
        }
        Assert.True(AutoLayout.IsContainer(k));
        bool Inside(Node n, Node box) => n.X >= box.X && n.Y >= box.Y && n.X + n.W <= box.X + box.W && n.Y + n.H <= box.Y + box.H;
        bool Overlap(Node n, Node m) => n.X < m.X + m.W && m.X < n.X + n.W && n.Y < m.Y + m.H && m.Y < n.Y + n.H;
        var pods = a.Nodes.Where(n => n.Service == "pod").ToList();
        Assert.All(pods, p => Assert.True(Inside(p, k)));
        Assert.All(pods, p => Assert.DoesNotContain(pods, q => q != p && Overlap(p, q)));
        Assert.True(Inside(k, a.Find("s")!) && Inside(a.Find("s")!, a.Find("v")!) && Inside(a.Find("vm")!, a.Find("s")!));
        Assert.False(Overlap(k, a.Find("vm")!));
        Assert.False(Overlap(a.Find("v")!, a.Find("fuera")!));
        // Con pods dentro no se puede cerrar: dejarían de verse.
        Geometry.Close(a, k);
        Assert.True(k.Open);
        a.Nodes.RemoveAll(n => n.Service == "pod");
        Geometry.Close(a, k);
        Assert.False(AutoLayout.IsContainer(k));
    }

    [Fact]
    public void Un_archivo_con_pods_se_abre_mostrandolos()
    {
        var a = ArchJson.Deserialize("""{"nodes":[{"id":"k","service":"aks","name":"k"},{"id":"p","service":"pod","name":"p","parent":"k"}]}""");
        Assert.True(AutoLayout.IsContainer(a.Find("k")!));
    }

    private static List<string> Painted(EditorState st) => [.. Geometry.PaintOrder(st.Arch).Select(n => n.Id)];

    [Fact]
    public void Un_contenedor_nuevo_no_tapa_lo_que_ya_habia()
    {
        var st = new EditorState();
        var k = st.Place("aks", 300, 300, null);
        var mg = st.Place("managementGroup", 300, 300, null);
        var sub = st.Place("subscription", 300, 300, mg.Id);
        Assert.Equal([mg.Id, sub.Id, k.Id], Painted(st));
    }

    [Fact]
    public void Traer_al_frente_gana_a_los_contenedores_anidados()
    {
        var st = new EditorState();
        var k = st.Place("aks", 0, 0, null);
        var mg = st.Place("managementGroup", 900, 900, null);
        var sub = st.Place("subscription", 900, 900, mg.Id);
        Assert.Equal([k.Id, mg.Id, sub.Id], Painted(st));
        st.Stack(k.Id, true);
        Assert.Equal([mg.Id, sub.Id, k.Id], Painted(st));
        st.Stack(k.Id, false);
        Assert.Equal([k.Id, mg.Id, sub.Id], Painted(st));
        st.Undo();
        Assert.Equal([mg.Id, sub.Id, k.Id], Painted(st));
    }

    [Fact]
    public void Pegar_repite_el_contenido_y_sus_conexiones()
    {
        var st = new EditorState();
        var k = st.Place("aks", 300, 300, null).Id;
        st.AddInside(k);
        st.AddInside(k);
        st.Connect("pod-1", "pod-2", LinkKind.Traffic);
        st.SetProp("pod-1", "namespace", "tienda");
        st.Mutate(a => a.Find(k)!.Name = "Clúster");
        st.Copy(k);
        // Sigue disponible aunque se elimine el original.
        st.Select(k);
        st.DeleteSelected();
        st.Paste(900, 500);
        var copy = st.SelectedNode!;
        Assert.Equal(("Clúster (copia)", 900, 500), (copy.Name, copy.X + copy.W / 2, copy.Y + copy.H / 2));
        var pods = st.Arch.Nodes.Where(n => n.Parent == copy.Id).ToList();
        Assert.Equal(2, pods.Count);
        Assert.Equal("tienda", pods[0].Get("namespace"));
        Assert.Contains(st.Arch.Links, l => l.From == pods[0].Id && l.To == pods[1].Id);
        Assert.Equal(st.Arch.Nodes.Count, st.Arch.Nodes.Select(n => n.Id).Distinct().Count());
    }

    [Fact]
    public void Pegar_una_flecha_cuyo_destino_ya_no_existe()
    {
        var st = new EditorState();
        var vm = st.Place("vm", 300, 300, null).Id;
        var arrow = st.PlaceAnnotation(AnnotationKind.Arrow, 100, 100, null);
        st.EditAnnotation(arrow.Id, n => n.End = new(.5, .5, vm));
        st.Copy(arrow.Id);
        st.Select(vm);
        st.DeleteSelected();
        st.Paste(500, 500);
        Assert.NotEqual(arrow.Id, st.SelectedAnnotation!.Id);
        Assert.Null(st.SelectedAnnotation.End!.Target);
    }
}
