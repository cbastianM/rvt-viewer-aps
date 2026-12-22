using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace RtvViewer.Services;

public sealed class ApsException : Exception
{
    public ApsException(string message) : base(message) { }
}

/// <summary>Percent es null si APS no informa de un porcentaje (p. ej. "pending").</summary>
public sealed record ManifestState(string Status, string Progress, string? Error, int? Percent = null);

/// <summary>Estado de la exportación IFC. FileUrn solo tiene valor cuando Status es "success".</summary>
public sealed record IfcState(string Status, string? FileUrn, string? Error, int? Percent = null);

/// <summary>
/// Cliente de APS que usa las credenciales del propio usuario. Todas las llamadas
/// (almacenamiento, traducción, token del viewer) consumen cuota de SU cuenta APS.
/// </summary>
public sealed class ApsClient : IDisposable
{
    private const string ApiRoot = "https://developer.api.autodesk.com";
    private const string DefaultScopes = "bucket:create bucket:read data:read data:write data:create viewables:read";
    private const string OssRegion = "US";

    private readonly string _clientId;
    private readonly string _clientSecret;
    private readonly HttpClient _http;
    private string? _token;
    private DateTimeOffset _tokenExpiresAt;

    public ApsClient(string clientId, string clientSecret)
    {
        _clientId = clientId;
        _clientSecret = clientSecret;
        BucketKey = BucketKeyFor(clientId);
        // Timeout infinito: las subidas de RVT grandes pueden tardar mucho.
        _http = new HttpClient { BaseAddress = new Uri(ApiRoot), Timeout = Timeout.InfiniteTimeSpan };
    }

    public string BucketKey { get; }

    /// <summary>Las bucket keys son globales en APS; el Client ID del usuario las hace únicas.</summary>
    public static string BucketKeyFor(string clientId)
    {
        var normalized = new string(clientId.ToLowerInvariant()
            .Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_')
            .ToArray());
        var key = "rtv_viewer_" + normalized;
        return key.Length > 128 ? key[..128] : key;
    }

    /// <summary>Comprueba token y bucket. Sirve para validar credenciales al guardarlas.</summary>
    public async Task ValidateAsync(CancellationToken ct = default)
    {
        await GetTokenAsync(ct);
        await EnsureBucketAsync(ct);
    }

    public async Task<string> GetTokenAsync(CancellationToken ct = default)
    {
        if (_token is not null && _tokenExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
            return _token;

        var (token, expiresIn) = await RequestTokenAsync(DefaultScopes, ct);
        _token = token;
        _tokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
        return token;
    }

    /// <summary>Token de solo lectura para el Viewer (scope viewables:read).</summary>
    public Task<(string Token, int ExpiresIn)> GetViewerTokenAsync(CancellationToken ct = default)
        => RequestTokenAsync("viewables:read", ct);

    private async Task<(string Token, int ExpiresIn)> RequestTokenAsync(string scope, CancellationToken ct)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = _clientId,
            ["client_secret"] = _clientSecret,
            ["grant_type"] = "client_credentials",
            ["scope"] = scope,
        });
        using var response = await _http.PostAsync("/authentication/v2/token", form, ct);
        var json = await ReadJsonAsync(response, "token de APS", ct);
        return (json["access_token"]!.GetValue<string>(), json["expires_in"]!.GetValue<int>());
    }

    /// <summary>Crea el bucket propio del usuario si no existe (igual que en el ejemplo APS Automation).</summary>
    private async Task EnsureBucketAsync(CancellationToken ct)
    {
        using (var check = await SendAsync(HttpMethod.Get, $"/oss/v2/buckets/{Enc(BucketKey)}/details", null, null, ct))
        {
            if (check.IsSuccessStatusCode) return;
            if (check.StatusCode != HttpStatusCode.NotFound)
                await ReadJsonAsync(check, "comprobar bucket", ct); // lanza con el detalle de APS
        }

        var body = new JsonObject
        {
            ["bucketKey"] = BucketKey,
            ["access"] = "full",
            ["policyKey"] = "persistent",
        };
        using (var create = await SendAsync(HttpMethod.Post, "/oss/v2/buckets", body,
                   new Dictionary<string, string> { ["x-ads-region"] = OssRegion }, ct))
        {
            if (create.StatusCode != HttpStatusCode.Conflict) // 409 = ya existe
                await ReadJsonAsync(create, "crear bucket", ct);
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            using var recheck = await SendAsync(HttpMethod.Get, $"/oss/v2/buckets/{Enc(BucketKey)}/details", null, null, ct);
            if (recheck.IsSuccessStatusCode) return;
        }
        throw new ApsException($"APS no confirmó el bucket '{BucketKey}' después de crearlo.");
    }

    /// <summary>Sube el RVT a OSS mediante URL firmada de S3 y confirma el objeto.</summary>
    public async Task UploadRvtAsync(string filePath, string objectKey, IProgress<int>? progress, CancellationToken ct)
    {
        // 1) Pedir URL firmada y uploadKey.
        string uploadKey;
        string signedUrl;
        using (var signed = await SendAsync(HttpMethod.Get,
                   $"/oss/v2/buckets/{Enc(BucketKey)}/objects/{Enc(objectKey)}/signeds3upload?parts=1&firstPart=1&minutesExpiration=30",
                   null, null, ct))
        {
            var json = await ReadJsonAsync(signed, "URL de subida", ct);
            uploadKey = json["uploadKey"]!.GetValue<string>();
            signedUrl = json["urls"]!.AsArray()[0]!.GetValue<string>();
        }

        // 2) PUT directo del archivo a S3 (sin token de APS).
        await using (var fileStream = File.OpenRead(filePath))
        {
            using var content = new StreamContent(fileStream, 1024 * 1024);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var timer = progress is null
                ? null
                : new Timer(_ => progress.Report((int)(fileStream.Position * 100 / Math.Max(1, fileStream.Length))),
                    null, 0, 250);
            using var put = await _http.PutAsync(signedUrl, content, ct);
            if (!put.IsSuccessStatusCode)
                throw new ApsException($"La subida a S3 falló (HTTP {(int)put.StatusCode}).");
        }
        progress?.Report(100);

        // 3) Confirmar el objeto en OSS.
        using var complete = await SendAsync(HttpMethod.Post,
            $"/oss/v2/buckets/{Enc(BucketKey)}/objects/{Enc(objectKey)}/signeds3upload",
            new JsonObject { ["uploadKey"] = uploadKey },
            new Dictionary<string, string> { ["x-ads-meta-Content-Type"] = "application/octet-stream" },
            ct);
        await ReadJsonAsync(complete, "confirmar subida", ct);
    }

    /// <summary>Lanza la traducción SVF2 (la que usa el Viewer). Devuelve el URN.</summary>
    public async Task<string> StartTranslationAsync(string objectKey, CancellationToken ct)
    {
        var urn = MakeUrn(BucketKey, objectKey);
        var body = new JsonObject
        {
            ["input"] = new JsonObject { ["urn"] = urn },
            ["output"] = new JsonObject
            {
                ["formats"] = new JsonArray(new JsonObject
                {
                    ["type"] = "svf2",
                    ["views"] = new JsonArray("2d", "3d"),
                }),
            },
        };
        using var response = await SendAsync(HttpMethod.Post, "/modelderivative/v2/designdata/job", body, null, ct);
        await ReadJsonAsync(response, "iniciar traducción", ct);
        UsageStore.AddTranslation();
        return urn;
    }

    /// <summary>Estado de la traducción. Devuelve null si APS aún no tiene manifest.</summary>
    public async Task<ManifestState?> GetManifestAsync(string urn, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/modelderivative/v2/designdata/{urn}/manifest", null, null, ct);
        UsageStore.AddDerivativeCall();
        if (response.StatusCode == HttpStatusCode.NotFound) return null;

        var json = await ReadJsonAsync(response, "estado de traducción", ct);
        var status = json["status"]?.GetValue<string>() ?? "pending";
        var progress = json["progress"]?.GetValue<string>() ?? status;
        string? error = null;
        if (status is "failed" or "timeout")
            error = CollectErrors(json);
        return new ManifestState(status, progress, error, ParsePercent(progress));
    }

    /// <summary>
    /// Lanza un trabajo de Model Derivative que exporta el RVT completo a IFC (versión por defecto de APS).
    /// Es un trabajo aparte de la traducción SVF2 y consume la misma cuota de traducciones.
    /// </summary>
    public async Task StartIfcExportAsync(string urn, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["input"] = new JsonObject { ["urn"] = urn },
            ["output"] = new JsonObject
            {
                ["formats"] = new JsonArray(new JsonObject { ["type"] = "ifc" }),
            },
        };
        // Sin x-ads-force: con "true" APS borra el manifest y la traducción SVF2 del visor.
        using var response = await SendAsync(HttpMethod.Post, "/modelderivative/v2/designdata/job", body, null, ct);
        await ReadJsonAsync(response, "iniciar exportación IFC", ct);
        UsageStore.AddTranslation();
    }

    /// <summary>Estado de la exportación IFC. Devuelve null si el manifest aún no tiene el derivado IFC.</summary>
    public async Task<IfcState?> GetIfcStateAsync(string urn, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/modelderivative/v2/designdata/{urn}/manifest", null, null, ct);
        UsageStore.AddDerivativeCall();
        if (response.StatusCode == HttpStatusCode.NotFound) return null;

        var json = await ReadJsonAsync(response, "estado de exportación IFC", ct);
        foreach (var derivative in json["derivatives"]?.AsArray() ?? [])
        {
            if (derivative?["outputType"]?.GetValue<string>() != "ifc") continue;

            var status = derivative["status"]?.GetValue<string>() ?? "pending";
            if (status == "success")
            {
                var fileUrn = FindIfcFileUrn(derivative);
                return fileUrn is null
                    ? new IfcState("failed", null, "APS terminó la exportación IFC pero no indicó el archivo.")
                    : new IfcState(status, fileUrn, null);
            }
            if (status is "failed" or "timeout")
                return new IfcState(status, null, CollectDerivativeErrors(derivative));
            return new IfcState(status, null, null, ParsePercent(derivative["progress"]?.GetValue<string>()));
        }
        return null;
    }

    /// <summary>Descarga un derivado (por su URN de archivo) a una ruta local.</summary>
    public async Task DownloadDerivativeAsync(string derivativeUrn, string destinationPath, CancellationToken ct)
    {
        var token = await GetTokenAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"/derivativeservice/v2/derivatives/{Enc(derivativeUrn)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            await ReadJsonAsync(response, "descargar IFC", ct); // lanza con el detalle de APS

        await using var source = await response.Content.ReadAsStreamAsync(ct);
        await using var target = File.Create(destinationPath);
        await source.CopyToAsync(target, ct);
    }

    /// <summary>Busca en el árbol del derivado el recurso .ifc (o, si no hay, el primer recurso con URN).</summary>
    private static string? FindIfcFileUrn(JsonNode derivative)
    {
        string? fallback = null;
        var stack = new Stack<JsonNode>();
        stack.Push(derivative);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is JsonObject obj)
            {
                var urn = obj["urn"]?.GetValue<string>();
                var type = obj["type"]?.GetValue<string>();
                if (urn is not null && type == "resource")
                {
                    if (urn.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase)) return urn;
                    fallback ??= urn;
                }
                if (obj["children"] is JsonArray children)
                    foreach (var child in children.Reverse())
                        if (child is not null) stack.Push(child);
            }
        }
        return fallback;
    }

    private static string CollectDerivativeErrors(JsonNode derivative)
    {
        var messages = new List<string>();
        foreach (var message in derivative["messages"]?.AsArray() ?? [])
        {
            var text = message?["message"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(text)) messages.Add(text);
        }
        return messages.Count > 0 ? string.Join(" ", messages) : "La exportación IFC de APS falló.";
    }

    /// <summary>APS devuelve el progreso como "45% complete"; devuelve null si no hay porcentaje.</summary>
    private static int? ParsePercent(string? progress)
    {
        if (string.IsNullOrWhiteSpace(progress) || !progress.Contains('%')) return null;
        var digits = new string(progress.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var value) ? Math.Clamp(value, 0, 100) : null;
    }

    public static string MakeUrn(string bucketKey, string objectKey)
    {
        var raw = $"urn:adsk.objects:os.object:{bucketKey}/{objectKey}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string CollectErrors(JsonNode manifest)
    {
        var messages = new List<string>();
        foreach (var derivative in manifest["derivatives"]?.AsArray() ?? [])
        {
            foreach (var message in derivative?["messages"]?.AsArray() ?? [])
            {
                var text = message?["message"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(text)) messages.Add(text);
            }
        }
        return messages.Count > 0 ? string.Join(" ", messages) : "La traducción de APS falló.";
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        JsonNode? body,
        Dictionary<string, string>? headers,
        CancellationToken ct)
    {
        var token = await GetTokenAsync(ct);
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (headers is not null)
            foreach (var (name, value) in headers)
                request.Headers.TryAddWithoutValidation(name, value);
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return await _http.SendAsync(request, ct);
    }

    private static async Task<JsonNode> ReadJsonAsync(HttpResponseMessage response, string what, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            var trimmed = text.Length > 400 ? text[..400] : text;
            throw new ApsException($"APS devolvió {(int)response.StatusCode} al {what}: {trimmed}");
        }
        return JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text)!;
    }

    private static string Enc(string value) => Uri.EscapeDataString(value);

    public void Dispose() => _http.Dispose();
}
