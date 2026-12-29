using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace ArchSimulator.Shared.Canvas;

/// <summary>Elemento SVG text: Razor reserva esa etiqueta dentro de bloques de código.</summary>
public sealed class SvgText : ComponentBase
{
    [Parameter]
    public string Class { get; set; } = "";

    [Parameter]
    public double X { get; set; }

    [Parameter]
    public double Y { get; set; }

    [Parameter]
    public string Anchor { get; set; } = "start";

    [Parameter]
    public string Value { get; set; } = "";

    /// <summary>Varias líneas en lugar de Value.</summary>
    [Parameter]
    public string[]? Lines { get; set; }

    [Parameter]
    public double LineHeight { get; set; }

    [Parameter]
    public string? Style { get; set; }

    public static string? Css(ArchSimulator.Core.Model.TextStyle? t) =>
        t is null
            ? null
            : $"font-size:{t.Size.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}px;font-weight:{(t.Bold ? 600 : 400)}{(t.Italic ? ";font-style:italic" : "")}{(t.Underline ? ";text-decoration:underline" : "")}{(t.Color is { } c ? $";fill:{c}" : "")}";

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenElement(0, "text");
        builder.AddAttribute(1, "class", Class);
        builder.AddAttribute(2, "x", X.ToString("0.#", CultureInfo.InvariantCulture));
        builder.AddAttribute(3, "y", Y.ToString("0.#", CultureInfo.InvariantCulture));
        builder.AddAttribute(4, "text-anchor", Anchor);
        builder.AddAttribute(5, "style", Style);
        if (Lines is null)
            builder.AddContent(6, Value);
        else
            for (var i = 0; i < Lines.Length; i++)
            {
                builder.OpenElement(7, "tspan");
                builder.AddAttribute(8, "x", X.ToString("0.#", CultureInfo.InvariantCulture));
                builder.AddAttribute(9, "y", (Y + i * LineHeight).ToString("0.#", CultureInfo.InvariantCulture));
                builder.AddContent(10, Lines[i]);
                builder.CloseElement();
            }
        builder.CloseElement();
    }
}
