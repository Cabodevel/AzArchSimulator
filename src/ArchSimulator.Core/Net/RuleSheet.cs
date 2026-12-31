using System.Globalization;

namespace ArchSimulator.Core.Net;

public enum RuleKind
{
    Nsg,
    Firewall,
    Routes,
}

/// <summary>Una regla de NSG o de firewall, tal como se edita.</summary>
/// <param name="Priority">Solo en un NSG. Cero: la que toque.</param>
public sealed record RuleFields(bool Allow, string Protocol, string Source, string Destination, string Ports, bool Inbound = true, int Priority = 0)
{
    /// <summary>Deniega todo lo que no haya permitido otra regla.</summary>
    public bool Closes => !Allow && Protocol == "*" && Source == "*" && Destination == "*" && Ports == "*";

    public bool IsApplication => Protocol.ToLowerInvariant() is "http" or "https" or "mssql";
}

/// <summary>Una línea con contenido. Sin regla ni ruta, no se entiende.</summary>
/// <param name="Line">Posición en el texto, contando comentarios y líneas vacías.</param>
public sealed record RuleRow(int Line, string Text, RuleFields? Rule, UdrRoute? Route);

/// <summary>Cambios sobre el texto de unas reglas. Solo toca las líneas que hacen falta: comentarios y errores se quedan donde están.</summary>
public static class RuleSheet
{
    private const int First = 100,
        Last = 4096;

    private static List<string> Split(string? text) => string.IsNullOrWhiteSpace(text) ? [] : [.. text.ReplaceLineEndings("\n").Split('\n')];

    private static string Join(IEnumerable<string> lines) => string.Join('\n', lines);

    public static string Format(RuleKind kind, RuleFields r)
    {
        var action = r.Allow ? "Allow" : "Deny";
        var what = $"{r.Protocol} {r.Source} {r.Destination} {r.Ports}";
        return kind == RuleKind.Nsg
            ? string.Create(CultureInfo.InvariantCulture, $"{r.Priority} {action} {(r.Inbound ? "Inbound" : "Outbound")} {what}")
            : $"{action} {what}";
    }

    /// <summary>Las reglas en el orden en que actúan. En un NSG, por prioridad; en un firewall, primero las de red.</summary>
    public static List<RuleRow> Read(RuleKind kind, string? text)
    {
        // El lector de siempre decide qué vale: así el editor y el simulador no pueden discrepar.
        var valid = new Dictionary<string, Queue<(RuleFields?, UdrRoute?)>>();
        void Keep(string line, RuleFields? rule, UdrRoute? route)
        {
            if (!valid.TryGetValue(line, out var q))
                valid[line] = q = new();
            q.Enqueue((rule, route));
        }
        if (kind == RuleKind.Nsg)
            foreach (var r in RuleText.Nsg(text).Rules)
                Keep(r.Text, new(r.Allow, r.Protocol, r.Source, r.Destination, r.Ports, r.Inbound, r.Priority), null);
        else if (kind == RuleKind.Firewall)
            foreach (var r in RuleText.Firewall(text).Rules)
                Keep(r.Text, new(r.Allow, r.Protocol, r.Source, r.Destination, r.Ports), null);
        else
            foreach (var r in RuleText.Routes(text).Rules)
                Keep(r.Text, null, r);
        var rows = new List<RuleRow>();
        foreach (var (line, i) in Split(text).Select((l, i) => (l.Trim(), i)))
        {
            if (line.Length == 0 || line[0] == '#')
                continue;
            var (rule, route) = valid.TryGetValue(line, out var q) && q.TryDequeue(out var hit) ? hit : (null, null);
            rows.Add(new(i, line, rule, route));
        }
        return kind switch
        {
            RuleKind.Nsg => [.. rows.OrderBy(r => r.Rule?.Priority ?? int.MaxValue)],
            RuleKind.Firewall => [.. rows.OrderBy(r => r.Rule?.IsApplication ?? true)],
            _ => rows,
        };
    }

    /// <summary>Reglas que se evalúan juntas: las de una dirección en un NSG, las de un tipo en un firewall.</summary>
    public static List<RuleRow> Peers(RuleKind kind, IEnumerable<RuleRow> rows, RuleFields of) =>
        [.. rows.Where(r => r.Rule is { } x && (kind == RuleKind.Nsg ? x.Inbound == of.Inbound : x.IsApplication == of.IsApplication))];

    /// <summary>Cambia la regla de una línea o, sin línea, añade una antes de la que cierra el resto.</summary>
    public static string Put(RuleKind kind, string? text, RuleFields rule, int? line = null)
    {
        var lines = Split(text);
        var rows = Read(kind, text);
        var old = rows.FirstOrDefault(r => r.Line == line)?.Rule;
        if (kind == RuleKind.Nsg)
        {
            var peers = Peers(kind, rows.Where(r => r.Line != line), rule);
            var keeps =
                rule.Priority is >= First and <= Last && peers.All(p => p.Rule!.Priority != rule.Priority) && (old is null || old.Inbound == rule.Inbound);
            if (!keeps)
                rule = rule with { Priority = Free(lines, peers) };
        }
        if (line is { } at && at < lines.Count)
            lines[at] = Format(kind, rule);
        else
        {
            var closing = kind == RuleKind.Firewall && !rule.Closes ? Peers(kind, rows, rule).FirstOrDefault(p => p.Rule!.Closes) : null;
            lines.Insert(closing?.Line ?? lines.Count, Format(kind, rule));
        }
        return Join(lines);
    }

    public static string PutRoute(string? text, string prefix, string hop, string? ip, int? line = null)
    {
        var lines = Split(text);
        var route = ip is null ? $"{prefix} {hop}" : $"{prefix} {hop} {ip}";
        if (line is { } at && at < lines.Count)
            lines[at] = route;
        else
            lines.Add(route);
        return Join(lines);
    }

    public static string? Remove(string? text, int line)
    {
        var lines = Split(text);
        if (line < lines.Count)
            lines.RemoveAt(line);
        return lines.TrueForAll(string.IsNullOrWhiteSpace) ? null : Join(lines);
    }

    /// <summary>Intercambia una regla con la anterior o la siguiente de su grupo. En un NSG solo cambian sus dos prioridades.</summary>
    public static string? Move(RuleKind kind, string? text, int line, bool up)
    {
        var rows = Read(kind, text);
        if (rows.FirstOrDefault(r => r.Line == line)?.Rule is not { } rule)
            return text;
        var peers = Peers(kind, rows, rule);
        var i = peers.FindIndex(p => p.Line == line);
        var j = up ? i - 1 : i + 1;
        if (j < 0 || j >= peers.Count)
            return text;
        var (a, b) = (peers[i], peers[j]);
        var lines = Split(text);
        if (kind == RuleKind.Nsg)
        {
            lines[a.Line] = Format(kind, a.Rule! with { Priority = b.Rule!.Priority });
            lines[b.Line] = Format(kind, b.Rule with { Priority = a.Rule!.Priority });
        }
        else
            (lines[a.Line], lines[b.Line]) = (lines[b.Line], lines[a.Line]);
        return Join(lines);
    }

    /// <summary>Prioridad detrás de las reglas que hay y delante de la que cierra el resto. Si no cabe, renumera su dirección.</summary>
    private static int Free(List<string> lines, List<RuleRow> peers)
    {
        var closing = peers.FirstOrDefault(p => p.Rule!.Closes);
        var before = peers.TakeWhile(p => p != closing).ToList();
        var last = before.Count == 0 ? 0 : before[^1].Rule!.Priority;
        var limit = closing?.Rule!.Priority ?? Last + 1;
        var round = Math.Max(First, (last / 100 + 1) * 100);
        if (round < limit)
            return round;
        var middle = (Math.Max(last, First - 1) + limit) / 2;
        if (middle > last && middle < limit && middle >= First)
            return middle;
        var step = Math.Clamp((Last - First) / (peers.Count + 2), 1, 100);
        var next = First;
        foreach (var p in before)
        {
            lines[p.Line] = Format(RuleKind.Nsg, p.Rule! with { Priority = next });
            next += step;
        }
        var mine = next;
        foreach (var p in peers.Skip(before.Count))
        {
            next += step;
            lines[p.Line] = Format(RuleKind.Nsg, p.Rule! with { Priority = next });
        }
        return mine;
    }
}
