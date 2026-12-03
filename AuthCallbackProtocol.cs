using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace AHKManager;

internal static class AuthCallbackProtocol
{
    private const string Scheme = "ahkmanager-auth";
    private const string PipeNamePrefix = "AHKManager.AuthCallback.";
    private const int MaximumCallbackLength = 16_384;

    private static readonly string PipeName =
        PipeNamePrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Environment.UserName.ToUpperInvariant()))[..12]);

    public static Uri RedirectUri { get; } = new($"{Scheme}://auth/callback");

    public static void RegisterUriScheme()
    {
        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new InvalidOperationException("Не удалось определить путь к AHK Manager.");
        }

        using var protocolKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Scheme}", writable: true)
            ?? throw new InvalidOperationException("Не удалось зарегистрировать ссылку входа AHK Manager.");
        protocolKey.SetValue(string.Empty, "URL:AHK Manager Authentication", RegistryValueKind.String);
        protocolKey.SetValue("URL Protocol", string.Empty, RegistryValueKind.String);

        using var iconKey = protocolKey.CreateSubKey("DefaultIcon", writable: true)
            ?? throw new InvalidOperationException("Не удалось зарегистрировать значок ссылки входа.");
        iconKey.SetValue(string.Empty, $"\"{executablePath}\",0", RegistryValueKind.String);

        using var commandKey = protocolKey.CreateSubKey(@"shell\open\command", writable: true)
            ?? throw new InvalidOperationException("Не удалось зарегистрировать обработчик ссылки входа.");
        commandKey.SetValue(string.Empty, $"\"{executablePath}\" \"%1\"", RegistryValueKind.String);
    }

    public static Mutex? TryAcquirePrimaryInstance()
    {
        var mutexName = $@"Local\AHKManager.AuthCallback.{PipeName[(PipeName.LastIndexOf('.') + 1)..]}";
        var mutex = new Mutex(initiallyOwned: false, mutexName);
        try
        {
            if (mutex.WaitOne(0))
            {
                return mutex;
            }
        }
        catch (AbandonedMutexException)
        {
            return mutex;
        }

        mutex.Dispose();
        return null;
    }

    public static bool TryGetCallback(IEnumerable<string> arguments, out Uri callbackUri)
    {
        foreach (var argument in arguments)
        {
            if (TryParseCallback(argument, out callbackUri))
            {
                return true;
            }
        }

        callbackUri = null!;
        return false;
    }

    public static bool TryParseCallback(string? value, out Uri callbackUri)
    {
        if (value is not null
            && value.Length <= MaximumCallbackLength
            && Uri.TryCreate(value, UriKind.Absolute, out var parsed)
            && string.Equals(parsed.Scheme, Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(parsed.Host, "auth", StringComparison.OrdinalIgnoreCase)
            && string.Equals(parsed.AbsolutePath, "/callback", StringComparison.Ordinal)
            && string.IsNullOrEmpty(parsed.UserInfo)
            && parsed.Port == -1)
        {
            callbackUri = parsed;
            return true;
        }

        callbackUri = null!;
        return false;
    }

    public static string ReadAccessToken(Uri callbackUri)
    {
        var parameters = ParseParameters(callbackUri.Query.TrimStart('?'));
        foreach (var pair in ParseParameters(callbackUri.Fragment.TrimStart('#')))
        {
            parameters[pair.Key] = pair.Value;
        }

        if (parameters.TryGetValue("error_description", out var errorDescription)
            || parameters.TryGetValue("error", out errorDescription))
        {
            throw new InvalidDataException(
                string.IsNullOrWhiteSpace(errorDescription)
                    ? "Supabase отклонил ссылку входа."
                    : errorDescription[..Math.Min(errorDescription.Length, 512)]);
        }

        if (parameters.TryGetValue("type", out var type)
            && !string.Equals(type, "magiclink", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(type, "email", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Ссылка предназначена не для входа по почте.");
        }

        if (!parameters.TryGetValue("access_token", out var accessToken)
            || string.IsNullOrWhiteSpace(accessToken)
            || accessToken.Length > 8192)
        {
            throw new InvalidDataException("В ссылке Supabase отсутствует действительный токен входа.");
        }

        return accessToken;
    }

    public static string? ReadRefreshToken(Uri callbackUri)
    {
        var parameters = ParseParameters(callbackUri.Query.TrimStart('?'));
        foreach (var pair in ParseParameters(callbackUri.Fragment.TrimStart('#')))
        {
            parameters[pair.Key] = pair.Value;
        }

        if (!parameters.TryGetValue("refresh_token", out var refreshToken))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(refreshToken) || refreshToken.Length > 8192)
        {
            throw new InvalidDataException("В ссылке Supabase содержится недействительный refresh token.");
        }

        return refreshToken;
    }

    public static void StartListener(
        Action<Uri> callbackReceived,
        Action<Exception> listenerFailed,
        CancellationToken cancellationToken)
    {
        _ = ListenAsync(callbackReceived, listenerFailed, cancellationToken);
    }

    public static async Task<bool> TryForwardToPrimaryAsync(
        Uri callbackUri,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < TimeSpan.FromSeconds(3))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var pipe = new NamedPipeClientStream(
                    ".",
                    PipeName,
                    PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(250, cancellationToken);
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true)
                {
                    AutoFlush = true
                };
                await writer.WriteLineAsync(callbackUri.AbsoluteUri);
                return string.Equals(
                    await reader.ReadLineAsync(cancellationToken),
                    "OK",
                    StringComparison.Ordinal);
            }
            catch (Exception exception) when (exception is IOException or TimeoutException)
            {
                await Task.Delay(150, cancellationToken);
            }
        }

        return false;
    }

    private static async Task ListenAsync(
        Action<Uri> callbackReceived,
        Action<Exception> listenerFailed,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(cancellationToken);
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true)
                {
                    AutoFlush = true
                };
                var message = await reader.ReadLineAsync(cancellationToken);
                var accepted = TryParseCallback(message, out var callbackUri);
                if (accepted)
                {
                    callbackReceived(callbackUri);
                }

                await writer.WriteLineAsync(accepted ? "OK" : "ERR");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (IOException)
            {
                try
                {
                    await Task.Delay(250, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                listenerFailed(exception);
                return;
            }
        }
    }

    private static Dictionary<string, string> ParseParameters(string value)
    {
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in value.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            var key = separator < 0 ? part : part[..separator];
            var content = separator < 0 ? string.Empty : part[(separator + 1)..];
            try
            {
                parameters[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(content);
            }
            catch (UriFormatException exception)
            {
                throw new InvalidDataException("В ссылке входа повреждены параметры.", exception);
            }
        }

        return parameters;
    }
}
