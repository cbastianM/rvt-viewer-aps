namespace RtvViewer.Models;

/// <summary>Client ID y Client Secret de la app APS creada por el propio usuario.</summary>
public sealed record ApsCredentials(string ClientId, string ClientSecret);
