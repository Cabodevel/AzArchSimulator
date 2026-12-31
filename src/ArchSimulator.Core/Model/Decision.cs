namespace ArchSimulator.Core.Model;

public enum DecisionStatus
{
    Proposed,
    Accepted,
    Rejected,
    Superseded,
}

/// <summary>Registro de una decisión de arquitectura (ADR): qué se eligió y por qué.</summary>
public sealed class Decision
{
    public const int MaxCount = 200,
        MaxTitle = 200,
        MaxText = 5000;
    public const string Untitled = "Decisión sin título";
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Title { get; set; } = Untitled;
    public DecisionStatus Status { get; set; }
    public DateOnly? Date { get; set; }
    public string? Context { get; set; }
    public string? Alternatives { get; set; }

    /// <summary>Lo decidido.</summary>
    public string? Choice { get; set; }
    public string? Consequences { get; set; }

    /// <summary>Nodos y conexiones a los que afecta. Vacío: ninguno en concreto.</summary>
    public List<string> Elements { get; set; } = [];

    internal Decision Copy()
    {
        var d = (Decision)MemberwiseClone();
        d.Elements = [.. Elements];
        return d;
    }

    /// <summary>Corrige lo que venga mal de un archivo o de un formulario.</summary>
    public void Clean(Func<string, bool> exists)
    {
        static string? Text(string? v, int max) =>
            string.IsNullOrWhiteSpace(v) ? null
            : v.Trim() is var t && t.Length > max ? t[..max]
            : t;
        Title = Text(Title, MaxTitle) ?? Untitled;
        if (!Enum.IsDefined(Status))
            Status = DecisionStatus.Proposed;
        Context = Text(Context, MaxText);
        Alternatives = Text(Alternatives, MaxText);
        Choice = Text(Choice, MaxText);
        Consequences = Text(Consequences, MaxText);
        Elements = [.. (Elements ?? []).Where(e => e is not null && exists(e)).Distinct()];
    }
}
