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
}
