using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AHKManager;

public partial class MainWindow : Window
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;

    public static event Action<double, string>? StartupProgressChanged;
    private AppSettings _settings = new();
    private ScriptLibraryService _library = new(new AppSettings().ScriptsFolder);
    private readonly ObservableCollection<ScriptEntry> _entries = [];
    private readonly Dictionary<Guid, Process> _runningScripts = [];
    private ICollectionView? _entriesView;
    private ScriptEntry? _currentEntry;
    private ScriptEntry? _contextEntry;
    private bool _isLoading;
    private bool _isDirty;
    private readonly DispatcherTimer _notificationTimer = new()
    {
        Interval = TimeSpan.FromSeconds(6)
    };

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            StartupProgressChanged?.Invoke(88, UiPreferences.Get("SplashLoadingStore"));
            await StorePage.RestoreSavedSessionAsync(
                _settings.SupabaseSessionProjectUrl,
                _settings.SupabaseRefreshToken);
            await StorePage.RefreshCatalogAsync();
            StartupProgressChanged?.Invoke(100, UiPreferences.Get("SplashReady"));
        };
        FitWindowToWorkArea();
        AppNotificationService.NotificationRequested += OnNotificationRequested;
        _notificationTimer.Tick += (_, _) => DismissNotification();
        Closed += (_, _) =>
        {
            _notificationTimer.Stop();
            AppNotificationService.NotificationRequested -= OnNotificationRequested;
        };
        SettingsPage.ScriptsFolderChangeRequested += ApplyScriptsFolderChange;
        SettingsPage.BackRequested += ShowLibraryPage;
        SettingsPage.PreferencesChanged += ApplyPreferences;
        SettingsPage.UpdateSettingsChanged += ApplyUpdateSettings;
        SettingsPage.RunScriptsAsAdministratorChanged += ApplyRunScriptsAsAdministrator;
        StorePage.AuthSessionChanged += SaveStoreSession;
        StorePage.AccountStateChanged += (profile, avatarUri) =>
        {
            StoreProfileNavButton.Visibility = profile is null ? Visibility.Collapsed : Visibility.Visible;
            StoreProfileNameText.Text = profile?.Username ?? UiPreferences.Get("MyProfile");
            StoreProfileAvatarText.Text = string.IsNullOrWhiteSpace(profile?.Username)
                ? string.Empty
                : profile.Username[..1].ToUpper(CultureInfo.CurrentCulture);

            if (avatarUri is null)
            {
                StoreProfileAvatarEllipse.Fill = (Brush)FindResource("Theme.Accent");
            }
            else
            {
                StoreProfileAvatarEllipse.Fill = new ImageBrush(new BitmapImage(avatarUri))
                {
                    Stretch = System.Windows.Media.Stretch.UniformToFill
                };
                StoreProfileAvatarText.Text = string.Empty;
            }
        };
        StorePage.BackRequested += ShowLibraryPage;
        StorePage.InstallRequested += InstallStoreProduct;
        TemplateBuilderPage.ScriptCreated += SaveTemplateScript;

        var libraryFolderRecovered = false;
        try
        {
            _settings = AppSettings.Load();
            UiPreferences.Apply(_settings.Language, _settings.Theme);
            StartupProgressChanged?.Invoke(35, UiPreferences.Get("SplashLoadingSettings"));
            TemplateBuilderPage.RefreshLocalizedState();
            SettingsPage.SetScriptsFolder(_settings.ScriptsFolder);
            SettingsPage.SetPreferences(_settings.Language, _settings.Theme);
            SettingsPage.SetUpdateSettings(_settings.UpdateChecksEnabled);
            SettingsPage.SetRunScriptsAsAdministrator(_settings.RunScriptsAsAdministrator);
            if (_settings.UpdateChecksEnabled)
            {
                _ = CheckAppUpdateSilentlyAsync();
            }
            StorePage.SetConnection(_settings.SupabaseProjectUrl, _settings.SupabasePublishableKey);
            StorePage.RefreshLocalizedState();
            _library = new ScriptLibraryService(_settings.ScriptsFolder);
            libraryFolderRecovered = RecoverLibraryFolderIfNotWritable();
            LoadLibraryEntries();
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or JsonException
            or CryptographicException
            or FormatException
            or ArgumentException)
        {
            AppDialogService.Alert(
                null,
                UiPreferences.Get("LibraryErrorTitle"),
                $"{UiPreferences.Get("LibraryError")}\n\n{exception.Message}");
            Application.Current.Shutdown();
            return;
        }

        StartupProgressChanged?.Invoke(60, UiPreferences.Get("SplashLoadingLibrary"));

        _entriesView = CollectionViewSource.GetDefaultView(_entries);
        _entriesView.Filter = FilterEntry;
        ScriptList.ItemsSource = _entriesView;
        UpdateLibrarySummary();
        SetEditorEnabled(false);

        if (libraryFolderRecovered)
        {
            AppNotificationService.Show(
                string.Format(
                    CultureInfo.CurrentCulture,
                    UiPreferences.Get("LibraryMovedToWritableFolder"),
                    _library.LibraryPath),
                NotificationLevel.Warning,
                UiPreferences.Get("SettingsErrorTitle"));
        }

        if (_entries.Count > 0)
        {
            ScriptList.SelectedIndex = 0;
        }

        if (_library.RecoveredIncompleteEntries)
        {
            AppNotificationService.Show(
                UiPreferences.Get("LibraryRecovered"),
                NotificationLevel.Information,
                UiPreferences.Get("LibraryRecoveredTitle"));
        }

        if (_library.InitializedIntegrityMetadataCount > 0)
        {
            AppNotificationService.Show(
                string.Format(
                    CultureInfo.CurrentCulture,
                    UiPreferences.Get("LibraryIntegrityInitialized"),
                    _library.InitializedIntegrityMetadataCount),
                NotificationLevel.Warning,
                UiPreferences.Get("LibraryIntegrityInitializedTitle"));
        }
    }

    public Task HandleAdminMagicLinkAsync(Uri callbackUri)
    {
        return StorePage.HandleAdminMagicLinkAsync(callbackUri);
    }

    private void NewButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmUnsavedChanges())
        {
            return;
        }

        SearchBox.Clear();
        var entry = new ScriptEntry
        {
            Name = UiPreferences.Get("NewScript"),
            Version = "AutoHotkey v2"
        };
        _entries.Add(entry);
        _entriesView?.Refresh();
        ScriptList.SelectedItem = entry;
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmUnsavedChanges())
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = UiPreferences.Get("ImportTitle"),
            Filter = $"{UiPreferences.Get("AhkFilter")}|*.ahk",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var entry = _library.ImportFile(dialog.FileName, _entries);
            _entries.Add(entry);
            SearchBox.Clear();
            _entriesView?.Refresh();
            ScriptList.SelectedItem = entry;
            StatusText.Text = UiPreferences.Get("ImportSuccess");
            UpdateLibrarySummary();
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or System.Security.SecurityException
            or ArgumentException
            or NotSupportedException)
        {
            AppNotificationService.Show(
                $"{UiPreferences.Get("ImportError")}\n\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("ImportErrorTitle"));
        }
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentEntry is null)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = UiPreferences.Get("ExportTitle"),
            Filter = $"{UiPreferences.Get("AhkFilter")}|*.ahk",
            FileName = $"{MakeSafeFileName(NameBox.Text)}.ahk",
            AddExtension = true,
            DefaultExt = ".ahk",
            OverwritePrompt = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, CodeBox.Text, new UTF8Encoding(false));
            StatusText.Text = UiPreferences.Get("ExportSuccess");
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException)
        {
            AppNotificationService.Show(
                $"{UiPreferences.Get("ExportError")}\n\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("ExportErrorTitle"));
        }
    }

    private async void RunButton_Click(object sender, RoutedEventArgs e) =>
        await RunCurrentScriptAsync();

    private async Task RunCurrentScriptAsync()
    {
        if (_currentEntry is null)
        {
            return;
        }

        if (TryGetRunningScript(_currentEntry.Id, out var runningProcess))
        {
            StopScript(runningProcess!);
            return;
        }

        if ((_isDirty || string.IsNullOrWhiteSpace(_currentEntry.FileName))
            && !SaveCurrentEntry())
        {
            return;
        }

        var entry = _currentEntry;
        if (entry is null || string.IsNullOrWhiteSpace(entry.FileName))
        {
            return;
        }

        var majorVersion = entry.Version == "AutoHotkey v1" ? 1 : 2;
        IReadOnlyList<AutoHotkeyInstallation> installations;
        try
        {
            installations = AutoHotkeyService.FindInstallations(majorVersion);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException
            or System.ComponentModel.Win32Exception)
        {
            ShowRunError(exception);
            return;
        }

        var installation = installations
            .Select(candidate => new
            {
                Installation = candidate,
                ParsedVersion = Version.TryParse(candidate.Version, out var parsedVersion)
                    ? parsedVersion
                    : new Version(0, 0)
            })
            .OrderByDescending(candidate => candidate.ParsedVersion)
            .Select(candidate => candidate.Installation)
            .FirstOrDefault();
        if (installation is null)
        {
            var installPrompt = string.Format(
                CultureInfo.CurrentCulture,
                UiPreferences.Get("RunInstallAutoHotkeyPrompt"),
                majorVersion);
            if (AppDialogService.Confirm(
                    this,
                    UiPreferences.Get("RunScript"),
                    installPrompt) != AppDialogChoice.Yes)
            {
                AppNotificationService.Show(
                    string.Format(CultureInfo.CurrentCulture, UiPreferences.Get("RunRequiresAutoHotkey"), majorVersion),
                    NotificationLevel.Warning,
                    UiPreferences.Get("RunScript"));
                return;
            }

            try
            {
                StatusText.Text = string.Format(
                    CultureInfo.CurrentCulture,
                    UiPreferences.Get("RunInstallingAutoHotkey"),
                    majorVersion);
                var progress = new Progress<string>(message => StatusText.Text = message);
                await AutoHotkeyService.InstallLatestAsync(majorVersion, progress);
                installation = AutoHotkeyService.FindInstallations(majorVersion)
                    .OrderByDescending(candidate =>
                        Version.TryParse(candidate.Version, out var parsedVersion)
                            ? parsedVersion
                            : new Version(0, 0))
                    .FirstOrDefault();
                if (installation is null)
                {
                    throw new InvalidOperationException(
                        string.Format(
                            CultureInfo.CurrentCulture,
                            UiPreferences.Get("RunRequiresAutoHotkey"),
                            majorVersion));
                }
            }
            catch (Exception exception) when (
                exception is IOException
                or UnauthorizedAccessException
                or System.Security.SecurityException
                or System.ComponentModel.Win32Exception
                or HttpRequestException
                or TaskCanceledException
                or InvalidDataException
                or CryptographicException
                or InvalidOperationException)
            {
                ShowRunError(exception);
                return;
            }
        }

        var safetyWarning = _settings.RunScriptsAsAdministrator
            ? UiPreferences.Get(entry.StoreProductId.HasValue
                ? "RunStoreScriptAdminWarning"
                : "RunAdminScriptWarning")
            : UiPreferences.Get(entry.StoreProductId.HasValue
                ? "RunStoreScriptWarning"
                : "RunScriptWarning");
        var confirmation = string.Format(
            CultureInfo.CurrentCulture,
            UiPreferences.Get("ConfirmRunScript"),
            entry.Name,
            entry.Version,
            safetyWarning);
        if (AppDialogService.Confirm(
                this,
                UiPreferences.Get("RunScript"),
                confirmation) != AppDialogChoice.Yes)
        {
            return;
        }

        try
        {
            var verifiedScript = _library.OpenVerifiedScript(entry);
            var scriptPath = Path.GetFullPath(Path.Combine(_library.LibraryPath, entry.FileName));
            var runAsAdministrator = _settings.RunScriptsAsAdministrator;
            var startInfo = new ProcessStartInfo
            {
                FileName = installation.Path,
                WorkingDirectory = _library.LibraryPath,
                UseShellExecute = runAsAdministrator
            };
            if (runAsAdministrator)
            {
                startInfo.Verb = "runas";
                startInfo.Arguments = $"\"{scriptPath}\"";
            }
            else
            {
                startInfo.ArgumentList.Add(scriptPath);
            }

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.Exited += (_, _) =>
            {
                verifiedScript.Dispose();
                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                {
                    process.Dispose();
                    return;
                }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_runningScripts.TryGetValue(entry.Id, out var currentProcess)
                        && ReferenceEquals(currentProcess, process))
                    {
                        _runningScripts.Remove(entry.Id);
                    }

                    process.Dispose();
                    if (_currentEntry?.Id == entry.Id)
                    {
                        UpdateRunButtonState();
                    }
                }));
            };
            try
            {
                if (!process.Start())
                {
                    throw new InvalidOperationException(UiPreferences.Get("RunStartFailed"));
                }
            }
            catch
            {
                verifiedScript.Dispose();
                process.Dispose();
                throw;
            }

            _runningScripts[entry.Id] = process;
            UpdateRunButtonState();
            StatusText.Text = UiPreferences.Get("RunStarted");
        }
        catch (System.ComponentModel.Win32Exception exception) when (
            _settings.RunScriptsAsAdministrator
            && exception.NativeErrorCode == 1223)
        {
            AppNotificationService.Show(
                UiPreferences.Get("RunElevationCancelled"),
                NotificationLevel.Information,
                UiPreferences.Get("RunScript"));
        }
        catch (Exception exception) when (
            exception is IOException
            or InvalidDataException
            or UnauthorizedAccessException
            or System.Security.SecurityException
            or System.ComponentModel.Win32Exception
            or ArgumentException
            or InvalidOperationException)
        {
            ShowRunError(exception);
        }
    }

    private bool TryGetRunningScript(Guid entryId, out Process? process)
    {
        if (!_runningScripts.TryGetValue(entryId, out process))
        {
            return false;
        }

        if (!process.HasExited)
        {
            return true;
        }

        _runningScripts.Remove(entryId);
        process = null;
        return false;
    }

    private void StopScript(Process process)
    {
        try
        {
            process.Kill();
            StatusText.Text = UiPreferences.Get("RunStopped");
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
            or System.ComponentModel.Win32Exception
            or NotSupportedException)
        {
            ShowRunError(exception);
        }
    }

    private void UpdateRunButtonState()
    {
        var isRunning = _currentEntry is not null
            && TryGetRunningScript(_currentEntry.Id, out _);
        RunButton.Content = UiPreferences.Get(isRunning ? "StopScript" : "RunScript");
        RunButton.IsEnabled = _currentEntry is not null;
    }

    private void ShowRunError(Exception exception)
    {
        AppNotificationService.Show(
            $"{UiPreferences.Get("RunFailed")}\n\n{exception.Message}",
            NotificationLevel.Error,
            UiPreferences.Get("RunScript"));
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e) => SaveCurrentEntry();

    private void DeleteScriptButton_Click(object sender, RoutedEventArgs e)
    {
        var entry = _currentEntry;
        if (entry is null || !ConfirmUnsavedChanges())
        {
            return;
        }

        if (AppDialogService.Confirm(
                this,
                UiPreferences.Get("DeleteScriptTitle"),
                string.Format(CultureInfo.CurrentCulture, UiPreferences.Get("DeleteScriptConfirm"), entry.Name))
            != AppDialogChoice.Yes)
        {
            return;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(entry.FileName))
            {
                _library.DeleteEntry(entry, _entries);
            }

            _isLoading = true;
            _entries.Remove(entry);
            _entriesView?.Refresh();
            ScriptList.SelectedItem = null;
            _isLoading = false;
            LoadEntry(null);
            if (_entries.Count > 0)
            {
                ScriptList.SelectedIndex = 0;
            }

            UpdateLibrarySummary();
            AppNotificationService.Show(
                UiPreferences.Get("DeleteScriptSuccess"),
                NotificationLevel.Success,
                UiPreferences.Get("DeleteScriptTitle"));
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or System.Security.SecurityException)
        {
            _isLoading = false;
            AppNotificationService.Show(
                $"{UiPreferences.Get("DeleteScriptFailed")}\n\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("DeleteScriptTitle"));
        }
    }

    private void ScriptList_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var item = ItemsControl.ContainerFromElement(
            ScriptList,
            e.OriginalSource as DependencyObject) as ListBoxItem;
        _contextEntry = item?.DataContext as ScriptEntry;
    }

    private void OpenScriptLocationMenu_Click(object sender, RoutedEventArgs e)
    {
        var entry = _contextEntry;
        if (entry is null)
        {
            return;
        }

        try
        {
            if (string.IsNullOrWhiteSpace(entry.FileName))
            {
                throw new FileNotFoundException(UiPreferences.Get("RunScriptFileMissing"));
            }

            var filePath = Path.GetFullPath(Path.Combine(_library.LibraryPath, entry.FileName));
            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException(UiPreferences.Get("RunScriptFileMissing"), filePath);
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = true
            };
            startInfo.ArgumentList.Add($"/select,{filePath}");
            _ = Process.Start(startInfo)
                ?? throw new InvalidOperationException(UiPreferences.Get("OpenScriptLocationFailed"));
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception
            or ArgumentException
            or InvalidOperationException)
        {
            AppNotificationService.Show(
                $"{UiPreferences.Get("OpenScriptLocationFailed")}\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("MyScripts"));
        }
    }

    private void ScriptList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = _contextEntry is null;
    }

    private bool SelectContextEntry()
    {
        if (_contextEntry is null)
        {
            return false;
        }

        ScriptList.SelectedItem = _contextEntry;
        return ReferenceEquals(_currentEntry, _contextEntry);
    }

    private async void RunScriptMenu_Click(object sender, RoutedEventArgs e)
    {
        if (SelectContextEntry())
        {
            await RunCurrentScriptAsync();
        }
    }

    private void DeleteScriptMenu_Click(object sender, RoutedEventArgs e)
    {
        if (SelectContextEntry())
        {
            DeleteScriptButton_Click(sender, e);
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        ShowSettingsPage();
    }

    private void TemplatesButton_Click(object sender, RoutedEventArgs e) => ShowTemplateBuilderPage();

    private void ShowTemplateBuilderPage()
    {
        StorePage.SetPresenceActivity("templates");
        LibraryPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Collapsed;
        StorePage.Visibility = Visibility.Collapsed;
        TemplateBuilderPage.Visibility = Visibility.Visible;
        AnimatePage(TemplateBuilderPage);
        LibraryNavButton.Background = Brushes.Transparent;
        StoreNavButton.Background = Brushes.Transparent;
        SettingsNavButton.Background = Brushes.Transparent;
        TemplatesNavButton.SetResourceReference(Button.BackgroundProperty, "Theme.Hover");
    }

    private void SaveTemplateScript(string name, string code)
    {
        var entry = new ScriptEntry
        {
            Name = name,
            Description = UiPreferences.Get("TemplateScriptDescription"),
            Version = "AutoHotkey v2"
        };

        try
        {
            _library.SaveEntry(entry, code, _entries);
            _entries.Add(entry);
            _entriesView?.Refresh();
            SearchBox.Clear();
            ShowLibraryPage();
            ScriptList.SelectedItem = entry;
            UpdateLibrarySummary();
            AppNotificationService.Show(
                UiPreferences.Get("TemplateScriptSaved"),
                NotificationLevel.Success,
                UiPreferences.Get("Templates"));
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or ArgumentException)
        {
            AppNotificationService.Show(
                $"{UiPreferences.Get("TemplateScriptSaveFailed")}\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("Templates"));
        }
    }

    private async void StoreProfileButton_Click(object sender, RoutedEventArgs e)
    {
        await ShowStorePageAsync();
        await StorePage.OpenMyProfileAsync();
    }

    private void LibraryButton_Click(object sender, RoutedEventArgs e) => ShowLibraryPage();

    private async void StoreButton_Click(object sender, RoutedEventArgs e) => await ShowStorePageAsync();

    private async Task CheckAppUpdateSilentlyAsync()
    {
        try
        {
            var update = await AppUpdateService.CheckAsync(AppSettings.DefaultUpdateManifestUrl);
            if (update is not null)
            {
                AppNotificationService.Show(
                    string.Format(
                        CultureInfo.CurrentCulture,
                        UiPreferences.Get("AppUpdateAvailableNotification"),
                        update.Version),
                    NotificationLevel.Information,
                    UiPreferences.Get("AppUpdates"));
            }
        }
        catch (Exception exception) when (
            exception is HttpRequestException
            or TaskCanceledException
            or InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException
            or ArgumentException
            or JsonException)
        {
            // Silent startup checks must not block normal application use.
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        MaximizeButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        MaximizeButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
        WindowFrame.Visibility = WindowState == WindowState.Maximized
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source?.AddHook(HandleGetMinMaxInfo);
    }

    private static IntPtr HandleGetMinMaxInfo(
        IntPtr hwnd,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message != WmGetMinMaxInfo)
        {
            return IntPtr.Zero;
        }

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var monitorInfo = new MonitorInfo
        {
            Size = Marshal.SizeOf<MonitorInfo>()
        };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return IntPtr.Zero;
        }

        var minMaxInfo = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        minMaxInfo.MaxPosition.X = monitorInfo.WorkArea.Left - monitorInfo.Monitor.Left;
        minMaxInfo.MaxPosition.Y = monitorInfo.WorkArea.Top - monitorInfo.Monitor.Top;
        minMaxInfo.MaxSize.X = monitorInfo.WorkArea.Right - monitorInfo.WorkArea.Left;
        minMaxInfo.MaxSize.Y = monitorInfo.WorkArea.Bottom - monitorInfo.WorkArea.Top;
        Marshal.StructureToPtr(minMaxInfo, lParam, fDeleteOld: false);
        handled = true;
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect WorkArea;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private void FitWindowToWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        var maxWidth = Math.Max(1, workArea.Width - 32);
        var maxHeight = Math.Max(1, workArea.Height - 32);

        MinWidth = Math.Min(MinWidth, maxWidth);
        MinHeight = Math.Min(MinHeight, maxHeight);
        Width = Math.Min(Width, maxWidth);
        Height = Math.Min(Height, maxHeight);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private static void AnimatePage(UIElement page)
    {
        page.Opacity = 0;
        page.BeginAnimation(
            UIElement.OpacityProperty,
            new System.Windows.Media.Animation.DoubleAnimation(
                0,
                1,
                TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new System.Windows.Media.Animation.QuadraticEase
                {
                    EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
                }
            });
    }

    private void ShortcutMapButton_Click(object sender, RoutedEventArgs e)
    {
        ShortcutMapOverlay.Visibility = ShortcutMapOverlay.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void ShortcutMapCloseButton_Click(object sender, RoutedEventArgs e) =>
        ShortcutMapOverlay.Visibility = Visibility.Collapsed;

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.D1:
                ShowLibraryPage();
                e.Handled = true;
                break;
            case Key.D2:
                _ = ShowStorePageAsync();
                e.Handled = true;
                break;
            case Key.D3:
                ShowTemplateBuilderPage();
                e.Handled = true;
                break;
            case Key.D4:
                ShowSettingsPage();
                e.Handled = true;
                break;
            case Key.H:
                ShortcutMapButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
        }
    }

    private void ShowSettingsPage()
    {
        StorePage.SetPresenceActivity("settings");
        SettingsPage.SetScriptsFolder(_settings.ScriptsFolder);
        LibraryPage.Visibility = Visibility.Collapsed;
        StorePage.Visibility = Visibility.Collapsed;
        TemplateBuilderPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Visible;
        AnimatePage(SettingsPage);
        LibraryNavButton.Background = Brushes.Transparent;
        StoreNavButton.Background = Brushes.Transparent;
        TemplatesNavButton.Background = Brushes.Transparent;
        SettingsNavButton.SetResourceReference(Button.BackgroundProperty, "Theme.Hover");
    }

    private async Task ShowStorePageAsync()
    {
        StorePage.SetPresenceActivity("store");
        LibraryPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Collapsed;
        TemplateBuilderPage.Visibility = Visibility.Collapsed;
        StorePage.Visibility = Visibility.Visible;
        AnimatePage(StorePage);
        StorePage.SetConnection(_settings.SupabaseProjectUrl, _settings.SupabasePublishableKey);
        StorePage.RefreshLocalizedState();
        LibraryNavButton.Background = Brushes.Transparent;
        SettingsNavButton.Background = Brushes.Transparent;
        TemplatesNavButton.Background = Brushes.Transparent;
        StoreNavButton.SetResourceReference(Button.BackgroundProperty, "Theme.Hover");
        await StorePage.RefreshCatalogAsync();
    }

    private async void CheckStoreScriptUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        var installedEntries = _entries
            .Where(entry => entry.StoreProductId.HasValue)
            .ToArray();
        if (installedEntries.Length == 0)
        {
            AppNotificationService.Show(
                UiPreferences.Get("StoreScriptUpdatesNoInstalled"),
                NotificationLevel.Information,
                UiPreferences.Get("CheckStoreScriptUpdates"));
            return;
        }

        if (string.IsNullOrWhiteSpace(_settings.SupabaseProjectUrl)
            || string.IsNullOrWhiteSpace(_settings.SupabasePublishableKey))
        {
            AppNotificationService.Show(
                UiPreferences.Get("StoreScriptUpdatesNotConfigured"),
                NotificationLevel.Warning,
                UiPreferences.Get("CheckStoreScriptUpdates"));
            return;
        }

        CheckStoreScriptUpdatesButton.IsEnabled = false;
        StatusText.Text = UiPreferences.Get("StoreScriptUpdatesChecking");
        var updatedCount = 0;
        try
        {
            var store = new SupabaseStoreService(
                _settings.SupabaseProjectUrl,
                _settings.SupabasePublishableKey);
            var productsById = new Dictionary<Guid, StoreProduct>();
            var productIds = installedEntries
                .Select(entry => entry.StoreProductId.GetValueOrDefault())
                .Distinct()
                .ToArray();
            var requestedProductIds = productIds.ToHashSet();

            foreach (var idBatch in productIds.Chunk(100))
            {
                var products = await store.LoadApprovedScriptsByIdsAsync(idBatch);
                foreach (var product in products)
                {
                    productsById[product.Id] = product;
                }
            }

            var currentInstalledEntries = _entries
                .Where(entry => entry.StoreProductId.HasValue
                    && requestedProductIds.Contains(entry.StoreProductId.Value))
                .ToArray();
            var unavailableCount = currentInstalledEntries.Count(entry =>
                !productsById.ContainsKey(entry.StoreProductId.GetValueOrDefault()));
            var remoteUpdates = new List<(
                ScriptEntry Entry,
                StoreProduct Product,
                string CodeHash)>();

            foreach (var entry in currentInstalledEntries)
            {
                if (!productsById.TryGetValue(entry.StoreProductId.GetValueOrDefault(), out var product))
                {
                    continue;
                }

                var codeHash = ScriptLibraryService.ComputeCodeSha256(product.Code);
                if (string.Equals(entry.StoreCodeSha256, codeHash, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                remoteUpdates.Add((entry, product, codeHash));
            }

            if (remoteUpdates.Count == 0)
            {
                var message = unavailableCount > 0
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        UiPreferences.Get("StoreScriptUpdatesUnavailable"),
                        unavailableCount)
                    : UiPreferences.Get("StoreScriptUpdatesNone");
                AppNotificationService.Show(
                    message,
                    NotificationLevel.Information,
                    UiPreferences.Get("CheckStoreScriptUpdates"));
                StatusText.Text = message;
                return;
            }

            if (!ConfirmUnsavedChanges())
            {
                StatusText.Text = UiPreferences.Get("StoreScriptUpdatesCanceled");
                return;
            }

            var updates = new List<(
                ScriptEntry Entry,
                StoreProduct Product,
                string CodeHash,
                bool HasLocalChanges,
                bool IsRunning)>();
            foreach (var remoteUpdate in remoteUpdates)
            {
                var localHash = ScriptLibraryService.ComputeCodeSha256(
                    _library.ReadCode(remoteUpdate.Entry));
                updates.Add((
                    remoteUpdate.Entry,
                    remoteUpdate.Product,
                    remoteUpdate.CodeHash,
                    !string.Equals(
                        remoteUpdate.Entry.StoreCodeSha256,
                        localHash,
                        StringComparison.OrdinalIgnoreCase),
                    TryGetRunningScript(remoteUpdate.Entry.Id, out _)));
            }

            var applicableUpdates = updates.Where(update => !update.IsRunning).ToArray();
            if (applicableUpdates.Length == 0)
            {
                var message = updates.Count > 0
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        UiPreferences.Get("StoreScriptUpdatesAllRunning"),
                        updates.Count)
                    : unavailableCount > 0
                        ? string.Format(
                            CultureInfo.CurrentCulture,
                            UiPreferences.Get("StoreScriptUpdatesUnavailable"),
                            unavailableCount)
                        : UiPreferences.Get("StoreScriptUpdatesNone");
                AppNotificationService.Show(
                    message,
                    updates.Count > 0 ? NotificationLevel.Warning : NotificationLevel.Information,
                    UiPreferences.Get("CheckStoreScriptUpdates"));
                StatusText.Text = message;
                return;
            }

            var updateNames = applicableUpdates
                .Take(8)
                .Select(update => update.Entry.Name
                    + (update.HasLocalChanges
                        ? $" {UiPreferences.Get("StoreScriptUpdatesLocalChanges")}"
                        : ""))
                .ToList();
            if (applicableUpdates.Length > updateNames.Count)
            {
                updateNames.Add(string.Format(
                    CultureInfo.CurrentCulture,
                    UiPreferences.Get("StoreScriptUpdatesMore"),
                    applicableUpdates.Length - updateNames.Count));
            }

            var runningCount = updates.Count - applicableUpdates.Length;
            var runningNote = runningCount > 0
                ? "\n" + string.Format(
                    CultureInfo.CurrentCulture,
                    UiPreferences.Get("StoreScriptUpdatesSkippedRunning"),
                    runningCount)
                : string.Empty;
            var confirmation = string.Format(
                CultureInfo.CurrentCulture,
                UiPreferences.Get("ConfirmStoreScriptUpdates"),
                applicableUpdates.Length,
                string.Join(Environment.NewLine, updateNames),
                runningNote);
            if (AppDialogService.Confirm(
                    this,
                    UiPreferences.Get("StoreScriptUpdatesFound"),
                    confirmation) != AppDialogChoice.Yes)
            {
                StatusText.Text = UiPreferences.Get("StoreScriptUpdatesCanceled");
                return;
            }

            var skippedWhileApplying = 0;
            foreach (var update in applicableUpdates)
            {
                if (TryGetRunningScript(update.Entry.Id, out _))
                {
                    skippedWhileApplying++;
                    continue;
                }

                var previousName = update.Entry.Name;
                var previousDescription = update.Entry.Description;
                var previousVersion = update.Entry.Version;
                var previousStoreHash = update.Entry.StoreCodeSha256;
                try
                {
                    update.Entry.Name = update.Product.Name;
                    update.Entry.Description = update.Product.Description;
                    update.Entry.Version = update.Product.VersionKey == "AhkV1"
                        ? "AutoHotkey v1"
                        : "AutoHotkey v2";
                    update.Entry.StoreCodeSha256 = update.CodeHash;
                    _library.SaveEntry(update.Entry, update.Product.Code, _entries);
                    updatedCount++;
                }
                catch
                {
                    update.Entry.Name = previousName;
                    update.Entry.Description = previousDescription;
                    update.Entry.Version = previousVersion;
                    update.Entry.StoreCodeSha256 = previousStoreHash;
                    throw;
                }
            }

            _entriesView?.Refresh();
            UpdateLibrarySummary();
            if (_currentEntry is not null
                && applicableUpdates.Any(update => update.Entry.Id == _currentEntry.Id)
                && updatedCount > 0)
            {
                LoadEntry(_currentEntry);
            }

            var totalSkipped = runningCount + skippedWhileApplying;
            var resultMessage = updatedCount > 0
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    UiPreferences.Get("StoreScriptUpdatesUpdated"),
                    updatedCount)
                : string.Format(
                    CultureInfo.CurrentCulture,
                    UiPreferences.Get("StoreScriptUpdatesAllRunning"),
                    totalSkipped);
            if (updatedCount > 0 && totalSkipped > 0)
            {
                resultMessage += "\n" + string.Format(
                    CultureInfo.CurrentCulture,
                    UiPreferences.Get("StoreScriptUpdatesSkippedRunning"),
                    totalSkipped);
            }
            if (unavailableCount > 0)
            {
                resultMessage += "\n" + string.Format(
                    CultureInfo.CurrentCulture,
                    UiPreferences.Get("StoreScriptUpdatesUnavailable"),
                    unavailableCount);
            }

            StatusText.Text = resultMessage;
            AppNotificationService.Show(
                resultMessage,
                updatedCount > 0 ? NotificationLevel.Success : NotificationLevel.Warning,
                UiPreferences.Get("CheckStoreScriptUpdates"));
        }
        catch (Exception exception) when (
            exception is HttpRequestException
            or TaskCanceledException
            or InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException
            or ArgumentException
            or NotSupportedException
            or JsonException)
        {
            var message = string.Format(
                CultureInfo.CurrentCulture,
                UiPreferences.Get("StoreScriptUpdatesFailed"),
                updatedCount,
                exception.Message);
            StatusText.Text = message;
            AppNotificationService.Show(
                message,
                NotificationLevel.Error,
                UiPreferences.Get("CheckStoreScriptUpdates"));
        }
        finally
        {
            CheckStoreScriptUpdatesButton.IsEnabled = true;
        }
    }

    private void InstallStoreProduct(StoreProduct product)
    {
        var existingEntry = _entries.FirstOrDefault(entry => entry.StoreProductId == product.Id);
        if (existingEntry is not null)
        {
            AppNotificationService.Show(
                UiPreferences.Get("StoreAlreadyInstalled"),
                NotificationLevel.Information,
                UiPreferences.Get("InstallLabel"));
            return;
        }

        var confirmation = string.Format(
            CultureInfo.CurrentCulture,
            UiPreferences.Get("ConfirmStoreInstall"),
            product.Name);
        if (AppDialogService.Confirm(
                this,
                UiPreferences.Get("StoreInstallTitle"),
                confirmation) != AppDialogChoice.Yes)
        {
            return;
        }

        var entry = new ScriptEntry
        {
            Name = product.Name,
            Description = product.Description,
            Version = product.VersionKey == "AhkV1" ? "AutoHotkey v1" : "AutoHotkey v2",
            StoreProductId = product.Id,
            StoreCodeSha256 = ScriptLibraryService.ComputeCodeSha256(product.Code)
        };

        try
        {
            _library.SaveEntry(entry, product.Code, _entries);
            _entries.Add(entry);
            _entriesView?.Refresh();
            UpdateLibrarySummary();
            ShowLibraryPage();
            SearchBox.Clear();
            ScriptList.SelectedItem = entry;
            StatusText.Text = UiPreferences.Get("StoreInstallSuccess");
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or ArgumentException
            or NotSupportedException
            or System.Security.SecurityException)
        {
            AppNotificationService.Show(
                $"{UiPreferences.Get("StoreInstallFailed")}\n\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("StoreInstallTitle"));
        }
    }

    private void ShowLibraryPage()
    {
        StorePage.SetPresenceActivity("library");
        SettingsPage.Visibility = Visibility.Collapsed;
        StorePage.Visibility = Visibility.Collapsed;
        TemplateBuilderPage.Visibility = Visibility.Collapsed;
        LibraryPage.Visibility = Visibility.Visible;
        AnimatePage(LibraryPage);
        SettingsNavButton.Background = Brushes.Transparent;
        StoreNavButton.Background = Brushes.Transparent;
        TemplatesNavButton.Background = Brushes.Transparent;
        LibraryNavButton.SetResourceReference(Button.BackgroundProperty, "Theme.Hover");
    }

    private void ApplyScriptsFolderChange(string selectedFolder)
    {
        var previousFolder = _library.LibraryPath;
        try
        {
            _library.CopyLibraryTo(selectedFolder);
            var updatedLibrary = new ScriptLibraryService(selectedFolder);
            updatedLibrary.LoadEntries();
            var updatedSettings = CopySettings(_settings);
            updatedSettings.ScriptsFolder = selectedFolder;
            updatedSettings.Save();
            _settings = updatedSettings;
            _library = updatedLibrary;
            ReloadLibraryEntries();
            SettingsPage.SetScriptsFolder(selectedFolder);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or JsonException
            or ArgumentException)
        {
            SettingsPage.SetScriptsFolder(previousFolder);
            AppNotificationService.Show(
                $"{UiPreferences.Get("SettingsError")}\n\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("SettingsErrorTitle"));
        }
    }

    private void ApplyPreferences(string language, string theme)
    {
        var oldSettings = _settings;
        var updatedSettings = CopySettings(oldSettings);
        updatedSettings.Language = language;
        updatedSettings.Theme = theme;

        try
        {
            updatedSettings.Save();
            UiPreferences.Apply(language, theme);
            _settings = updatedSettings;
            SettingsPage.SetPreferences(language, theme);
            ScriptList.Items.Refresh();
            TemplateBuilderPage.RefreshLocalizedState();
            StorePage.RefreshLocalizedState();
            UpdateLibrarySummary();
            RefreshEditorStatus();
            UpdateRunButtonState();
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException)
        {
            SettingsPage.SetPreferences(oldSettings.Language, oldSettings.Theme);
            AppNotificationService.Show(
                exception.Message,
                NotificationLevel.Error,
                UiPreferences.Get("SettingsErrorTitle"));
        }
    }

    private void ApplyUpdateSettings(bool checksEnabled)
    {
        var oldSettings = _settings;
        var updatedSettings = CopySettings(oldSettings);
        updatedSettings.UpdateManifestUrl = AppSettings.DefaultUpdateManifestUrl;
        updatedSettings.UpdateChecksEnabled = checksEnabled;

        try
        {
            updatedSettings.Save();
            _settings = updatedSettings;
            SettingsPage.SetUpdateSettings(checksEnabled);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or System.Security.SecurityException
            or ArgumentException
            or NotSupportedException)
        {
            AppNotificationService.Show(
                $"{UiPreferences.Get("SettingsError")}\n\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("SettingsErrorTitle"));
        }
    }

    private void ApplyRunScriptsAsAdministrator(bool enabled)
    {
        var oldSettings = _settings;
        var updatedSettings = CopySettings(oldSettings);
        updatedSettings.RunScriptsAsAdministrator = enabled;

        try
        {
            updatedSettings.Save();
            _settings = updatedSettings;
            SettingsPage.SetRunScriptsAsAdministrator(enabled);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or System.Security.Cryptography.CryptographicException
            or System.Security.SecurityException
            or ArgumentException
            or NotSupportedException)
        {
            SettingsPage.SetRunScriptsAsAdministrator(oldSettings.RunScriptsAsAdministrator);
            AppNotificationService.Show(
                $"{UiPreferences.Get("RunAdminSettingSaveFailed")}\n\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("SettingsErrorTitle"));
        }
    }

    private void SaveStoreSession(SupabaseAuthSession? session)
    {
        if (session is not null && string.IsNullOrWhiteSpace(session.RefreshToken))
        {
            SaveStoreSession(null);
            AppNotificationService.Show(
                UiPreferences.Get("StoreSessionCouldNotBeSaved"),
                NotificationLevel.Warning,
                UiPreferences.Get("StoreAccountTitle"));
            return;
        }

        var updatedSettings = CopySettings(_settings);
        updatedSettings.SupabaseSessionProjectUrl = session is null
            ? string.Empty
            : _settings.SupabaseProjectUrl;
        updatedSettings.SupabaseRefreshToken = session?.RefreshToken ?? string.Empty;
        try
        {
            updatedSettings.Save();
            _settings = updatedSettings;
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or CryptographicException
            or InvalidDataException)
        {
            AppNotificationService.Show(
                $"{UiPreferences.Get("StoreSessionCouldNotBeSaved")}\n\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("StoreAccountTitle"));
        }
    }

    private static AppSettings CopySettings(AppSettings source) => new()
    {
        ScriptsFolder = source.ScriptsFolder,
        Language = source.Language,
        Theme = source.Theme,
        RunScriptsAsAdministrator = source.RunScriptsAsAdministrator,
        SupabaseProjectUrl = source.SupabaseProjectUrl,
        SupabasePublishableKey = source.SupabasePublishableKey,
        SupabaseSessionProjectUrl = source.SupabaseSessionProjectUrl,
        SupabaseRefreshToken = source.SupabaseRefreshToken,
        UpdateManifestUrl = source.UpdateManifestUrl,
        UpdateChecksEnabled = source.UpdateChecksEnabled,
        ShortcutLibrary = source.ShortcutLibrary,
        ShortcutStore = source.ShortcutStore,
        ShortcutSettings = source.ShortcutSettings,
        ShortcutTemplates = source.ShortcutTemplates,
        ShortcutMap = source.ShortcutMap
    };

    private bool RecoverLibraryFolderIfNotWritable()
    {
        try
        {
            _library.EnsureWritable();
            return false;
        }
        catch (Exception originalException) when (
            originalException is UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            var applicationDataPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AHK Manager");
            var preferredPath = Path.Combine(applicationDataPath, "Scripts");
            var destinationPath = preferredPath;
            try
            {
                if (string.Equals(
                        Path.GetFullPath(destinationPath),
                        _library.LibraryPath,
                        StringComparison.OrdinalIgnoreCase)
                    || (Directory.Exists(destinationPath)
                        && Directory.EnumerateFileSystemEntries(destinationPath).Any()))
                {
                    destinationPath = Path.Combine(
                        applicationDataPath,
                        $"Scripts-Recovered-{Guid.NewGuid():N}");
                }

                var replacementLibrary = new ScriptLibraryService(destinationPath);
                replacementLibrary.EnsureWritable();
                _library.CopyLibraryTo(destinationPath);

                var updatedSettings = CopySettings(_settings);
                updatedSettings.ScriptsFolder = destinationPath;
                updatedSettings.Save();
                _settings = updatedSettings;
                _library = replacementLibrary;
                SettingsPage.SetScriptsFolder(destinationPath);
                return true;
            }
            catch (Exception recoveryException) when (
                recoveryException is IOException
                or UnauthorizedAccessException
                or System.Security.SecurityException
                or ArgumentException
                or NotSupportedException)
            {
                throw new IOException(
                    string.Format(
                        CultureInfo.CurrentCulture,
                        UiPreferences.Get("LibraryFolderRecoveryFailed"),
                        originalException.Message,
                        recoveryException.Message),
                    new AggregateException(originalException, recoveryException));
            }
        }
    }

    private void ScriptList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        var selectedEntry = ScriptList.SelectedItem as ScriptEntry;
        if (ReferenceEquals(selectedEntry, _currentEntry))
        {
            return;
        }

        if (!ConfirmUnsavedChanges())
        {
            _isLoading = true;
            ScriptList.SelectedItem = _currentEntry;
            _isLoading = false;
            return;
        }

        LoadEntry(selectedEntry);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _entriesView?.Refresh();
        UpdateLibrarySummary();
    }

    private void EditorField_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _currentEntry is null)
        {
            return;
        }

        _isDirty = true;
        SaveButton.IsEnabled = true;
        StatusText.Text = UiPreferences.Get("UnsavedStatus");
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        e.Cancel = !ConfirmUnsavedChanges();
    }

    private void LoadEntry(ScriptEntry? entry)
    {
        _isLoading = true;
        _currentEntry = entry;
        _isDirty = false;

        if (entry is null)
        {
            NameBox.Text = string.Empty;
            DescriptionBox.Text = string.Empty;
            CodeBox.Text = string.Empty;
            VersionBox.SelectedIndex = 1;
            EditorHeading.Text = UiPreferences.Get("SelectScript");
            NoSelectionOverlay.Visibility = Visibility.Visible;
            StatusText.Text = UiPreferences.Get("LocalStatus");
            SetEditorEnabled(false);
            _isLoading = false;
            return;
        }

        try
        {
            NameBox.Text = entry.Name;
            DescriptionBox.Text = entry.Description;
            VersionBox.SelectedIndex = entry.Version == "AutoHotkey v1" ? 0 : 1;
            var isNewEntry = string.IsNullOrWhiteSpace(entry.FileName);
            CodeBox.Text = isNewEntry ? string.Empty : _library.ReadCode(entry);
            _isDirty = isNewEntry;
            EditorHeading.Text = entry.Name;
            NoSelectionOverlay.Visibility = Visibility.Collapsed;
            StatusText.Text = isNewEntry
                ? UiPreferences.Get("UnsavedStatus")
                : $"{UiPreferences.Get("Updated")} {entry.UpdatedAt:dd.MM.yyyy HH:mm}";
            SetEditorEnabled(true);
            SaveButton.IsEnabled = _isDirty;
        }
        catch (Exception exception) when (
            exception is IOException
            or InvalidDataException
            or UnauthorizedAccessException)
        {
            AppNotificationService.Show(
                $"{UiPreferences.Get("ReadError")}\n\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("ReadErrorTitle"));
            _currentEntry = null;
            ScriptList.SelectedItem = null;
            NoSelectionOverlay.Visibility = Visibility.Visible;
            SetEditorEnabled(false);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private bool SaveCurrentEntry()
    {
        if (_currentEntry is null)
        {
            return true;
        }

        var name = NameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            AppNotificationService.Show(
                UiPreferences.Get("MissingName"),
                NotificationLevel.Warning,
                UiPreferences.Get("MissingNameTitle"));
            NameBox.Focus();
            return false;
        }

        _currentEntry.Name = name;
        _currentEntry.Description = DescriptionBox.Text.Trim();
        _currentEntry.Version = GetSelectedVersion();

        try
        {
            _library.SaveEntry(_currentEntry, CodeBox.Text, _entries);
            _isDirty = false;
            _entriesView?.Refresh();
            ScriptList.SelectedItem = _currentEntry;
            EditorHeading.Text = _currentEntry.Name;
            StatusText.Text = $"{UiPreferences.Get("SavedLocal")} · {_currentEntry.UpdatedAt:HH:mm}";
            SaveButton.IsEnabled = false;
            UpdateLibrarySummary();
            return true;
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or System.Security.SecurityException
            or ArgumentException
            or NotSupportedException)
        {
            AppNotificationService.Show(
                $"{UiPreferences.Get("SaveError")}\n\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("SaveErrorTitle"));
            return false;
        }
    }

    private bool ConfirmUnsavedChanges()
    {
        if (!_isDirty)
        {
            return true;
        }

        var result = AppDialogService.Confirm(
            this,
            UiPreferences.Get("UnsavedTitle"),
            UiPreferences.Get("SaveQuestion"),
            allowCancel: true);

        return result switch
        {
            AppDialogChoice.Yes => SaveCurrentEntry(),
            AppDialogChoice.No => true,
            _ => false
        };
    }

    private void OnNotificationRequested(AppNotification notification)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => ShowNotification(notification));
            return;
        }

        ShowNotification(notification);
    }

    private void ShowNotification(AppNotification notification)
    {
        NotificationTitle.Text = notification.Title;
        NotificationMessage.Text = notification.Message;
        NotificationIndicator.Background = notification.Level switch
        {
            NotificationLevel.Success => new SolidColorBrush(Color.FromRgb(52, 168, 112)),
            NotificationLevel.Warning => new SolidColorBrush(Color.FromRgb(223, 157, 48)),
            NotificationLevel.Error => new SolidColorBrush(Color.FromRgb(210, 68, 82)),
            _ => (Brush)FindResource("Theme.Accent")
        };
        NotificationToast.Visibility = Visibility.Visible;
        NotificationToast.Opacity = 0;
        NotificationToast.BeginAnimation(
            UIElement.OpacityProperty,
            new System.Windows.Media.Animation.DoubleAnimation(
                0,
                1,
                TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new System.Windows.Media.Animation.QuadraticEase
                {
                    EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
                }
            });
        _notificationTimer.Stop();
        _notificationTimer.Start();
    }

    private void DismissNotificationButton_Click(object sender, RoutedEventArgs e) => DismissNotification();

    private void DismissNotification()
    {
        _notificationTimer.Stop();
        NotificationToast.Visibility = Visibility.Collapsed;
    }

    private bool FilterEntry(object item)
    {
        if (item is not ScriptEntry entry)
        {
            return false;
        }

        var query = SearchBox.Text.Trim();
        return query.Length == 0
            || entry.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || entry.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }

    private void UpdateLibrarySummary()
    {
        var visibleCount = _entriesView?.Cast<object>().Count() ?? 0;
        ScriptCountText.Text = visibleCount.ToString();
        EmptyLibraryText.Visibility = visibleCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyLibraryText.Text = UiPreferences.Get(_entries.Count == 0 ? "EmptyLibrary" : "NoResults");
    }

    private void LoadLibraryEntries()
    {
        foreach (var entry in _library.LoadEntries().OrderByDescending(entry => entry.UpdatedAt))
        {
            _entries.Add(entry);
        }
    }

    private void ReloadLibraryEntries()
    {
        _isLoading = true;
        ScriptList.SelectedItem = null;
        _currentEntry = null;
        _entries.Clear();
        _isDirty = false;
        LoadLibraryEntries();
        _entriesView?.Refresh();
        SetEditorEnabled(false);
        LoadEntry(null);
        UpdateLibrarySummary();
        if (_entries.Count > 0)
        {
            ScriptList.SelectedIndex = 0;
        }

        _isLoading = false;
    }

    private void SetEditorEnabled(bool enabled)
    {
        NameBox.IsEnabled = enabled;
        DescriptionBox.IsEnabled = enabled;
        VersionBox.IsEnabled = enabled;
        CodeBox.IsEnabled = enabled;
        SaveButton.IsEnabled = enabled && _isDirty;
        ExportButton.IsEnabled = enabled;
        RunButton.IsEnabled = enabled;
        DeleteScriptButton.IsEnabled = enabled;
        UpdateRunButtonState();
    }

    private string GetSelectedVersion()
    {
        return VersionBox.SelectedIndex == 0 ? "AutoHotkey v1" : "AutoHotkey v2";
    }

    private void RefreshEditorStatus()
    {
        EditorHeading.Text = _currentEntry?.Name ?? UiPreferences.Get("SelectScript");

        if (_isDirty)
        {
            StatusText.Text = UiPreferences.Get("UnsavedStatus");
        }
        else if (_currentEntry is null)
        {
            StatusText.Text = UiPreferences.Get("LocalStatus");
        }
        else
        {
            StatusText.Text = $"{UiPreferences.Get("Updated")} {_currentEntry.UpdatedAt:dd.MM.yyyy HH:mm}";
        }
    }

    private static string MakeSafeFileName(string name)
    {
        var invalidCharacters = Path.GetInvalidFileNameChars();
        var safeName = new string(name.Trim().Select(character =>
            invalidCharacters.Contains(character) ? '_' : character).ToArray()).Trim('.', ' ');
        return string.IsNullOrWhiteSpace(safeName) ? "Script" : safeName;
    }
}
