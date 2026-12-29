using System.Text.Json;
using System.Text.RegularExpressions;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Ai.Local;

public static partial class ProjectIds
{
    public static string Check(string id) => Valid().IsMatch(id) ? id : throw new UserFacingException("El identificador de la arquitectura no es válido.");

    [GeneratedRegex(@"\A[A-Za-z0-9-]{1,64}\z")]
    private static partial Regex Valid();
}

/// <summary>Carpeta compartida por la app de Windows y la web local: ambas ven los mismos proyectos.</summary>
public sealed class FileProjectStore(string root) : IProjectStore, IAiSettingsStore
{
    public static string DefaultRoot => Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArchSimulator");

    /// <summary>Proveedores de Terraform ya descargados.</summary>
    public static string TerraformCache => Path.Join(DefaultRoot, "terraform");
    private readonly string _projects = Directory.CreateDirectory(Path.Join(root, "projects")).FullName;
    private string RulesFile => Path.Join(root, "reglas.yaml");
    private string SettingsFile => Path.Join(root, "ia.json");

    private string FileOf(string id) => Path.Join(_projects, ProjectIds.Check(id) + ".json");

    public async Task<IReadOnlyList<ProjectInfo>> ListAsync(CancellationToken ct = default)
    {
        var list = new List<ProjectInfo>();
        foreach (var f in new DirectoryInfo(_projects).EnumerateFiles("*.json"))
        {
            try
            {
                var a = ArchJson.Deserialize(await File.ReadAllTextAsync(f.FullName, ct));
                list.Add(new(Path.GetFileNameWithoutExtension(f.Name), a.Name, f.LastWriteTimeUtc));
            }
            catch (Exception e) when (e is JsonException or IOException)
            { /* un archivo dañado no impide abrir los demás */
            }
        }
        return [.. list.OrderByDescending(p => p.Modified)];
    }

    public async Task<Architecture?> LoadAsync(string id, CancellationToken ct = default) =>
        File.Exists(FileOf(id)) ? ArchJson.Deserialize(await File.ReadAllTextAsync(FileOf(id), ct)) : null;

    public Task SaveAsync(Architecture arch, CancellationToken ct = default) => Write(FileOf(arch.Id), ArchJson.Serialize(arch), ct);

    public Task DeleteAsync(string id, CancellationToken ct = default)
    {
        File.Delete(FileOf(id));
        return Task.CompletedTask;
    }

    public async Task<string> LoadRulesAsync(CancellationToken ct = default) => File.Exists(RulesFile) ? await File.ReadAllTextAsync(RulesFile, ct) : "";

    public Task SaveRulesAsync(string yaml, CancellationToken ct = default) => Write(RulesFile, yaml, ct);

    Task<AiSettings> IAiSettingsStore.LoadAsync(CancellationToken ct) => LoadSettings(ct);

    private async Task<AiSettings> LoadSettings(CancellationToken ct)
    {
        try
        {
            return File.Exists(SettingsFile) ? JsonSerializer.Deserialize<AiSettings>(await File.ReadAllTextAsync(SettingsFile, ct)) ?? new() : new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    Task IAiSettingsStore.SaveAsync(AiSettings s, CancellationToken ct) => Write(SettingsFile, JsonSerializer.Serialize(s), ct);

    /// <summary>Escribe aparte y sustituye: un corte a mitad no deja el proyecto dañado.</summary>
    private static async Task Write(string path, string text, CancellationToken ct)
    {
        var tmp = $"{path}.{Guid.NewGuid():n}.tmp";
        try
        {
            await File.WriteAllTextAsync(tmp, text, ct);
            File.Move(tmp, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UserFacingException("No se ha podido guardar en el disco.", e);
        }
        finally
        {
            File.Delete(tmp);
        }
    }
}
