using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Microsoft.Win32;

namespace AHKManager;

public partial class SettingsView : UserControl
{
    public event Action<string>? ScriptsFolderChangeRequested;
    public event Action? BackRequested;
    public event Action<string, string>? PreferencesChanged;
    public event Action<bool>? UpdateSettingsChanged;
    public event Action<bool>? RunScriptsAsAdministratorChanged;
    private bool _isSettingPreferences;
    private bool _isSettingRunScriptsAsAdministrator;

    public SettingsView()
    {
        InitializeComponent();
        ApplicationFolderBox.Text = Path.GetFullPath(AppContext.BaseDirectory);
        RefreshLocalizedState();
    }

    public void SetScriptsFolder(string folder)
    {
        ScriptsFolderBox.Text = Path.GetFullPath(folder);
    }

    public void SetPreferences(string language, string theme)
    {
        _isSettingPreferences = true;
        try
        {
            LanguageBox.SelectedValue = language;
            ThemeBox.SelectedValue = theme;
            RefreshLocalizedState();
        }
        finally
        {
            _isSettingPreferences = false;
        }
    }

    public void SetUpdateSettings(bool checksEnabled)
    {
        UpdateChecksBox.IsChecked = checksEnabled;
    }

    public void SetRunScriptsAsAdministrator(bool enabled)
    {
        _isSettingRunScriptsAsAdministrator = true;
        try
        {
            RunScriptsAsAdministratorBox.IsChecked = enabled;
        }
        finally
        {
            _isSettingRunScriptsAsAdministrator = false;
        }
    }

    public void RefreshLocalizedState()
    {
        var applicationVersion = typeof(SettingsView).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()
            ?.InformationalVersion
            ?? AutoHotkeyService.GetApplicationVersion()
            ?? UiPreferences.Get("Unknown");
        AppVersionText.Text = $"{UiPreferences.Get("InstalledVersion")} {applicationVersion}";
        RefreshInstallationLabels();
        RuntimeStatusText.Text = UiPreferences.Get("Ready");
    }

    private void PreferenceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSettingPreferences
            || LanguageBox.SelectedItem is not ComboBoxItem languageItem
            || ThemeBox.SelectedItem is not ComboBoxItem themeItem)
        {
            return;
        }

        var language = languageItem.Tag?.ToString();
        var theme = themeItem.Tag?.ToString();
        if (!string.IsNullOrWhiteSpace(language) && !string.IsNullOrWhiteSpace(theme))
        {
            PreferencesChanged?.Invoke(language, theme);
        }
    }

    private void UpdatePreferenceChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized)
        {
            return;
        }

        UpdateSettingsChanged?.Invoke(UpdateChecksBox.IsChecked == true);
    }

    private void RunScriptsAsAdministratorPreferenceChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _isSettingRunScriptsAsAdministrator)
        {
            return;
        }

        RunScriptsAsAdministratorChanged?.Invoke(RunScriptsAsAdministratorBox.IsChecked == true);
    }

    private async void CheckAppUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.IsEnabled = false;
        AppUpdateStatusText.Text = UiPreferences.Get("AppUpdateChecking");
        try
        {
            var update = await AppUpdateService.CheckAsync(AppSettings.DefaultUpdateManifestUrl);
            if (update is null)
            {
                AppUpdateStatusText.Text = UiPreferences.Get("AppUpdateCurrent");
                AppNotificationService.Show(
                    UiPreferences.Get("AppUpdateCurrent"),
                    NotificationLevel.Information,
                    UiPreferences.Get("AppUpdates"));
                return;
            }

            var message = string.Format(
                CultureInfo.InvariantCulture,
                UiPreferences.Get("AppUpdateAvailable"),
                update.Version,
                update.Notes);
            if (AppDialogService.Confirm(
                    Window.GetWindow(this),
                    UiPreferences.Get("AppUpdateTitle"),
                    message,
                    allowCancel: true) != AppDialogChoice.Yes)
            {
                AppUpdateStatusText.Text = UiPreferences.Get("AppUpdateDeferred");
                return;
            }

            AppUpdateStatusText.Text = UiPreferences.Get("AppUpdateDownloading");
            var progress = new Progress<double>(value =>
            {
                AppUpdateStatusText.Text = $"{UiPreferences.Get("AppUpdateDownloading")} {value:0}%";
            });
            var installerPath = await AppUpdateService.DownloadVerifiedInstallerAsync(update, progress);
            AppUpdateStatusText.Text = UiPreferences.Get("AppUpdateVerified");
            Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
        }
        catch (Exception exception) when (
            exception is HttpRequestException
            or TaskCanceledException
            or InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception
            or System.Security.SecurityException
            or ArgumentException
            or JsonException)
        {
            AppUpdateStatusText.Text = $"{UiPreferences.Get("AppUpdateCheckFailed")}\n{exception.Message}";
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void LatestReleaseHyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception
            or InvalidOperationException
            or System.Security.SecurityException)
        {
            ShowError(UiPreferences.Get("AppUpdateLinkFailed"), exception);
        }

        e.Handled = true;
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();

    private void ChooseFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = UiPreferences.Get("FolderDialogTitle"),
            InitialDirectory = Directory.Exists(ScriptsFolderBox.Text)
                ? ScriptsFolderBox.Text
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Multiselect = false
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            ScriptsFolderBox.Text = dialog.FolderName;
        }
    }

    private void ApplyFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ScriptsFolderChangeRequested?.Invoke(Path.GetFullPath(ScriptsFolderBox.Text));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            ShowError(UiPreferences.Get("InvalidFolder"), exception);
        }
    }

    private void OpenApplicationFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(ApplicationFolderBox.Text) { UseShellExecute = true });
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception)
        {
            ShowError(UiPreferences.Get("OpenFolderError"), exception);
        }
    }

    private async void CheckVersionsButton_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.IsEnabled = false;
        RuntimeStatusText.Text = UiPreferences.Get("CheckSources");

        try
        {
            var status = await AutoHotkeyService.CheckAsync();
            V1StatusText.Text = FormatStatus(status.V1Installations, status.LatestV1);
            V2StatusText.Text = FormatStatus(status.V2Installations, status.LatestV2);
            RuntimeStatusText.Text = $"{UiPreferences.Get("CheckedAt")} {DateTime.Now:HH:mm}. {UiPreferences.Get("SourceSuffix")}";
        }
        catch (Exception exception) when (IsExpectedExternalFailure(exception))
        {
            RuntimeStatusText.Text = UiPreferences.Get("CheckFailed");
            ShowError(UiPreferences.Get("CheckError"), exception);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async void InstallV1Button_Click(object sender, RoutedEventArgs e) => await InstallVersionAsync(1);

    private async void InstallV2Button_Click(object sender, RoutedEventArgs e) => await InstallVersionAsync(2);

    private async Task InstallVersionAsync(int majorVersion)
    {
        var versionLabel = $"AutoHotkey v{majorVersion}";
        var result = AppDialogService.Confirm(
            Window.GetWindow(this),
            UiPreferences.Get("ConfirmInstallTitle"),
            $"{UiPreferences.Get("ConfirmInstall")} {versionLabel}?\n\n"
            + UiPreferences.Get("InstallerConfirmation"));
        if (result != AppDialogChoice.Yes)
        {
            return;
        }

        SetInstallButtonsEnabled(false);
        try
        {
            var progress = new Progress<string>(message => RuntimeStatusText.Text = message);
            await AutoHotkeyService.InstallLatestAsync(majorVersion, progress);
            RefreshInstallationLabels();
        }
        catch (Exception exception) when (IsExpectedExternalFailure(exception))
        {
            RuntimeStatusText.Text = UiPreferences.Get("InstallFailed");
            ShowError($"{UiPreferences.Get("InstallError")} {versionLabel}.", exception);
        }
        finally
        {
            SetInstallButtonsEnabled(true);
        }
    }

    private void RefreshInstallationLabels()
    {
        try
        {
            V1StatusText.Text = FormatInstalled(AutoHotkeyService.FindInstallations(1));
            V2StatusText.Text = FormatInstalled(AutoHotkeyService.FindInstallations(2));
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or SecurityException
            or System.ComponentModel.Win32Exception)
        {
            V1StatusText.Text = UiPreferences.Get("InstallReadError");
            V2StatusText.Text = UiPreferences.Get("InstallReadError");
            RuntimeStatusText.Text = exception.Message;
        }
    }

    private void SetInstallButtonsEnabled(bool enabled)
    {
        InstallV1Button.IsEnabled = enabled;
        InstallV2Button.IsEnabled = enabled;
    }

    private static string FormatStatus(IReadOnlyList<AutoHotkeyInstallation> installations, string? latestVersion)
    {
        var installedText = installations.Count == 0
            ? UiPreferences.Get("InstalledNotFound")
            : string.Join(", ", installations.Select(installation => $"{installation.Version} ({installation.Path})"));
        return $"{UiPreferences.Get("InstalledVersion")} {installedText} · {UiPreferences.Get("Latest")}: {latestVersion ?? UiPreferences.Get("NotChecked")}";
    }

    private static string FormatInstalled(IReadOnlyList<AutoHotkeyInstallation> installations)
    {
        return installations.Count == 0
            ? UiPreferences.Get("InstalledNotFound")
            : string.Join(Environment.NewLine, installations.Select(installation =>
                $"{installation.Version} · {installation.Path}"));
    }

    private static bool IsExpectedExternalFailure(Exception exception)
    {
        return exception is HttpRequestException
            or TaskCanceledException
            or InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or SecurityException
            or JsonException
            or System.ComponentModel.Win32Exception
            or ArgumentException
            or NotSupportedException;
    }

    private void ShowError(string message, Exception exception)
    {
        AppNotificationService.Show(
            $"{message}\n\n{exception.Message}",
            NotificationLevel.Error,
            UiPreferences.Get("AhkSettingsErrorTitle"));
    }
}
