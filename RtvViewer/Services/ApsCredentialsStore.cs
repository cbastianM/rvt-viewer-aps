using System.IO;
using System.Text.Json;
using RtvViewer.Models;

namespace RtvViewer.Services;

/// <summary>
/// Lee las credenciales APS de aps-credentials.json, junto al ejecutable.
/// El archivo se copia desde la carpeta del proyecto al compilar.
/// Si falta, crea una plantilla para rellenarla.
/// </summary>
public static class ApsCredentialsStore
{
    private const string Template = """
        {
          "clientId": "",
          "clientSecret": ""
        }
        """;

    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    public static string FilePath { get; } = Path.Combine(AppContext.BaseDirectory, "aps-credentials.json");

    /// <summary>Devuelve las credenciales, o null y un mensaje de error si no son utilizables.</summary>
    public static ApsCredentials? Load(out string? error)
    {
        error = null;

        if (!File.Exists(FilePath))
        {
            File.WriteAllText(FilePath, Template);
            error = $"Se creó la plantilla {FilePath}.\nRellena clientId y clientSecret y vuelve a abrir la app.";
            return null;
        }

        try
        {
            var credentials = JsonSerializer.Deserialize<ApsCredentials>(File.ReadAllText(FilePath), ReadOptions);
            if (credentials is null
                || string.IsNullOrWhiteSpace(credentials.ClientId)
                || string.IsNullOrWhiteSpace(credentials.ClientSecret))
            {
                error = $"Faltan clientId o clientSecret en {FilePath}.";
                return null;
            }

            return new ApsCredentials(credentials.ClientId.Trim(), credentials.ClientSecret.Trim());
        }
        catch (JsonException ex)
        {
            error = $"El JSON de {FilePath} no es válido: {ex.Message}";
            return null;
        }
    }
}
