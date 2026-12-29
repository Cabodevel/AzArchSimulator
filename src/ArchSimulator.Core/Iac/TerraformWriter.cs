using System.Globalization;
using System.Text;

namespace ArchSimulator.Core.Iac;

/// <summary>Un único módulo raíz con un archivo por familia de servicios.</summary>
internal static class TerraformWriter
{
    private const string Header = "# Generado por ArchSimulator. Revisa PENDIENTE.md antes de desplegar.\n\n";

    public static List<IacFile> Write(IacContext c)
    {
        var parts = new SortedDictionary<string, StringBuilder>(StringComparer.Ordinal);
        StringBuilder Of(string family) => parts.TryGetValue(family, out var b) ? b : parts[family] = new(Header);
        var main = Of("main");
        if (c.Options.SingleGroup)
            main.Append("data \"azurerm_resource_group\" \"destino\" {\n  name = var.resource_group_name\n}\n\n");
        else
            foreach (var g in c.Groups)
                Block(main, c, "azurerm_resource_group", g.Symbol, V.O(("name", g.Name), ("location", g.Location), ("tags", g.Tags)), g.Sub, []);
        foreach (var r in c.Resources)
            Block(Of(r.Family), c, r.Type, r.Symbol, r.Body, r.Sub, r.DependsOn);
        if (c.Resources.Any(r => V.Walk(r.Body).Any(e => e.Code.Contains("data.azurerm_client_config.", StringComparison.Ordinal))))
            main.Append("data \"azurerm_client_config\" \"actual\" {}\n\n");

        var files = parts.Select(p => new IacFile($"{p.Key}.tf", p.Value.ToString().TrimEnd('\n') + "\n")).ToList();
        files.Insert(0, new("providers.tf", Providers(c)));
        files.Insert(1, new("variables.tf", Variables(c)));
        if (!c.Options.SingleGroup)
            files.Insert(2, new("terraform.tfvars.example", Example(c)));
        return files;
    }

    private static string Providers(IacContext c)
    {
        var b = new StringBuilder(
            Header
                + """
                terraform {
                  required_version = ">= 1.9"

                  required_providers {
                    azurerm = {
                      source  = "hashicorp/azurerm"
                      version = "~> 5.16"
                    }
                  }
                }

                """.ReplaceLineEndings("\n")
        );
        foreach (var s in c.Subs)
        {
            b.Append("\nprovider \"azurerm\" {\n");
            if (!s.Primary)
                b.Append(CultureInfo.InvariantCulture, $"  alias               = \"{s.Symbol}\"\n");
            b.Append(CultureInfo.InvariantCulture, $"  subscription_id     = var.{c.SubscriptionParam(s)}\n");
            // Las cuentas de almacenamiento pueden tener las claves deshabilitadas.
            b.Append("  storage_use_azuread = true\n");
            if (c.Options.SingleGroup)
                b.Append("\n  # Sin esto, «plan» registraría proveedores en la suscripción.\n  resource_provider_registrations = \"none\"\n");
            b.Append("\n  features {}\n}\n");
        }
        return b.ToString();
    }

    private static string Variables(IacContext c)
    {
        var b = new StringBuilder(Header);
        foreach (var p in c.UsedParams())
        {
            b.Append(
                CultureInfo.InvariantCulture,
                $"variable \"{p.Name}\" {{\n  description = {c.Quote(p.Description)}\n  type        = {(p.Number ? "number" : "string")}\n"
            );
            if (p.Secure)
                b.Append("  sensitive   = true\n");
            if (p.Default is { } d)
                b.Append(CultureInfo.InvariantCulture, $"  default     = {(p.Number ? d : c.Quote(d))}\n");
            if (p.Name == "sufijo")
                b.Append(
                    "\n  validation {\n    condition     = can(regex(\"^[a-z0-9]{0,4}$\", var.sufijo))\n    error_message = \"Hasta 4 letras minúsculas o números.\"\n  }\n"
                );
            if (p.Allowed.Length > 0)
                b.Append(
                    CultureInfo.InvariantCulture,
                    $"\n  validation {{\n    condition     = contains([{string.Join(", ", p.Allowed.Select(c.Quote))}], var.{p.Name})\n    error_message = {c.Quote($"Valores: {string.Join(", ", p.Allowed)}.")}\n  }}\n"
                );
            b.Append("}\n\n");
        }
        return b.ToString().TrimEnd('\n') + "\n";
    }

    private static string Example(IacContext c)
    {
        var b = new StringBuilder("# Copia este archivo como terraform.tfvars, quita la almohadilla de cada línea y escribe el valor.\n");
        foreach (var p in c.UsedParams())
        {
            b.Append(CultureInfo.InvariantCulture, $"\n# {BicepWriter.OneLine(p.Description)}\n");
            if (p.Allowed.Length > 0)
                b.Append(CultureInfo.InvariantCulture, $"# Valores: {string.Join(", ", p.Allowed)}\n");
            if (p.Secure)
                b.Append(CultureInfo.InvariantCulture, $"# Secreto: no lo escribas aquí. Usa la variable de entorno TF_VAR_{p.Name}.\n");
            else if (p.Default is { } d)
                b.Append(CultureInfo.InvariantCulture, $"{p.Name} = {(p.Number ? d : c.Quote(d))}\n");
            else
                b.Append(CultureInfo.InvariantCulture, $"# {p.Name} = {(p.Number ? "0" : "\"\"")}\n");
        }
        return b.ToString();
    }

    private static void Block(StringBuilder b, IacContext c, string type, string symbol, Obj body, Sub sub, string[] after)
    {
        b.Append(CultureInfo.InvariantCulture, $"resource \"{type}\" \"{symbol}\" {{\n");
        if (!sub.Primary)
            b.Append(CultureInfo.InvariantCulture, $"  provider = azurerm.{sub.Symbol}\n\n");
        Body(b, c, body, 1);
        if (after.Length > 0)
            b.Append(CultureInfo.InvariantCulture, $"\n  depends_on = [{string.Join(", ", after.Select(a => $"{c.Find(a).Type}.{a}"))}]\n");
        b.Append("}\n\n");
    }

    /// <summary>Atributos primero, alineados como hace «terraform fmt», y bloques después.</summary>
    private static void Body(StringBuilder b, IacContext c, Obj body, int depth)
    {
        var pad = new string(' ', depth * 2);
        var run = new List<(string Key, string Value)>();
        void Flush()
        {
            var width = run.Count == 0 ? 0 : run.Max(x => x.Key.Length);
            foreach (var (k, v) in run)
                b.Append(CultureInfo.InvariantCulture, $"{pad}{k.PadRight(width)} = {v}\n");
            run.Clear();
        }
        foreach (var (k, v) in body.Where(x => x.Value is not (null or Blocks)))
        {
            var text = Text(c, v, depth);
            if (text.Contains('\n'))
            {
                Flush();
                b.Append(CultureInfo.InvariantCulture, $"{pad}{k} = {text}\n");
            }
            else
                run.Add(((string)k, text));
        }
        Flush();
        foreach (var (k, v) in body)
            if (v is Blocks blocks)
                foreach (var o in blocks.Items)
                {
                    b.Append(CultureInfo.InvariantCulture, $"\n{pad}{k} {{");
                    if (o.IsEmpty)
                    {
                        b.Append("}\n");
                        continue;
                    }
                    b.Append('\n');
                    Body(b, c, o, depth + 1);
                    b.Append(CultureInfo.InvariantCulture, $"{pad}}}\n");
                }
    }

    private static string Text(IacContext c, object? v, int depth)
    {
        var pad = new string(' ', depth * 2 + 2);
        var end = new string(' ', depth * 2);
        switch (v)
        {
            case Expr e:
                return Resolve(c, e);
            case string s:
                return c.Quote(s);
            case bool b:
                return b ? "true" : "false";
            case int i:
                return i.ToString(CultureInfo.InvariantCulture);
            case long l:
                return l.ToString(CultureInfo.InvariantCulture);
            case Obj o:
                if (o.IsEmpty)
                    return "{}";
                var items = o.Where(x => x.Value is not null).Select(x => (Key: Key(c, x.Key), Value: Text(c, x.Value, depth + 1))).ToList();
                var width = items.All(x => !x.Value.Contains('\n')) ? items.Max(x => x.Key.Length) : 0;
                return $"{{\n{string.Concat(items.Select(x => $"{pad}{x.Key.PadRight(width)} = {x.Value}\n"))}{end}}}";
            case System.Collections.IEnumerable l:
                var list = l.Cast<object?>().Select(x => Text(c, x, depth + 1)).ToList();
                return list.All(x => !x.Contains('\n') && x.Length < 60) && list.Sum(x => x.Length) < 120
                    ? $"[{string.Join(", ", list)}]"
                    : $"[\n{string.Concat(list.Select(x => $"{pad}{x},\n"))}{end}]";
            default:
                throw new InvalidOperationException($"Valor sin forma en Terraform: {v?.GetType().Name}");
        }
    }

    private static string Key(IacContext c, object key) =>
        key is string s
            ? (s.Length > 0 && !char.IsAsciiDigit(s[0]) && s.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_') ? s : c.Quote(s))
            : $"({Resolve(c, (Expr)key)})";

    private static string Resolve(IacContext c, Expr e)
    {
        var code = e.Code;
        foreach (var r in e.Refs.Distinct())
            code = code.Replace($"\u0001{r}\u0002", $"{c.Find(r).Type}.{r}", StringComparison.Ordinal);
        return code;
    }
}
