using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public class TouchTests
{
    [Fact]
    public void Separar_los_dedos_amplia_por_su_centro()
    {
        var t = new TouchPoints();
        t.Down(1, 0, 0);
        Assert.Null(t.Move(1, 0, 0));
        t.Down(2, 100, 0);
        Assert.Equal(new Pinch(2, 100, 0, 50, 0), t.Move(2, 200, 0));
    }

    [Fact]
    public void Dos_dedos_en_el_mismo_punto_no_dan_un_zoom_infinito()
    {
        var t = new TouchPoints();
        t.Down(1, 5, 5);
        t.Down(2, 5, 5);
        Assert.True(double.IsFinite(t.Move(2, 50, 5)!.Value.Factor));
    }

    [Fact]
    public void Al_levantar_un_dedo_deja_de_ampliar()
    {
        var t = new TouchPoints();
        t.Down(1, 0, 0);
        t.Down(2, 100, 0);
        t.Up(1);
        Assert.Equal(1, t.Count);
        Assert.Null(t.Move(2, 200, 0));
    }

    [Theory]
    [InlineData("touch", 2.2)]
    [InlineData("mouse", 1)]
    [InlineData("pen", 1)]
    public void Solo_el_dedo_necesita_mas_sitio(string pointer, double reach) => Assert.Equal(reach, Geometry.Reach(pointer));

    [Theory]
    [InlineData("touch")]
    [InlineData("mouse")]
    public void El_centro_de_un_icono_pequeno_se_puede_mover(string pointer)
    {
        var n = new Node
        {
            Service = "sqlDatabase",
            X = 0,
            Y = 0,
            W = 60,
            H = 60,
        };
        Assert.Equal(Edge.None, Geometry.EdgeAt(n, 30, 30, Geometry.Reach(pointer)));
        Assert.False(Geometry.OnPort(n, 30, Geometry.Port(n)!.Value.Y, Geometry.Reach(pointer)));
    }

    [Fact]
    public void Al_dedo_le_basta_con_acercarse_al_punto_de_conexion()
    {
        var n = new Node
        {
            Service = "sqlDatabase",
            X = 0,
            Y = 0,
            W = 60,
            H = 60,
        };
        var y = Geometry.Port(n)!.Value.Y;
        Assert.True(Geometry.OnPort(n, 85, y, Geometry.Reach("touch")));
        Assert.False(Geometry.OnPort(n, 85, y, Geometry.Reach("mouse")));
        Assert.True(Geometry.OnPort(n, 72, y, Geometry.Reach("mouse")));
    }

    [Fact]
    public void Revertir_devuelve_el_elemento_y_no_deja_rastro()
    {
        var st = new EditorState();
        st.Open(Templates.All[0].Create());
        var id = st.Arch.Nodes[0].Id;
        var x = st.Arch.Nodes[0].X;
        st.Snapshot();
        st.Arch.Nodes[0].X += 300;
        st.Revert();
        Assert.Equal(x, st.Arch.Find(id)!.X);
        Assert.False(st.CanUndo);
        Assert.False(st.CanRedo);
    }

    [Fact]
    public void Revertir_recupera_lo_que_se_podia_rehacer_y_deshacer()
    {
        var st = new EditorState();
        st.Open(Templates.All[0].Create());
        for (var i = 1; i <= 101; i++)
            st.Mutate(a => a.Name = $"v{i}");
        st.Undo();
        // Con el historial lleno, el gesto tira el paso más antiguo.
        st.Redo();
        st.Snapshot();
        st.Revert();
        for (var i = 0; i < 100; i++)
            st.Undo();
        Assert.Equal("v1", st.Arch.Name);
        st.Snapshot();
        st.Revert();
        Assert.True(st.CanRedo);
        st.Redo();
        Assert.Equal("v2", st.Arch.Name);
    }
}
