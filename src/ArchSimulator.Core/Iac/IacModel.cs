using System.IO.Compression;
using System.Text;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Rules;

namespace ArchSimulator.Core.Iac;

public enum IacFormat
{
    Bicep,
    Terraform,
}

/// <summary>Cómo se genera el código.</summary>
/// <param name="SingleGroup">Junta todo en un resource group que ya existe, para probar sin crear grupos ni tocar la suscripción.</param>
public sealed record IacOptions(IacFormat Format, bool SingleGroup = false)
{
    /// <summary>Roles actualizados desde Azure: nombre e identificador.</summary>
    public IReadOnlyDictionary<string, string>? Roles { get; init; }
}

public sealed record IacFile(string Path, string Content);

/// <summary>Dato que Azure necesita y el diagrama no tiene. Sin valor predeterminado, hay que darlo al desplegar.</summary>
public sealed record IacParam(string Name, string Description)
{
    public bool Secure { get; init; }
    public bool Number { get; init; }
    public string? Default { get; init; }
    public string[] Allowed { get; init; } = [];

    /// <summary>Elemento del diagrama que lo necesita.</summary>
    public string? ElementId { get; init; }
    public bool Required => Default is null;
}

public enum IacNoteKind
{
    /// <summary>El elemento no aparece en el código.</summary>
    NotGenerated,

    /// <summary>El elemento sí aparece, pero algo que se ha declarado no.</summary>
    Partial,

    /// <summary>Nombre o ubicación distintos de los del diagrama.</summary>
    Changed,

    /// <summary>Dato opcional sin declarar: decide Azure.</summary>
    Undeclared,
}

public sealed record IacNote(IacNoteKind Kind, string? ElementId, string Element, string Text);

public sealed record IacResult(IReadOnlyList<IacFile> Files, IReadOnlyList<IacParam> Params, IReadOnlyList<IacNote> Notes, int Resources)
{
    public IEnumerable<IacNote> Of(IacNoteKind kind) => Notes.Where(n => n.Kind == kind);

    /// <summary>Sin la hora actual: el mismo diagrama da siempre el mismo archivo.</summary>
    public byte[] Zip()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var f in Files)
            {
                var entry = zip.CreateEntry(f.Path);
                entry.LastWriteTime = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var s = entry.Open();
                s.Write(Encoding.UTF8.GetBytes(f.Content));
            }
        return ms.ToArray();
    }
}

public static class IacExporter
{
    /// <summary>Genera el proyecto a partir del diagrama, sin modificarlo.</summary>
    /// <param name="report">Validación actual del diseño, para recordar en el informe lo que falla.</param>
    public static IacResult Export(Architecture arch, IacOptions options, Report? report = null)
    {
        var c = new IacContext(arch, options);
        Emitters.Run(c);
        var files = options.Format == IacFormat.Bicep ? BicepWriter.Write(c) : TerraformWriter.Write(c);
        var ps = c.UsedParams();
        if (!options.SingleGroup)
            files.Add(new("PENDIENTE.md", PendingReport.Write(arch, options.Format, ps, c.Notes, report)));
        return new(files, ps, c.Notes, c.Resources.Count + c.GroupCount);
    }
}
