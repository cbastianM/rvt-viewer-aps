using System.IO;
using System.Text.Json;
using RtvViewer.Models;

namespace RtvViewer.Services;

/// <summary>Carpeta de datos de la app: %LOCALAPPDATA%\RtvViewer.</summary>
public static class SecureStore
{
    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RtvViewer");

    static SecureStore() => Directory.CreateDirectory(Folder);
}

/// <summary>Lista de modelos subidos desde este equipo (no contiene secretos).</summary>
public static class ModelStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private static readonly string FilePath = Path.Combine(SecureStore.Folder, "models.json");

    public static List<ModelRecord> Load()
    {
        if (!File.Exists(FilePath)) return [];
        return JsonSerializer.Deserialize<List<ModelRecord>>(File.ReadAllText(FilePath)) ?? [];
    }

    public static void Save(IEnumerable<ModelRecord> models)
        => File.WriteAllText(FilePath, JsonSerializer.Serialize(models, Options));
}
