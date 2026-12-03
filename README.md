# AHK Manager

AHK Manager is a Windows desktop application for creating, editing, organizing, and running AutoHotkey scripts. It is built with WPF and .NET 8.

## Build

Build a self-contained x64 release:

```powershell
dotnet publish .\AHKManager.csproj -c Release -r win-x64 --self-contained true -p:PublishDir=bin\ReleasePublish
```

Build the installer with Inno Setup 6 using `AHKManagerSetup.iss`. The resulting
`AHKManager-Setup.exe` is written to `bin\BetaInstaller` for upload as a GitHub Release asset.

## App updates

The updater reads a JSON manifest and verifies the installer size and SHA-256 before running it. Releases must be public so the app can download them without GitHub authentication.

See [GitHubUpdatePackage](./GitHubUpdatePackage/README.md) for the release assets and setup instructions. The app is configured to check this feed by default:

`https://github.com/saganruslan25-create/AHK-Manager/releases/latest/download/manifest.json`

## Store backend

After applying `supabase_profile_setup.sql` and creating `public.store_scripts`, run
`supabase_store_security_setup.sql` in the Supabase SQL Editor to configure store security,
comments, and reactions. The store social features are unavailable until this SQL setup is applied.

Do not commit private keys, service-role credentials, access tokens, or local Supabase CLI state.
