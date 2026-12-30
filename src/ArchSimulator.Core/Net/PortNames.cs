namespace ArchSimulator.Core.Net;

/// <summary>Puertos por el nombre de lo que se usa en ellos.</summary>
public static class PortNames
{
    public const string Any = "Cualquier puerto";

    private static readonly (string Name, string Protocol, string Ports)[] Known =
    [
        ("HTTPS", "Tcp", "443"),
        ("HTTP", "Tcp", "80"),
        ("HTTP y HTTPS", "Tcp", "80,443"),
        ("SQL Server", "Tcp", "1433"),
        ("PostgreSQL", "Tcp", "5432"),
        ("MySQL", "Tcp", "3306"),
        ("Azure Managed Redis", "Tcp", "10000"),
        ("SMB", "Tcp", "445"),
        ("NFS", "Tcp", "2049"),
        ("AMQP", "Tcp", "5671"),
        ("Kafka", "Tcp", "9093"),
        ("MQTT", "Tcp", "8883"),
        ("DNS", "*", "53"),
        ("SSH", "Tcp", "22"),
        ("RDP", "Tcp", "3389"),
    ];

    private static string Label((string Name, string Protocol, string Ports) k) => $"{k.Name} ({k.Ports.Replace(",", ", ", StringComparison.Ordinal)})";

    public static string[] Labels => [.. Known.Select(Label), Any];

    public static string Show(string ports) =>
        ports == "*" ? Any
        : Known.FirstOrDefault(k => k.Ports == ports) is { Name: not null } k ? Label(k)
        : ports.Replace(",", ", ", StringComparison.Ordinal);

    /// <summary>Un nombre de la lista o unos puertos escritos. El protocolo solo lo dice el nombre.</summary>
    public static (string? Protocol, string Ports)? Read(string? text)
    {
        var t = text?.Trim() ?? "";
        if (t == "*" || t.Equals(Any, StringComparison.CurrentCultureIgnoreCase))
            return (null, "*");
        foreach (var k in Known)
            if (t.Equals(Label(k), StringComparison.CurrentCultureIgnoreCase) || t.Equals(k.Name, StringComparison.CurrentCultureIgnoreCase))
                return (k.Protocol, k.Ports);
        t = string.Concat(t.Where(c => !char.IsWhiteSpace(c)));
        return RuleText.ValidPorts(t) && Ranges(t).All(r => r.From <= r.To) ? (null, t) : null;
    }

    /// <summary>¿Incluyen los primeros puertos todos los segundos?</summary>
    public static bool Covers(string all, string some)
    {
        if (all == "*")
            return true;
        if (some == "*")
            return false;
        var wide = Ranges(all).ToList();
        return Ranges(some).All(r => wide.Any(w => w.From <= r.From && w.To >= r.To));
    }

    private static IEnumerable<(int From, int To)> Ranges(string ports) =>
        ports.Split(',').Select(p => p.Split('-')).Select(p => (int.Parse(p[0], Inv), int.Parse(p[^1], Inv)));

    private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
}
