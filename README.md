# RVT Viewer (Autodesk Platform Services)

Windows desktop app (WPF, .NET 10) to view Revit `.rvt` files without having Revit installed.
Each user brings their own APS credentials.

| Step | What the app does | APS API |
|---|---|---|
| Upload | Requests a signed URL and uploads the model | Data Management (OSS) |
| Translate | Converts RVT to SVF2 | Model Derivative |
| View | Shows the model in Autodesk Viewer inside WebView2 | Viewer v7 |

## Requirements

- Windows 10/11 x64, .NET 10 SDK, WebView2 Runtime
- An APS app with Data Management and Model Derivative APIs: [aps.autodesk.com/myapps](https://aps.autodesk.com/myapps)

## Run

1. Copy `RtvViewer/aps-credentials.example.json` to `RtvViewer/aps-credentials.json` and fill in your Client ID and Secret. That file is ignored by git.
2. Run:

```powershell
dotnet run --project .\RtvViewer
```

More detail, in Spanish: [README.es.md](README.es.md).