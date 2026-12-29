namespace ArchSimulator.Core.Iac;

/// <summary>
/// Código de una expresión y lo que usa. Solo lo crean los emisores: el texto del usuario viaja siempre como <see cref="string"/> y se escapa al escribir.
/// Las referencias a recursos van como \u0001símbolo\u0002 hasta que se escribe el archivo.
/// </summary>
internal sealed record Expr(string Code, string[] Refs, string[] Params)
{
    /// <summary>Forma sin llaves dentro de una cadena ya entrecomillada.</summary>
    public string? Inner { get; init; }
}

/// <summary>Objeto con orden estable. Los valores nulos no se escriben: lo no declarado se omite.</summary>
internal sealed class Obj : List<(object Key, object? Value)>
{
    public Obj Add(string key, object? value)
    {
        Add(((object)key, value));
        return this;
    }

    public bool IsEmpty => this.All(x => x.Value is null);
}

/// <summary>Bloque anidado de Terraform, que se escribe sin «=» y se puede repetir.</summary>
internal sealed record Blocks(IReadOnlyList<Obj> Items);

internal sealed record Resource(string Symbol, string Type, object? Name, Obj Body)
{
    /// <summary>Resource group que lo contiene. Nulo: pertenece a la suscripción.</summary>
    public Group? Group { get; init; }
    public required Sub Sub { get; init; }
    public string Family { get; init; } = "main";
    public string? Parent { get; init; }

    /// <summary>Recurso al que se aplica (roles, diagnósticos).</summary>
    public string? Scope { get; init; }

    /// <summary>Une recursos que pueden estar en grupos distintos: se crea al final.</summary>
    public bool Relation { get; init; }
    public string[] DependsOn { get; init; } = [];
}

internal sealed record Sub(string Symbol, string Label, bool Primary)
{
    public string IdParam => $"{Symbol}_id";
}

internal sealed record Group(string Symbol, string Name, Sub Sub, object Location, Model.Node? Node)
{
    public object? Tags { get; init; }
}

internal static class V
{
    public static Obj O(params (string Key, object? Value)[] items)
    {
        var o = new Obj();
        foreach (var (k, v) in items)
            o.Add(k, v);
        return o;
    }

    /// <summary>Objeto que se omite entero si no tiene ningún valor.</summary>
    public static Obj? Opt(params (string Key, object? Value)[] items) => O(items) is { IsEmpty: false } o ? o : null;

    public static Blocks B(params (string Key, object? Value)[] items) => new([O(items)]);

    public static Blocks? OptB(params (string Key, object? Value)[] items) => Opt(items) is { } o ? new([o]) : null;

    public static Blocks? Many(IEnumerable<Obj> items) => items.ToList() is { Count: > 0 } l ? new(l) : null;

    public static object[] A(params object[] items) => items;

    public static object[]? OptA(IEnumerable<object> items) => items.ToArray() is { Length: > 0 } a ? a : null;

    public static IEnumerable<Expr> Walk(object? v) =>
        v switch
        {
            Expr e => [e],
            Obj o => o.SelectMany(x => Walk(x.Key).Concat(Walk(x.Value))),
            Blocks b => b.Items.SelectMany(Walk),
            string => [],
            System.Collections.IEnumerable l => l.Cast<object?>().SelectMany(Walk),
            _ => [],
        };
}
