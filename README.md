# AHK Manager

AHK Manager is a Windows desktop application for creating, editing, organizing, and running AutoHotkey scripts. It is built with WPF and .NET 8.

## Build

Build a self-contained x64 release:

```powershell
dotnet publish .\AHKManager.csproj -c Release -r win-x64 --self-contained true -p:PublishDir=bin\ReleasePublish
```

Build the installer with Inno Setup 6 using `AHKManagerSetup.iss`. The resulting
`AHKManager-Setup.exe` is written to `bin\BetaInstaller` for upload as a GitHub Release asset.

Scripts normally run with the current Windows user's permissions. The optional administrator
launch setting in the app prompts for Windows UAC approval each time; only enable it for scripts
whose code you trust.

## App updates

The updater reads a JSON manifest and verifies the installer size and SHA-256 before running it. Releases must be public so the app can download them without GitHub authentication.

See [GitHubUpdatePackage](./GitHubUpdatePackage/README.md) for the release assets and setup instructions. The app is configured to check this feed by default:

`https://github.com/saganruslan25-create/AHK-Manager/releases/latest/download/manifest.json`

## Store backend

The desktop app includes the Supabase Project URL and public `sb_publishable_` key so a fresh install can read the store without per-user setup. Row-level security limits anonymous catalog reads to approved scripts; uploads and account actions still require authentication. Never use a Supabase `service_role` key in the desktop app.

After applying `supabase_profile_setup.sql` and creating `public.store_scripts`, run
`supabase_store_security_setup.sql` in the Supabase SQL Editor to configure store security,
comments, and reactions. The store social features are unavailable until this SQL setup is applied.
If the app reports Supabase error `PGRST202` for comments or reactions, run the SQL setup again
to install the current RPC signatures, update commenter avatar data, and refresh the PostgREST schema cache.
The same setup adds authenticated RPCs for editing and deleting a user's own comments.
If avatar uploads fail with a storage row-level-security error, rerun either updated
`supabase_profile_setup.sql` or `supabase_store_security_setup.sql` to add the authenticated owner's
storage read policy required by avatar upserts.
Store moderation requires a current admin email-link verification. If the app reports that only
store administrators can moderate scripts, sign out, sign in again, and complete the new email-link verification.

Do not commit private keys, service-role credentials, access tokens, or local Supabase CLI state.
