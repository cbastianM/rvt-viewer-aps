using System.IO;
using System.Text.Json;

namespace RtvViewer.Services;

/// <summary>
/// Contadores mensuales de Model Derivative guardados en usage.json.
/// Solo cuenta lo que hace esta app en este equipo. El uso oficial está en la cuenta de Autodesk.
/// </summary>
public static class UsageStore
{
    /// <summary>Traducciones complejas gratuitas al mes (hoja de tarifas de APS).</summary>
    public const int FreeTranslationsPerMonth = 20;

    /// <summary>Llamadas básicas gratuitas al mes de Model Derivative (hoja de tarifas de APS).</summary>
    public const int FreeCallsPerMonth = 300_000;

    private static readonly string FilePath = Path.Combine(SecureStore.Folder, "usage.json");
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public sealed class Counters
    {
        public string Month { get; set; } = "";
        public int Translations { get; set; }
        public int DerivativeCalls { get; set; }
    }

    public static Counters Current
    {
        get
        {
            lock (Gate) return Read();
        }
    }

    public static void AddTranslation() => Update(c => c.Translations++);

    public static void AddDerivativeCall() => Update(c => c.DerivativeCalls++);

    private static void Update(Action<Counters> change)
    {
        lock (Gate)
        {
            var counters = Read();
            change(counters);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(counters, Options));
        }
    }

    /// <summary>Lee los contadores del mes actual. Si cambió el mes, empieza desde cero.</summary>
    private static Counters Read()
    {
        var month = DateTime.UtcNow.ToString("yyyy-MM");
        Counters? counters = null;
        if (File.Exists(FilePath))
            counters = JsonSerializer.Deserialize<Counters>(File.ReadAllText(FilePath));

        if (counters is null || counters.Month != month)
            counters = new Counters { Month = month };
        return counters;
    }
}
