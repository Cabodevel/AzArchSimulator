using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Rules;

public enum RuleStatus
{
    Pass,
    Fail,
    Unknown,
}

public enum Severity
{
    Low,
    Medium,
    High,
    Critical,
}

public enum Pillar
{
    Seguridad,
    Fiabilidad,
    Operacion,
    Rendimiento,
    Coste,
}

/// <summary>Arreglo inequívoco: fijar una propiedad de un nodo o enlace.</summary>
public sealed record PropFix(string ElementId, string Key, string Value);

/// <summary>Resultado de una regla sobre unos elementos concretos.</summary>
/// <param name="Missing">Propiedad sin declarar, cuando el estado es Unknown.</param>
public sealed record Check(RuleStatus Status, string[] Elements, string Message, PropFix? Fix = null, string? Missing = null);

/// <summary>Una regla sin resultados "no aplica" a la arquitectura.</summary>
public interface IRule
{
    string Id { get; }
    string Title { get; }
    Severity Severity { get; }
    Pillar Pillar { get; }

    /// <summary>Tema de control, que enlaza con los marcos regulatorios.</summary>
    string Theme { get; }
    string Remediation { get; }
    string Url { get; }

    /// <summary>Fecha en que se contrastó con la fuente.</summary>
    DateOnly Reviewed { get; }
    IEnumerable<Check> Evaluate(ArchIndex ix);
}

public sealed record Rule(
    string Id,
    string Title,
    Severity Severity,
    Pillar Pillar,
    string Theme,
    string Remediation,
    string Url,
    Func<ArchIndex, IEnumerable<Check>> Eval
) : IRule
{
    public DateOnly Reviewed { get; init; } = new(2026, 12, 29);

    public IEnumerable<Check> Evaluate(ArchIndex ix) => Eval(ix);
}
