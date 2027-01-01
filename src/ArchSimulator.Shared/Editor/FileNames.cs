using System.Text;

namespace ArchSimulator.Shared.Editor;

public static class FileNames
{
    private const int MaxLength = 100;

    /// <summary>Límite de Android, con margen. En otros alfabetos una letra ocupa varios bytes.</summary>
    private const int MaxBytes = 240;

    /// <summary>Un nombre de archivo que admite cualquier sistema. Conserva la extensión aunque haya que acortarlo.</summary>
    public static string Safe(string name)
    {
        var clean = string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-'));
        var extension = Path.GetExtension(clean);
        var stem = Path.GetFileNameWithoutExtension(clean);
        if (stem.Length == 0)
            stem = "arquitectura";
        while (stem.Length > 1 && (stem.Length + extension.Length > MaxLength || Encoding.UTF8.GetByteCount(stem + extension) > MaxBytes))
            stem = stem[..^1];
        return stem + extension;
    }
}
