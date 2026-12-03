# AHK Manager

AHK Manager is a Windows desktop application for creating, editing, organizing, and running AutoHotkey scripts. It is built with WPF and .NET 8.

## Build

Build a self-contained x64 release:

```powershell
dotnet publish .\AHKManager.csproj -c Release -r win-x64 --self-contained true -p:PublishDir=bin\Beta18GitHubPublish
```

The installer is configured by `AHKManagerSetup.iss` and requires Inno Setup 6.

## App updates

The updater reads a JSON manifest and verifies the installer size and SHA-256 before running it. Releases must be public so the app can download them without GitHub authentication.

See [GitHubUpdatePackage](./GitHubUpdatePackage/README.md) for the release assets and setup instructions. The app is configured to check this feed by default:

`https://github.com/saganruslan25-create/AHK-Manager/releases/latest/download/manifest.json`

Do not commit private keys, service-role credentials, access tokens, or local Supabase CLI state.
