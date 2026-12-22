# RTV Viewer (WPF)

Visor de archivos Revit (`.rvt`) de escritorio. Cada usuario usa **sus propias
credenciales de APS** (Autodesk Platform Services), así los créditos de
traducción y almacenamiento se cobran en su cuenta y no en la del propietario.

## Cómo funciona

| Paso | Qué hace la app | API de APS |
|------|-----------------|------------|
| Credenciales | Guarda Client ID y Client Secret del usuario, cifrados con DPAPI | Verifica con token + bucket |
| Subida | Pide una URL firmada y sube el RVT directamente a S3 | Data Management (OSS) |
| Traducción | Convierte el RVT a SVF2 | Model Derivative |
| Visor | Muestra el modelo en Autodesk Viewer dentro de WebView2 | Viewer v7 + token `viewables:read` |

El ejemplo `APS Automation` genera RVT en la nube con Design Automation. Este
visor no lo necesita: para ver un modelo se usa Model Derivative. Sí reutiliza
el mismo patrón de autenticación 2-legged, el bucket por Client ID y la subida
por URL firmada de ese ejemplo.

No usa servicios en la nube propios: no hay Firebase, ni servidor, ni login.
Los datos viven en el equipo, protegidos por la cuenta de Windows que los usa.

## Requisitos

- Windows 10/11 x64.
- .NET 10 SDK (para compilar) o .NET 10 Desktop Runtime (para ejecutar).
- WebView2 Runtime (viene con Windows 11 y con Edge actualizado).
- Una cuenta Autodesk (gratuita) para crear la app APS.

## Paso 1: Crear tus credenciales APS

1. Entra en [aps.autodesk.com/myapps](https://aps.autodesk.com/myapps) con tu cuenta Autodesk.
2. Pulsa **Create app**. Ponle un nombre (por ejemplo, `Mi RTV Viewer`).
3. Elige el tipo de app para acceso de servidor/web que ofrezca el portal. Si te
   pide APIs, marca **Data Management API** y **Model Derivative API**.
   *(Las etiquetas exactas del portal pueden cambiar; lo importante es tener
   acceso a OSS y Model Derivative.)*
4. Abre la app y copia el **Client ID** y el **Client Secret**.
5. Abre `RtvViewer\aps-credentials.json` (en la carpeta del proyecto) y pon tus valores:

```json
{
  "clientId": "tu-client-id",
  "clientSecret": "tu-client-secret"
}
```

El archivo se copia junto al ejecutable al compilar, así que después de editarlo
vuelve a ejecutar la app (F5 o `dotnet run`). **Recargar credenciales** solo relee la copia que está junto al `.exe`.
Si el archivo falta junto al ejecutable, la app crea una plantilla vacía.
Al arrancar, la app comprueba las credenciales con APS y muestra el resultado en la barra inferior.

Notas:

- El archivo guarda el Client Secret en texto plano. No lo subas a repositorios ni lo compartas.
- Si el secret se filtra, regéneralo en el portal de APS, actualiza el JSON y pulsa **Recargar credenciales**.
- Los modelos se guardan en un bucket de APS asociado al Client ID. Un modelo
  subido con unas credenciales no se abre si cambias a otras.

## Paso 2: Ejecutar

Desde PowerShell, dentro de esta carpeta:

```powershell
dotnet restore
dotnet run -c Release
```

Para generar un ejecutable distribuible:

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -o ..\publish
```

Se crea `RtvViewer.exe` en la carpeta `publish` junto con la carpeta `Web`.

## Uso

1. **Subir RVT...** elige un `.rvt` (hasta 5 GB). La app lo sube a tu bucket APS y pide la traducción.
2. La lista muestra el estado: *Subiendo → Traduciendo → Listo*. Puede tardar varios minutos.
3. Pulsa **Abrir** en un modelo *Listo* para verlo en el visor.
4. **Exportar IFC** (en un modelo *Listo*) lanza en APS la exportación del RVT a IFC 2x3, la versión por defecto de APS. Cuando termina, el botón cambia a **Descargar IFC** y te pide dónde guardar el `.ifc`. La exportación es del modelo completo.
5. **Quitar** solo borra la entrada de la lista; el archivo permanece en tu bucket de APS.
6. **Recargar credenciales** vuelve a leer `aps-credentials.json` después de editarlo.

## Costes y límites

- Cada subida, traducción y almacenamiento consume créditos de **la cuenta APS del usuario**.
- La app usa bucket de tipo *persistent*: los archivos no caducan. Para liberar espacio hay que borrarlos desde la cuenta APS.
- Tamaño máximo por archivo: 5 GB (límite de una subida única a S3).

## Dónde están los datos locales

| Archivo | Contenido |
|---------|-----------|
| `RtvViewer\aps-credentials.json` (origen) | Client ID y Client Secret (texto plano). Se copia a la carpeta de salida al compilar |
| `<carpeta de salida>\aps-credentials.json` | Copia que lee la app |
| `%LOCALAPPDATA%\RtvViewer\models.json` | Lista de modelos (sin secretos) |

## Estructura

```
RtvViewer/
  App.xaml(.cs)              Arranque de la app
  MainWindow.xaml(.cs)       Lista de modelos, subida, visor
  Services/ApsClient.cs      Llamadas REST a APS (token, OSS, Model Derivative)
  aps-credentials.json       Credenciales APS (origen, se copia al compilar)
  Services/ApsCredentialsStore.cs  Lee aps-credentials.json junto al ejecutable
  Services/SecureStore.cs    Carpeta de datos y lista de modelos
  Web/viewer.html            Autodesk Viewer v7 (cargado en WebView2)
```
