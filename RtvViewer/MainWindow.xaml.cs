using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using RtvViewer.Models;
using RtvViewer.Services;

namespace RtvViewer;

public partial class MainWindow : Window
{
    private const long MaxFileBytes = 5L * 1024 * 1024 * 1024; // límite de un PUT a S3

    private readonly ObservableCollection<ModelRecord> _models = new();
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly CancellationTokenSource _cts = new();

    private ApsClient? _aps;
    private bool _polling;
    private bool _viewerInitialized;
    private bool _viewerReady;
    private string? _currentUrn;

    public MainWindow()
    {
        InitializeComponent();
        ModelsList.ItemsSource = _models;
        _models.CollectionChanged += (_, _) => UpdateModelsView();
        UpdateModelsView();
        _pollTimer.Tick += OnPollTick;
        Loaded += OnLoaded;
        Closed += (_, _) =>
        {
            _pollTimer.Stop();
            _cts.Cancel();
            _aps?.Dispose();
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!LoadCredentials())
        {
            Close();
            return;
        }

        foreach (var model in ModelStore.Load())
        {
            if (model.Status == "uploading")
            {
                model.Status = "incomplete";
                model.Error = "La subida se interrumpió. Quita el modelo y vuelve a subirlo.";
            }
            _models.Add(model);
        }
        SaveModels();
        _pollTimer.Start();
        UpdateUsageView();

        await VerifyCredentialsAsync();
    }

    // ---------------------------------------------------------------------
    // Credenciales APS: se leen de aps-credentials.json
    // ---------------------------------------------------------------------

    /// <summary>Lee el JSON de credenciales. Muestra el problema si no es utilizable.</summary>
    private bool LoadCredentials()
    {
        var credentials = ApsCredentialsStore.Load(out var error);
        if (credentials is null)
        {
            MessageBox.Show(this, error, "RTV Viewer", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        _aps?.Dispose();
        _aps = new ApsClient(credentials.ClientId, credentials.ClientSecret);
        return true;
    }

    private async Task VerifyCredentialsAsync()
    {
        var aps = _aps;
        if (aps is null) return;

        SetStatus("Verificando credenciales APS...");
        try
        {
            await aps.ValidateAsync(_cts.Token);
            SetStatus("Credenciales APS verificadas.");
        }
        catch (OperationCanceledException)
        {
            // La ventana se está cerrando.
        }
        catch (Exception ex)
        {
            SetStatus("APS rechazó las credenciales: " + ex.Message);
        }
    }

    private async void OnReloadCredentials(object sender, RoutedEventArgs e)
    {
        if (!LoadCredentials()) return;
        await VerifyCredentialsAsync();
    }

    // ---------------------------------------------------------------------
    // Subida: URL firmada -> PUT a S3 -> confirmación -> traducción SVF2
    // ---------------------------------------------------------------------

    private async void OnUpload(object sender, RoutedEventArgs e)
    {
        var aps = _aps;
        if (aps is null) return;

        var dialog = new OpenFileDialog
        {
            Filter = "Archivos Revit (*.rvt)|*.rvt",
            Title = "Selecciona un archivo RVT",
        };
        if (dialog.ShowDialog(this) != true) return;

        var file = new FileInfo(dialog.FileName);
        if (file.Length == 0 || file.Length > MaxFileBytes)
        {
            SetStatus("El archivo está vacío o supera el límite de 5 GB.");
            return;
        }

        var record = new ModelRecord
        {
            Name = file.Name,
            BucketKey = aps.BucketKey,
            Size = file.Length,
        };
        record.ObjectKey = $"{record.Id}_{SafeName(file.Name)}";
        _models.Insert(0, record);
        SaveModels();

        UploadButton.IsEnabled = false;
        UploadBar.Value = 0;
        UploadBar.Visibility = Visibility.Visible;
        SetStatus($"Subiendo {file.Name}...");

        try
        {
            await aps.UploadRvtAsync(file.FullName, record.ObjectKey,
                new Progress<int>(percent => UploadBar.Value = percent), _cts.Token);

            SetStatus("Pidiendo la traducción a APS...");
            record.Urn = await aps.StartTranslationAsync(record.ObjectKey, _cts.Token);
            record.Status = "translating";
            SetStatus("Traducción iniciada.");
        }
        catch (Exception ex)
        {
            record.Status = "failed";
            record.Error = ex.Message;
            SetStatus("Error al subir: " + ex.Message);
        }
        finally
        {
            UploadButton.IsEnabled = true;
            UploadBar.Visibility = Visibility.Collapsed;
            SaveModels();
            UpdateUsageView();
        }
    }

    // ---------------------------------------------------------------------
    // Estado de las traducciones
    // ---------------------------------------------------------------------

    private async void OnPollTick(object? sender, EventArgs e)
    {
        if (_polling || _aps is null) return;
        _polling = true;
        try
        {
            var aps = _aps;
            var pending = _models
                .Where(m => m.Status == "translating" && m.Urn is not null && m.BucketKey == aps.BucketKey)
                .ToList();

            foreach (var model in pending)
            {
                var state = await aps.GetManifestAsync(model.Urn!, _cts.Token);
                if (state is null)
                {
                    model.ProgressPercent = -1;
                }
                else if (state.Status == "success")
                {
                    model.Status = "ready";
                }
                else if (state.Status is "failed" or "timeout")
                {
                    model.Status = "failed";
                    model.Error = state.Error;
                }
                else
                {
                    model.ProgressPercent = state.Percent ?? -1;
                }
            }

            var exporting = _models
                .Where(m => m.IsIfcBusy && m.Urn is not null && m.BucketKey == aps.BucketKey)
                .ToList();

            foreach (var model in exporting)
            {
                var state = await aps.GetIfcStateAsync(model.Urn!, _cts.Token);
                if (state is null) continue; // APS aún no tiene el derivado IFC

                if (state.Status == "success")
                {
                    model.IfcFileUrn = state.FileUrn;
                    model.IfcStatus = "ready";
                    SetStatus($"IFC de {model.Name} listo para descargar.");
                }
                else if (state.Status is "failed" or "timeout")
                {
                    model.IfcStatus = "failed";
                    SetStatus("Error al exportar IFC: " + state.Error);
                }
                else
                {
                    model.ProgressPercent = state.Percent ?? -1;
                }
            }

            if (pending.Count > 0 || exporting.Count > 0) SaveModels();
            UpdateUsageView();
        }
        catch (OperationCanceledException)
        {
            // La ventana se está cerrando.
        }
        catch (Exception ex)
        {
            SetStatus("Error consultando APS: " + ex.Message);
        }
        finally
        {
            _polling = false;
        }
    }

    private void OnRemoveModel(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ModelRecord model) return;
        if (MessageBox.Show(this,
                $"¿Quitar \"{model.Name}\" de la lista? El archivo seguirá en tu bucket de APS.",
                "RTV Viewer", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;

        _models.Remove(model);
        SaveModels();
    }

    // ---------------------------------------------------------------------
    // Exportación a IFC: trabajo de Model Derivative -> sondeo -> descarga
    // ---------------------------------------------------------------------

    private async void OnExportIfc(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ModelRecord model || !model.IsIfcEnabled) return;

        var aps = _aps;
        if (aps is null || model.BucketKey != aps.BucketKey)
        {
            SetStatus("Este modelo se subió con otras credenciales APS. Vuelve a configurarlas para exportarlo.");
            return;
        }

        if (model.IfcStatus == "ready" && model.IfcFileUrn is not null)
        {
            await DownloadIfcAsync(aps, model);
            return;
        }

        try
        {
            await aps.StartIfcExportAsync(model.Urn!, _cts.Token);
            model.ProgressPercent = -1;
            model.IfcStatus = "exporting";
            SetStatus($"Exportando IFC de {model.Name}...");
        }
        catch (Exception ex)
        {
            model.IfcStatus = "failed";
            SetStatus("No se pudo iniciar la exportación IFC: " + ex.Message);
        }
        finally
        {
            SaveModels();
            UpdateUsageView();
        }
    }

    private async Task DownloadIfcAsync(ApsClient aps, ModelRecord model)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "Modelo IFC (*.ifc)|*.ifc",
            Title = "Guardar modelo IFC",
            FileName = Path.GetFileNameWithoutExtension(model.Name) + ".ifc",
        };
        if (dialog.ShowDialog(this) != true) return;

        SetStatus("Descargando IFC...");
        try
        {
            await aps.DownloadDerivativeAsync(model.IfcFileUrn!, dialog.FileName, _cts.Token);
            SetStatus($"IFC guardado en {dialog.FileName}");
        }
        catch (Exception ex)
        {
            SetStatus("Error al descargar IFC: " + ex.Message);
        }
    }

    // ---------------------------------------------------------------------
    // Visor: Autodesk Viewer dentro de WebView2 (página local viewer.html)
    // ---------------------------------------------------------------------

    private async void OnOpenModel(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ModelRecord model || !model.IsReady) return;

        if (_aps is null || model.BucketKey != _aps.BucketKey)
        {
            SetStatus("Este modelo se subió con otras credenciales APS. Vuelve a configurarlas para abrirlo.");
            return;
        }

        try
        {
            await EnsureViewerAsync();
        }
        catch (Exception ex)
        {
            SetStatus("No se pudo iniciar el visor (¿WebView2 Runtime instalado?): " + ex.Message);
            return;
        }

        _currentUrn = model.Urn;
        ViewerHint.Visibility = Visibility.Collapsed;
        Viewer.Visibility = Visibility.Visible;
        if (_viewerReady)
            PostToViewer(new { type = "load", urn = _currentUrn });
        SetStatus($"Abriendo {model.Name}...");
    }

    private async Task EnsureViewerAsync()
    {
        if (_viewerInitialized) return;
        _viewerInitialized = true;

        // Los datos de WebView2 no pueden ir junto al .exe: en Program Files no hay permiso de escritura.
        var userData = Path.Combine(SecureStore.Folder, "WebView2");
        var environment = await CoreWebView2Environment.CreateAsync(null, userData);
        await Viewer.EnsureCoreWebView2Async(environment);
        var core = Viewer.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping(
            "rtvviewer.local",
            Path.Combine(AppContext.BaseDirectory, "Web"),
            CoreWebView2HostResourceAccessKind.Allow);
        core.WebMessageReceived += OnViewerMessage;
        core.Navigate("https://rtvviewer.local/viewer.html");
    }

    private async void OnViewerMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        using var doc = JsonDocument.Parse(e.WebMessageAsJson);
        var type = doc.RootElement.GetProperty("type").GetString();

        switch (type)
        {
            case "ready":
                _viewerReady = true;
                if (_currentUrn is not null)
                    PostToViewer(new { type = "load", urn = _currentUrn });
                break;

            case "needToken":
                await SendViewerTokenAsync();
                break;

            case "error":
                SetStatus(doc.RootElement.GetProperty("message").GetString() ?? "Error en el visor.");
                break;
        }
    }

    private async Task SendViewerTokenAsync()
    {
        if (_aps is null)
        {
            PostToViewer(new { type = "error", message = "No hay credenciales APS configuradas." });
            return;
        }

        try
        {
            var (token, expiresIn) = await _aps.GetViewerTokenAsync(_cts.Token);
            PostToViewer(new { type = "token", token, expiresIn });
        }
        catch (Exception ex)
        {
            PostToViewer(new { type = "error", message = "No se pudo obtener el token del visor: " + ex.Message });
        }
    }

    private void PostToViewer(object payload)
        => Viewer.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(payload));

    // ---------------------------------------------------------------------
    // Utilidades
    // ---------------------------------------------------------------------

    private void SaveModels() => ModelStore.Save(_models);

    private void SetStatus(string text) => StatusText.Text = text;

    /// <summary>Muestra cuánto del plan gratuito mensual lleva usado esta app en este equipo.</summary>
    private void UpdateUsageView()
    {
        var usage = UsageStore.Current;
        var translationsLeft = Math.Max(0, UsageStore.FreeTranslationsPerMonth - usage.Translations);
        TranslationsUsage.Text = $"{usage.Translations} / {UsageStore.FreeTranslationsPerMonth}";
        TranslationsUsage.Foreground = translationsLeft == 0
            ? (System.Windows.Media.Brush)FindResource("DangerBrush")
            : (System.Windows.Media.Brush)FindResource("TextBrush");
        CallsUsage.Text = $"{usage.DerivativeCalls:N0} / {UsageStore.FreeCallsPerMonth:N0}";
    }

    /// <summary>Muestra la lista o el mensaje de estado vacío, y actualiza el contador.</summary>
    private void UpdateModelsView()
    {
        var hasModels = _models.Count > 0;
        ModelCount.Text = _models.Count.ToString();
        ModelsList.Visibility = hasModels ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = hasModels ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string SafeName(string name)
        => new(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_').ToArray());
}
