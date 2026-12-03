using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AHKManager;

public sealed record AppUpdateInfo(
    Version Version,
    string DownloadUrl,
    string Sha256,
    string Notes,
    long Size);

public static class AppUpdateService
{
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(3)
    };
    private const long MaximumInstallerBytes = 250 * 1024 * 1024;

    public static async Task<AppUpdateInfo?> CheckAsync(
        string manifestUrl,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(manifestUrl, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidDataException("URL manifest обновлений должен начинаться с HTTPS.");
        }

        using var response = await HttpClient.GetAsync(uri, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var manifest = await JsonSerializer.DeserializeAsync<AppUpdateManifest>(
            stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true },
            cancellationToken)
            ?? throw new InvalidDataException("Manifest обновления пуст или повреждён.");

        if (!Version.TryParse(manifest.Version, out var availableVersion)
            || availableVersion <= GetApplicationVersion())
        {
            return null;
        }

        if (!Uri.TryCreate(manifest.DownloadUrl, UriKind.Absolute, out var downloadUri)
            || downloadUri.Scheme != Uri.UriSchemeHttps
            || uri.Host != downloadUri.Host)
        {
            throw new InvalidDataException("Установщик должен размещаться на том же защищённом HTTPS-хосте.");
        }

        if (manifest.Sha256 is null
            || manifest.Sha256.Length != 64
            || manifest.Sha256.Any(character => !Uri.IsHexDigit(character))
            || manifest.Size is < 1024 or > MaximumInstallerBytes)
        {
            throw new InvalidDataException("Manifest содержит некорректную контрольную сумму или размер.");
        }

        return new AppUpdateInfo(
            availableVersion,
            downloadUri.AbsoluteUri,
            manifest.Sha256.ToLowerInvariant(),
            manifest.Notes?.Trim() ?? string.Empty,
            manifest.Size);
    }

    public static async Task<string> DownloadVerifiedInstallerAsync(
        AppUpdateInfo update,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var response = await HttpClient.GetAsync(
            update.DownloadUrl,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is long declaredSize
            && declaredSize != update.Size)
        {
            throw new InvalidDataException("Размер установщика не совпадает с manifest.");
        }

        var destination = Path.Combine(
            Path.GetTempPath(),
            $"AHKManager-Setup-{update.Version}.exe");
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var destinationStream = new FileStream(
            destination,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None);

        var buffer = new byte[128 * 1024];
        long received = 0;
        while (true)
        {
            var count = await source.ReadAsync(buffer, cancellationToken);
            if (count == 0)
            {
                break;
            }

            await destinationStream.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            received += count;
            if (received > update.Size)
            {
                throw new InvalidDataException("Установщик больше размера, указанного в manifest.");
            }

            progress?.Report(update.Size == 0 ? 0 : received * 100d / update.Size);
        }

        await destinationStream.FlushAsync(cancellationToken);
        destinationStream.Dispose();

        var actualHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(destination, cancellationToken))).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(update.Sha256),
                Convert.FromHexString(actualHash)))
        {
            File.Delete(destination);
            throw new InvalidDataException("Контрольная сумма установщика не совпадает. Обновление отклонено.");
        }

        return destination;
    }

    public static Version GetApplicationVersion()
    {
        var value = Assembly.GetEntryAssembly()?.GetName().Version;
        return value ?? new Version(0, 0, 0, 0);
    }

    private sealed class AppUpdateManifest
    {
        [JsonPropertyName("version")]
        public string? Version { get; init; }

        [JsonPropertyName("downloadUrl")]
        public string? DownloadUrl { get; init; }

        [JsonPropertyName("sha256")]
        public string? Sha256 { get; init; }

        [JsonPropertyName("size")]
        public long Size { get; init; }

        [JsonPropertyName("notes")]
        public string? Notes { get; init; }
    }
}
