using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace RtvViewer.Models;

/// <summary>Un RVT subido por el usuario y su estado en APS.</summary>
public sealed class ModelRecord : INotifyPropertyChanged
{
    private string _status = "uploading";
    private int _progressPercent = -1;
    private string? _error;
    private string? _urn;
    private string _ifcStatus = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string BucketKey { get; set; } = "";
    public string ObjectKey { get; set; } = "";
    public long Size { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public string? Urn
    {
        get => _urn;
        set { _urn = value; Changed(); Changed(nameof(IsReady)); Changed(nameof(IsIfcEnabled)); }
    }

    /// <summary>uploading | translating | ready | failed | incomplete</summary>
    public string Status
    {
        get => _status;
        set
        {
            _status = value;
            Changed(); Changed(nameof(StatusText)); Changed(nameof(IsReady)); Changed(nameof(IsIfcEnabled));
            Changed(nameof(IsBusy));
        }
    }

    /// <summary>"" (sin exportar) | exporting | ready (IFC listo para descargar) | failed</summary>
    public string IfcStatus
    {
        get => _ifcStatus;
        set
        {
            _ifcStatus = value;
            Changed(); Changed(nameof(IfcButtonText)); Changed(nameof(IsIfcBusy)); Changed(nameof(IsIfcEnabled));
            Changed(nameof(IsBusy));
        }
    }

    /// <summary>URN del archivo .ifc generado por APS; se guarda para poder descargarlo más tarde.</summary>
    public string? IfcFileUrn { get; set; }

    /// <summary>Porcentaje de la traducción o exportación en curso; -1 si APS aún no informa.</summary>
    [JsonIgnore]
    public int ProgressPercent
    {
        get => _progressPercent;
        set { _progressPercent = value; Changed(); Changed(nameof(IsProgressIndeterminate)); }
    }

    /// <summary>Sin porcentaje útil (APS aún no informa o sigue en 0 %) la barra se anima en lugar de quedarse vacía.</summary>
    [JsonIgnore]
    public bool IsProgressIndeterminate => ProgressPercent <= 0;

    [JsonIgnore]
    public bool IsBusy => Status == "translating" || IfcStatus == "exporting";

    public string? Error
    {
        get => _error;
        set { _error = value; Changed(); }
    }

    [JsonIgnore]
    public string StatusText => Status switch
    {
        "uploading" => "Subiendo",
        "translating" => "Traduciendo",
        "ready" => "Listo",
        "failed" => "Error",
        "incomplete" => "Subida incompleta",
        _ => Status
    };

    [JsonIgnore]
    public bool IsReady => Status == "ready" && Urn is not null;

    [JsonIgnore]
    public bool IsIfcBusy => IfcStatus == "exporting";

    [JsonIgnore]
    public bool IsIfcEnabled => IsReady && !IsIfcBusy;

    [JsonIgnore]
    public string IfcButtonText => IfcStatus switch
    {
        "exporting" => "Exportando IFC...",
        "ready" => "Descargar IFC",
        "failed" => "Reintentar IFC",
        _ => "Exportar IFC"
    };

    private void Changed([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
