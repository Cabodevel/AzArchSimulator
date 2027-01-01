using ArchSimulator.Core.Abstractions;

namespace ArchSimulator;

/// <summary>Abre el menú «Compartir» de Android con un archivo.</summary>
public static class FileSharer
{
    private static readonly TimeSpan Keep = TimeSpan.FromDays(1);

    public static async Task ShareAsync(string name, string type, byte[] data)
    {
        string path;
        try
        {
            var root = Directory.CreateDirectory(Path.Combine(FileSystem.CacheDirectory, "compartir"));
            // La aplicación que recibió el anterior puede seguir leyéndolo: solo se borran los antiguos.
            foreach (var old in root.EnumerateDirectories().Where(d => d.CreationTimeUtc < DateTime.UtcNow - Keep))
                old.Delete(true);
            path = Path.Combine(root.CreateSubdirectory(Guid.NewGuid().ToString("n")).FullName, name);
            await File.WriteAllBytesAsync(path, data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UserFacingException("No se ha podido preparar el archivo. Comprueba el espacio libre.", e);
        }
        await Share.Default.RequestAsync(new ShareFileRequest(name, new ShareFile(path, type)));
    }
}
