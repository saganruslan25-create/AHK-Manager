using System.Configuration;
using System.Data;
using System.IO;
using System.Windows;

namespace AHKManager;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private Mutex? _authCallbackMutex;
    private CancellationTokenSource? _authCallbackCancellation;
    private MainWindow? _mainWindow;
    private Uri? _queuedAuthCallback;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Uri? startupAuthCallback = null;
        if (AuthCallbackProtocol.TryGetCallback(e.Args, out var callbackUri))
        {
            if (await AuthCallbackProtocol.TryForwardToPrimaryAsync(callbackUri))
            {
                Shutdown();
                return;
            }
            startupAuthCallback = callbackUri;
        }

        try
        {
            AuthCallbackProtocol.RegisterUriScheme();
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException
            or InvalidOperationException)
        {
            MessageBox.Show(
                $"Не удалось зарегистрировать обработчик ссылок входа:\n{exception.Message}",
                "AHK Manager",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
            return;
        }

        _authCallbackMutex = AuthCallbackProtocol.TryAcquirePrimaryInstance();
        if (_authCallbackMutex is null)
        {
            if (startupAuthCallback is not null)
            {
                MessageBox.Show(
                    "Не удалось передать ссылку входа уже запущенному AHK Manager. Оставь приложение открытым и открой ссылку из письма ещё раз.",
                    "AHK Manager",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            Shutdown();
            return;
        }

        _authCallbackCancellation = new CancellationTokenSource();
        AuthCallbackProtocol.StartListener(
            QueueAuthCallback,
            exception => Dispatcher.BeginInvoke(new Action(() => AppNotificationService.Show(
                $"{UiPreferences.Get("AdminEmailOtpFailed")}\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("AdminEmailOtpTitle")))),
            _authCallbackCancellation.Token);

        var splash = new SplashWindow();
        MainWindow = splash;
        splash.Show();
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Render);

        splash.SetProgress(25, "Завантажуємо налаштування…");
        var startupReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnStartupProgress(double percent, string status)
        {
            splash.SetProgress(percent, status);
            if (percent >= 100)
            {
                startupReady.TrySetResult(true);
            }
        }
        AHKManager.MainWindow.StartupProgressChanged += OnStartupProgress;

        try
        {
            var mainWindow = new MainWindow();
            _mainWindow = mainWindow;
            MainWindow = mainWindow;
            mainWindow.Show();
            if (startupAuthCallback is not null)
            {
                QueueAuthCallback(startupAuthCallback);
            }

            if (_queuedAuthCallback is not null)
            {
                var queuedAuthCallback = _queuedAuthCallback;
                _queuedAuthCallback = null;
                QueueAuthCallback(queuedAuthCallback);
            }

            await Task.WhenAny(startupReady.Task, Task.Delay(2500));
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            splash.Close();
            AHKManager.MainWindow.StartupProgressChanged -= OnStartupProgress;
        }
        catch (Exception exception)
        {
            try
            {
                var logDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AHK Manager");
                Directory.CreateDirectory(logDirectory);
                File.WriteAllText(
                    Path.Combine(logDirectory, "startup-crash.log"),
                    $"{DateTimeOffset.Now:O}\n{exception}\n");
            }
            catch
            {
                // Crash logging must never replace the original startup error.
            }

            splash.SetProgress(100, "Не вдалося запустити застосунок");
            MessageBox.Show(
                splash,
                exception.Message,
                "AHK Manager",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _authCallbackCancellation?.Cancel();
        _authCallbackCancellation?.Dispose();
        if (_authCallbackMutex is not null)
        {
            _authCallbackMutex.ReleaseMutex();
            _authCallbackMutex.Dispose();
        }

        base.OnExit(e);
    }

    private void QueueAuthCallback(Uri callbackUri)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_mainWindow is null)
            {
                _queuedAuthCallback = callbackUri;
                return;
            }

            _ = _mainWindow.HandleAdminMagicLinkAsync(callbackUri);
        }));
    }
}
