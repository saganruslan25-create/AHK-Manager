using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AHKManager;

public sealed record AutoHotkeyInstallation(string Version, string Path);

public sealed class AutoHotkeyStatus
{
    public IReadOnlyList<AutoHotkeyInstallation> V1Installations { get; init; } = [];
    public IReadOnlyList<AutoHotkeyInstallation> V2Installations { get; init; } = [];
    public string? LatestV1 { get; init; }
    public string? LatestV2 { get; init; }
}

public static class AutoHotkeyService
{
    private const string V1VersionUrl = "https://www.autohotkey.com/download/1.1/version.txt";
    private const string V1DownloadRoot = "https://www.autohotkey.com/download/1.1/";
    private const string V2ReleaseApi = "https://api.github.com/repos/AutoHotkey/AutoHotkey/releases/latest";
    private const long MaximumArchiveBytes = 32 * 1024 * 1024;
    private const long MaximumExtractedBytes = 160 * 1024 * 1024;
    private static readonly HttpClient HttpClient = CreateHttpClient();

    public static async Task<AutoHotkeyStatus> CheckAsync(CancellationToken cancellationToken = default)
    {
        var latestV1 = await GetLatestV1VersionAsync(cancellationToken);
        var latestV2 = await GetLatestV2ReleaseAsync(cancellationToken);

        return new AutoHotkeyStatus
        {
            V1Installations = FindInstallations(1),
            V2Installations = FindInstallations(2),
            LatestV1 = latestV1,
            LatestV2 = latestV2.Version
        };
    }

    public static async Task<string> InstallLatestAsync(
        int majorVersion,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (majorVersion is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(majorVersion));
        }

        progress?.Report(UiPreferences.Get("InstallFetching"));
        var package = majorVersion == 1
            ? await GetLatestV1PackageAsync(cancellationToken)
            : await GetLatestV2PackageAsync(cancellationToken);

        var runtimeRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AHK Manager",
            "Runtime",
            $"v{majorVersion}");
        var destination = Path.Combine(runtimeRoot, package.Version);
        Directory.CreateDirectory(runtimeRoot);

        if (Directory.Exists(destination))
        {
            progress?.Report(string.Format(
                UiPreferences.Get("AlreadyInstalled"),
                package.Version));
            return package.Version;
        }

        var archivePath = Path.Combine(Path.GetTempPath(), $"ahk-manager-{Guid.NewGuid():N}.zip");
        var stagingPath = Path.Combine(runtimeRoot, $".install-{Guid.NewGuid():N}");

        try
        {
            progress?.Report(UiPreferences.Get("InstallDownloading"));
            await DownloadAndVerifyAsync(package.DownloadUrl, package.Sha256, archivePath, cancellationToken);

            progress?.Report(UiPreferences.Get("InstallVerifying"));
            Directory.CreateDirectory(stagingPath);
            ExtractArchive(archivePath, stagingPath);
            ValidateRuntime(stagingPath, majorVersion);
            Directory.Move(stagingPath, destination);
            progress?.Report(string.Format(
                UiPreferences.Get("InstalledVersionStatus"),
                package.Version));
            return package.Version;
        }
        finally
        {
            if (File.Exists(archivePath))
            {
                File.Delete(archivePath);
            }

            if (Directory.Exists(stagingPath))
            {
                Directory.Delete(stagingPath, true);
            }
        }
    }

    public static IReadOnlyList<AutoHotkeyInstallation> FindInstallations(int majorVersion)
    {
        if (majorVersion is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(majorVersion));
        }

        var candidates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var executableNames = majorVersion == 1
            ? new[] { "AutoHotkey.exe", "AutoHotkeyU64.exe", "AutoHotkeyU32.exe", "AutoHotkeyA32.exe" }
            : new[] { "AutoHotkey.exe", "AutoHotkey64.exe", "AutoHotkey32.exe" };

        foreach (var installLocation in GetRegisteredInstallLocations())
        {
            AddExecutables(installLocation, executableNames, candidates);
            AddVersionedDirectories(installLocation, executableNames, candidates);
        }

        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AHK Manager",
                "Runtime")
        };
        foreach (var root in roots.Where(Directory.Exists))
        {
            AddExecutables(Path.Combine(root, "AutoHotkey"), executableNames, candidates);
            AddVersionedDirectories(Path.Combine(root, "AutoHotkey"), executableNames, candidates);
            AddExecutables(Path.Combine(root, $"v{majorVersion}"), executableNames, candidates);
            AddVersionedDirectories(Path.Combine(root, $"v{majorVersion}"), executableNames, candidates);
        }

        return candidates.Select(pair => new AutoHotkeyInstallation(
                string.IsNullOrWhiteSpace(pair.Value) ? GetFileVersion(pair.Key) : pair.Value,
                pair.Key))
            .Where(installation => installation.Version.StartsWith(
                $"{majorVersion}.",
                StringComparison.Ordinal))
            .OrderBy(installation => installation.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static string? GetApplicationVersion()
    {
        var version = Assembly.GetEntryAssembly()?.GetName().Version;
        return version is null ? null : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AHKManager/1.0");
        return client;
    }

    private static async Task<string> GetLatestV1VersionAsync(CancellationToken cancellationToken)
    {
        using var response = await HttpClient.GetAsync(V1VersionUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        var version = (await response.Content.ReadAsStringAsync(cancellationToken)).Trim();
        if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+(?:\.\d+)?$"))
        {
            throw new InvalidDataException("Официальный источник AutoHotkey v1 вернул неизвестный формат версии.");
        }

        return version;
    }

    private static async Task<(string Version, string DownloadUrl, string Sha256)> GetLatestV1PackageAsync(
        CancellationToken cancellationToken)
    {
        var version = await GetLatestV1VersionAsync(cancellationToken);
        var archiveName = $"AutoHotkey_{version}.zip";
        var checksumUrl = $"{V1DownloadRoot}{archiveName}.sha256";
        using var response = await HttpClient.GetAsync(checksumUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        var checksumText = await response.Content.ReadAsStringAsync(cancellationToken);
        var match = Regex.Match(checksumText, @"\b([0-9A-Fa-f]{64})\b");
        if (!match.Success)
        {
            throw new InvalidDataException("Не удалось получить контрольную сумму архива AutoHotkey v1.");
        }

        return (
            version,
            $"{V1DownloadRoot}{archiveName}",
            match.Groups[1].Value.ToLowerInvariant());
    }

    private static async Task<(string Version, string DownloadUrl, string Sha256)> GetLatestV2PackageAsync(
        CancellationToken cancellationToken)
    {
        var release = await GetLatestV2ReleaseAsync(cancellationToken);
        return (release.Version, release.DownloadUrl, release.Sha256);
    }

    private static async Task<(string Version, string DownloadUrl, string Sha256)> GetLatestV2ReleaseAsync(
        CancellationToken cancellationToken)
    {
        using var response = await HttpClient.GetAsync(V2ReleaseApi, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var root = json.RootElement;
        var tag = root.GetProperty("tag_name").GetString();
        if (string.IsNullOrWhiteSpace(tag)
            || !Regex.IsMatch(tag, @"^v?2\.\d+\.\d+$"))
        {
            throw new InvalidDataException("GitHub вернул неизвестный формат стабильной версии AutoHotkey v2.");
        }

        var version = tag.TrimStart('v');
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString();
            if (!string.Equals(name, $"AutoHotkey_{version}.zip", StringComparison.Ordinal))
            {
                continue;
            }

            var digest = asset.GetProperty("digest").GetString();
            var downloadUrl = asset.GetProperty("browser_download_url").GetString();
            if (digest is null
                || !Regex.IsMatch(digest, @"(?i)^sha256:[0-9a-f]{64}$")
                || string.IsNullOrWhiteSpace(downloadUrl))
            {
                throw new InvalidDataException("Для архива AutoHotkey v2 не найдена официальная SHA-256 контрольная сумма.");
            }

            return (version, downloadUrl, digest["sha256:".Length..].ToLowerInvariant());
        }

        throw new InvalidDataException("В официальном релизе AutoHotkey v2 не найден ZIP-архив.");
    }

    private static async Task DownloadAndVerifyAsync(
        string url,
        string expectedSha256,
        string destination,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Host, "www.autohotkey.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Установочный архив должен загружаться по HTTPS с официального источника.");
        }

        using var response = await HttpClient.GetAsync(
            uri,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaximumArchiveBytes)
        {
            throw new InvalidDataException("Размер архива превышает допустимый предел.");
        }

        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
        {
            var buffer = new byte[81920];
            long totalBytes = 0;
            while (true)
            {
                var bytesRead = await input.ReadAsync(buffer, cancellationToken);
                if (bytesRead == 0)
                {
                    break;
                }

                totalBytes += bytesRead;
                if (totalBytes > MaximumArchiveBytes)
                {
                    throw new InvalidDataException("Размер архива превышает допустимый предел.");
                }

                await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            }
        }

        await using var downloadedFile = File.OpenRead(destination);
        var actualSha256 = Convert.ToHexString(await SHA256.HashDataAsync(downloadedFile, cancellationToken));
        if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(actualSha256),
                Convert.FromHexString(expectedSha256)))
        {
            throw new InvalidDataException("SHA-256 архива не совпадает с контрольной суммой официального источника.");
        }
    }

    private static void ExtractArchive(string archivePath, string destinationPath)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var destinationRoot = Path.GetFullPath(destinationPath) + Path.DirectorySeparatorChar;
        long expandedBytes = 0;
        if (archive.Entries.Count > 2000)
        {
            throw new InvalidDataException("В архиве слишком много файлов.");
        }

        foreach (var entry in archive.Entries)
        {
            expandedBytes += entry.Length;
            if (expandedBytes > MaximumExtractedBytes)
            {
                throw new InvalidDataException("Распакованный архив превышает допустимый размер.");
            }

            var entryPath = Path.GetFullPath(Path.Combine(
                destinationPath,
                entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!entryPath.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("В архиве обнаружен недопустимый путь файла.");
            }

            if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(entryPath);
                continue;
            }

            var parentPath = Path.GetDirectoryName(entryPath)
                ?? throw new InvalidDataException("У файла в архиве отсутствует папка назначения.");
            Directory.CreateDirectory(parentPath);
            entry.ExtractToFile(entryPath);
        }
    }

    private static void ValidateRuntime(string directory, int majorVersion)
    {
        var executableNames = majorVersion == 1
            ? new[] { "AutoHotkey.exe", "AutoHotkeyU64.exe", "AutoHotkeyU32.exe", "AutoHotkeyA32.exe" }
            : new[] { "AutoHotkey.exe", "AutoHotkey64.exe", "AutoHotkey32.exe" };
        var executable = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .FirstOrDefault(path => executableNames.Contains(
                Path.GetFileName(path),
                StringComparer.OrdinalIgnoreCase));
        if (executable is null)
        {
            throw new InvalidDataException($"В проверенном архиве не найден исполняемый файл AutoHotkey v{majorVersion}.");
        }

        var version = GetFileVersion(executable);
        if (!version.StartsWith($"{majorVersion}.", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Содержимое архива не соответствует AutoHotkey v{majorVersion}.");
        }
    }

    private static IEnumerable<string> GetRegisteredInstallLocations()
    {
        var locations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uninstallPaths = new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };

        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var uninstallPath in uninstallPaths)
            {
                using var uninstallKey = hive.OpenSubKey(uninstallPath);
                if (uninstallKey is null)
                {
                    continue;
                }

                foreach (var subKeyName in uninstallKey.GetSubKeyNames())
                {
                    using var appKey = uninstallKey.OpenSubKey(subKeyName);
                    var displayName = appKey?.GetValue("DisplayName") as string;
                    if (displayName?.Contains("AutoHotkey", StringComparison.OrdinalIgnoreCase) != true)
                    {
                        continue;
                    }

                    var installLocation = appKey?.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrWhiteSpace(installLocation))
                    {
                        locations.Add(installLocation);
                    }
                }
            }
        }

        return locations;
    }

    private static void AddVersionedDirectories(
        string directory,
        IEnumerable<string> executableNames,
        IDictionary<string, string> candidates)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var subdirectory in Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly))
        {
            AddExecutables(subdirectory, executableNames, candidates);
        }
    }

    private static void AddExecutables(
        string directory,
        IEnumerable<string> executableNames,
        IDictionary<string, string> candidates)
    {
        foreach (var name in executableNames)
        {
            var path = Path.Combine(directory, name);
            if (File.Exists(path))
            {
                candidates[path] = GetFileVersion(path);
            }
        }
    }

    private static string GetFileVersion(string path)
    {
        var versionInfo = FileVersionInfo.GetVersionInfo(path);
        return string.IsNullOrWhiteSpace(versionInfo.ProductVersion)
            ? versionInfo.FileVersion ?? "версия неизвестна"
            : versionInfo.ProductVersion;
    }
}
