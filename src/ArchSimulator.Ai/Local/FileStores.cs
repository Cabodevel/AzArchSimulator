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

    /// <summary>Precios públicos de Azure consultados hace poco.</summary>
    public static string PriceCache(string root) => Path.Join(root, "precios");

    /// <summary>Roles, planes e iconos actualizados desde Azure.</summary>
    public static string CatalogFolder(string root) => Path.Join(root, "catalogo");

    private readonly string _projects = Directory.CreateDirectory(Path.Join(root, "projects")).FullName;
    private readonly string _drafts = Directory.CreateDirectory(Path.Join(root, "drafts")).FullName;
    private string RulesFile => Path.Join(root, "reglas.yaml");
    private string SettingsFile => Path.Join(root, "ia.json");

    private static string FileOf(string folder, string id) => Path.Join(folder, ProjectIds.Check(id) + ".json");

    public Task<IReadOnlyList<ProjectInfo>> ListAsync(CancellationToken ct = default) => List(_projects, ct);

    public Task<Architecture?> LoadAsync(string id, CancellationToken ct = default) => Load(FileOf(_projects, id), ct);

    public Task SaveAsync(Architecture arch, CancellationToken ct = default) => Write(FileOf(_projects, arch.Id), ArchJson.Serialize(arch), ct);

    public Task DeleteAsync(string id, CancellationToken ct = default) => Delete(FileOf(_projects, id));

    public Task<IReadOnlyList<ProjectInfo>> ListDraftsAsync(CancellationToken ct = default) => List(_drafts, ct);

    public async Task<Architecture?> LoadDraftAsync(string id, CancellationToken ct = default) => await Load(FileOf(_drafts, id), ct);

    public Task SaveDraftAsync(Architecture arch, CancellationToken ct = default) => Write(FileOf(_drafts, arch.Id), ArchJson.Serialize(arch), ct);

    public Task DeleteDraftAsync(string id, CancellationToken ct = default) => Delete(FileOf(_drafts, id));

    private static async Task<IReadOnlyList<ProjectInfo>> List(string folder, CancellationToken ct)
    {
        var list = new List<ProjectInfo>();
        foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*.json"))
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

    private static async Task<Architecture?> Load(string file, CancellationToken ct) =>
        File.Exists(file) ? ArchJson.Deserialize(await File.ReadAllTextAsync(file, ct)) : null;

    private static Task Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UserFacingException("No se ha podido borrar el archivo.", e);
        }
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
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }
}
