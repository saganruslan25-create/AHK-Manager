using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AHKManager;

public partial class StoreView : UserControl
{
    private static readonly IReadOnlyDictionary<string, string> AvatarContentTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".png"] = "image/png",
            [".webp"] = "image/webp"
        };

    private readonly ObservableCollection<StoreProduct> _products = [];
    private readonly ObservableCollection<StoreProduct> _profileProducts = [];
    private readonly ObservableCollection<SupabaseProfile> _adminProfiles = [];
    private readonly ObservableCollection<StoreProduct> _myScripts = [];
    private readonly ObservableCollection<StoreProduct> _moderationScripts = [];
    private readonly ObservableCollection<StoreNotification> _notifications = [];
    private readonly ObservableCollection<StoreComment> _storeComments = [];
    private readonly DispatcherTimer _presenceTimer = new()
    {
        Interval = TimeSpan.FromSeconds(30)
    };
    private readonly DispatcherTimer _adminMagicLinkResendTimer = new()
    {
        Interval = TimeSpan.FromSeconds(1)
    };
    private DateTimeOffset _adminMagicLinkResendAvailableAt;
    private ICollectionView? _productsView;
    private StoreProduct? _selectedProduct;
    private StoreProduct? _selectedMyScript;
    private StoreProduct? _selectedModerationScript;
    private StoreSocialSummary _storeSocialSummary = new(0, 0, 0, null);
    private Guid? _editingStoreCommentId;
    private string _projectUrl = string.Empty;
    private string _publishableKey = string.Empty;
    private string? _loadError;
    private string? _accessToken;
    private string? _refreshToken;
    private string? _pendingAdminEmail;
    private string? _pendingAdminPasswordToken;
    private Guid _userId;
    private Guid _pendingAdminUserId;
    private SupabaseProfile? _currentProfile;
    private SupabaseProfile? _displayedProfile;
    private bool _canManageRoles;
    private bool _canModerateScripts;
    private bool _isProcessingAdminMagicLink;
    private bool _profileBackToDetails;
    private bool _profileIsOwn;
    private byte[]? _pendingAvatarBytes;
    private string? _pendingAvatarContentType;
    private bool _removeAvatar;
    private bool _isLoading;
    private bool _isSocialBusy;
    private bool _returnToProductAfterAuth;
    private bool _installProductAfterAuth;
    private bool _presenceFailureNotified;
    private string _presenceActivity = "store";
    private Guid _profilePresenceUserId;
    private DateTimeOffset _profilePresenceFetchedAt;
    private CancellationTokenSource? _refreshCancellation;

    public event Action? BackRequested;
    public event Action<StoreProduct>? InstallRequested;
    public event Action<SupabaseProfile?, Uri?>? AccountStateChanged;
    public event Action<SupabaseAuthSession?>? AuthSessionChanged;

    public StoreView()
    {
        InitializeComponent();
        _presenceTimer.Tick += async (_, _) => await RefreshPresenceAsync();
        _adminMagicLinkResendTimer.Tick += (_, _) => UpdateAdminMagicLinkResendTimer();

        _productsView = CollectionViewSource.GetDefaultView(_products);
        _productsView.Filter = FilterProduct;
        ProductCards.ItemsSource = _productsView;
        ProfileScriptList.ItemsSource = _profileProducts;
        AdminUserBox.ItemsSource = _adminProfiles;
        MyScriptsList.ItemsSource = _myScripts;
        ModerationList.ItemsSource = _moderationScripts;
        NotificationsList.ItemsSource = _notifications;
        StoreCommentsList.ItemsSource = _storeComments;
        ShowContentView(CatalogView, showSearch: true);
        UpdateAccountControls();
        UpdateCatalogSummary();
    }

    public void SetPresenceActivity(string activity)
    {
        _presenceActivity = activity;
        if (!string.IsNullOrWhiteSpace(_accessToken))
        {
            _ = RefreshPresenceAsync();
        }
    }

    private void StoreSocialSignInButton_Click(object sender, RoutedEventArgs e)
    {
        ShowAccountView(register: false, returnToProductAfterAuth: true);
    }

    private void StoreSocialRegisterButton_Click(object sender, RoutedEventArgs e)
    {
        ShowAccountView(register: true, returnToProductAfterAuth: true);
    }

    private async void StoreLikeButton_Click(object sender, RoutedEventArgs e)
    {
        await SetStoreReactionAsync(1);
    }

    private async void StoreDislikeButton_Click(object sender, RoutedEventArgs e)
    {
        await SetStoreReactionAsync(-1);
    }

    private async void PostStoreCommentButton_Click(object sender, RoutedEventArgs e)
    {
        var product = _selectedProduct;
        var accessToken = _accessToken;
        var editingCommentId = _editingStoreCommentId;
        var body = StoreCommentBox.Text;
        if (product is null || string.IsNullOrWhiteSpace(accessToken))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(body) || body.Trim().Length > 1000)
        {
            StoreSocialStatusText.Text = UiPreferences.Get("StoreCommentInvalid");
            return;
        }

        _isSocialBusy = true;
        StoreSocialStatusText.Text = UiPreferences.Get("StoreSocialSaving");
        UpdateSocialControls();
        try
        {
            var service = CreateStoreService();
            if (editingCommentId is { } commentId)
            {
                await service.UpdateStoreScriptCommentAsync(accessToken, commentId, body);
            }
            else
            {
                await service.AddStoreScriptCommentAsync(accessToken, product.Id, body);
            }

            if (_selectedProduct?.Id != product.Id)
            {
                return;
            }

            _editingStoreCommentId = null;
            StoreCommentBox.Clear();
            AppNotificationService.Show(
                UiPreferences.Get(editingCommentId.HasValue ? "StoreCommentUpdated" : "StoreCommentPosted"),
                NotificationLevel.Success,
                UiPreferences.Get("StoreDiscussionTitle"));
            UpdateSocialControls();
            await LoadProductSocialAsync(product.Id);
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            StoreSocialStatusText.Text = UiPreferences.Get("StoreSocialActionFailed");
            AppNotificationService.Show(
                $"{UiPreferences.Get("StoreSocialActionFailed")}\n\n{GetStoreSocialFailureDetails(exception)}",
                NotificationLevel.Error,
                UiPreferences.Get("StoreDiscussionTitle"));
        }
        finally
        {
            _isSocialBusy = false;
            UpdateSocialControls();
        }
    }

    private void EditStoreCommentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSocialBusy
            || sender is not FrameworkElement { DataContext: StoreComment comment }
            || !comment.IsMine
            || comment.UserId != _userId
            || _selectedProduct is null
            || string.IsNullOrWhiteSpace(_accessToken))
        {
            return;
        }

        _editingStoreCommentId = comment.Id;
        StoreCommentBox.Text = comment.Body;
        UpdateSocialControls();
        StoreCommentBox.Focus();
        StoreCommentBox.CaretIndex = StoreCommentBox.Text.Length;
    }

    private async void DeleteStoreCommentButton_Click(object sender, RoutedEventArgs e)
    {
        var accessToken = _accessToken;
        if (_isSocialBusy
            || sender is not FrameworkElement { DataContext: StoreComment comment }
            || !comment.IsMine
            || comment.UserId != _userId
            || _selectedProduct is not { } product
            || string.IsNullOrWhiteSpace(accessToken))
        {
            return;
        }

        var title = UiPreferences.Get("StoreDeleteCommentTitle");
        var message = UiPreferences.Get("StoreConfirmDeleteComment");
        var owner = Window.GetWindow(this);
        if (AppDialogService.Confirm(owner, title, message) != AppDialogChoice.Yes)
        {
            return;
        }

        _isSocialBusy = true;
        StoreSocialStatusText.Text = UiPreferences.Get("StoreSocialSaving");
        UpdateSocialControls();
        try
        {
            await CreateStoreService().DeleteStoreScriptCommentAsync(accessToken, comment.Id);
            if (_selectedProduct?.Id != product.Id)
            {
                return;
            }

            if (_editingStoreCommentId == comment.Id)
            {
                _editingStoreCommentId = null;
                StoreCommentBox.Clear();
            }

            AppNotificationService.Show(
                UiPreferences.Get("StoreCommentDeleted"),
                NotificationLevel.Success,
                UiPreferences.Get("StoreDiscussionTitle"));
            UpdateSocialControls();
            await LoadProductSocialAsync(product.Id);
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            StoreSocialStatusText.Text = UiPreferences.Get("StoreSocialActionFailed");
            AppNotificationService.Show(
                $"{UiPreferences.Get("StoreSocialActionFailed")}\n\n{GetStoreSocialFailureDetails(exception)}",
                NotificationLevel.Error,
                UiPreferences.Get("StoreDiscussionTitle"));
        }
        finally
        {
            _isSocialBusy = false;
            UpdateSocialControls();
        }
    }

    private void CancelStoreCommentEditButton_Click(object sender, RoutedEventArgs e)
    {
        _editingStoreCommentId = null;
        StoreCommentBox.Clear();
        UpdateSocialControls();
    }

    public void SetConnection(string projectUrl, string publishableKey)
    {
        var updatedProjectUrl = projectUrl.Trim();
        var updatedPublishableKey = publishableKey.Trim();
        if (!string.Equals(_projectUrl, updatedProjectUrl, StringComparison.Ordinal)
            || !string.Equals(_publishableKey, updatedPublishableKey, StringComparison.Ordinal))
        {
            ClearAuthenticatedSession();
        }

        _projectUrl = updatedProjectUrl;
        _publishableKey = updatedPublishableKey;
        UpdateAccountControls();
    }

    public async Task RestoreSavedSessionAsync(string savedProjectUrl, string refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return;
        }

        if (!string.Equals(savedProjectUrl, _projectUrl, StringComparison.OrdinalIgnoreCase))
        {
            AuthSessionChanged?.Invoke(null);
            return;
        }

        try
        {
            var service = CreateStoreService();
            var session = await service.RefreshSessionAsync(refreshToken);
            var profile = await service.LoadProfileAsync(session.AccessToken, session.UserId);
            await CompleteAuthenticatedSessionAsync(service, session, profile);
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            if (IsInvalidRefreshToken(exception))
            {
                AuthSessionChanged?.Invoke(null);
                AuthStatusText.Text = UiPreferences.Get("StoreSessionExpired");
                AppNotificationService.Show(
                    UiPreferences.Get("StoreSessionExpired"),
                    NotificationLevel.Information,
                    UiPreferences.Get("StoreAccountTitle"));
                return;
            }

            AuthStatusText.Text = FormatAdminOtpOrAuthFailure(exception);
            AppNotificationService.Show(
                $"{UiPreferences.Get("StoreSessionRestoreFailed")}\n\n{exception.Message}",
                NotificationLevel.Warning,
                UiPreferences.Get("StoreAccountTitle"));
        }
    }

    public async Task OpenMyProfileAsync()
    {
        if (_userId != Guid.Empty)
        {
            await OpenProfileAsync(_userId, fromProductDetails: false, isOwnProfile: true);
        }
    }

    public async Task RefreshCatalogAsync(bool showCatalog = true)
    {
        _refreshCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _refreshCancellation = cancellation;

        _products.Clear();
        _selectedProduct = null;
        _loadError = null;
        _profileBackToDetails = false;
        if (showCatalog)
        {
            ShowContentView(CatalogView, showSearch: true);
        }

        if (string.IsNullOrWhiteSpace(_projectUrl) && string.IsNullOrWhiteSpace(_publishableKey))
        {
            _isLoading = false;
            UpdateCatalogSummary();
            cancellation.Dispose();
            _refreshCancellation = null;
            return;
        }

        _isLoading = true;
        UpdateCatalogSummary();

        try
        {
            var service = new SupabaseStoreService(_projectUrl, _publishableKey);
            var products = await service.LoadApprovedScriptsAsync(cancellation.Token);
            try
            {
                var profiles = await service.LoadPublicProfilesAsync(
                    products.Select(product => product.AuthorId),
                    cancellation.Token);
                var profilesById = profiles.ToDictionary(profile => profile.UserId);
                foreach (var product in products)
                {
                    if (profilesById.TryGetValue(product.AuthorId, out var profile))
                    {
                        product.AuthorName = profile.Username;
                    }
                }
            }
            catch (Exception exception) when (
                exception is HttpRequestException
                or TaskCanceledException
                or JsonException
                or InvalidDataException
                or ArgumentException)
            {
                AppNotificationService.Show(
                    $"{UiPreferences.Get("StoreAuthorProfilesFailed")}\n{exception.Message}",
                    NotificationLevel.Warning,
                    UiPreferences.Get("Store"));
            }

            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            var uniqueProducts = products
                .GroupBy(GetCatalogDuplicateKey, StringComparer.Ordinal)
                .Select(group => group
                    .OrderByDescending(product => product.IsVerified)
                    .ThenByDescending(product => product.UpdatedAt)
                    .First())
                .ToArray();
            if (uniqueProducts.Length > 0)
            {
                try
                {
                    var likeCounts = await service.LoadStoreScriptLikeCountsAsync(
                        uniqueProducts.Select(product => product.Id).ToArray(),
                        cancellation.Token);
                    foreach (var product in uniqueProducts)
                    {
                        if (likeCounts.TryGetValue(product.Id, out var likeCount))
                        {
                            product.LikeCount = likeCount;
                        }
                    }
                }
                catch (Exception exception) when (IsExpectedStoreFailure(exception))
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        return;
                    }

                    AppNotificationService.Show(
                        $"{UiPreferences.Get("StoreSocialLoadFailed")}\n\n{GetStoreSocialFailureDetails(exception)}",
                        NotificationLevel.Warning,
                        UiPreferences.Get("Store"));
                }
            }

            foreach (var product in uniqueProducts)
            {
                _products.Add(product);
            }

            _productsView?.Refresh();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception) when (
            exception is HttpRequestException
            or TaskCanceledException
            or JsonException
            or InvalidDataException
            or ArgumentException)
        {
            _loadError = exception.Message;
        }
        finally
        {
            if (ReferenceEquals(_refreshCancellation, cancellation))
            {
                _refreshCancellation = null;
                _isLoading = false;
                UpdateCatalogSummary();
            }

            cancellation.Dispose();
        }
    }

    public void RefreshLocalizedState()
    {
        _productsView?.Refresh();
        ProfileScriptList.Items.Refresh();
        MyScriptsList.Items.Refresh();
        ModerationList.Items.Refresh();
        NotificationsList.Items.Refresh();
        UpdateNotificationsButton();
        if (_selectedProduct is not null)
        {
            ShowProduct(_selectedProduct);
        }

        if (ProfileView.Visibility == Visibility.Visible)
        {
            if (_displayedProfile is not null)
            {
                UpdateProfileHeader(_displayedProfile);
            }

            ProfileBackButton.Content = _profileBackToDetails
                ? UiPreferences.Get("BackToProduct")
                : UiPreferences.Get("BackToCatalog");
        }

        UpdateCatalogSummary();
        UpdateAccountControls();
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();

    private void SignInButton_Click(object sender, RoutedEventArgs e) => ShowAccountView(register: false);

    private void RegisterButton_Click(object sender, RoutedEventArgs e) => ShowAccountView(register: true);

    private async void MyUploadsButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenMyScriptsAsync();
    }

    private async void NotificationsButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_accessToken))
        {
            return;
        }

        NotificationsPopup.IsOpen = !NotificationsPopup.IsOpen;
        if (!NotificationsPopup.IsOpen)
        {
            return;
        }

        await RefreshNotificationsAsync(showInView: true);
    }

    private async void MarkNotificationsReadButton_Click(object sender, RoutedEventArgs e)
    {
        var accessToken = _accessToken;
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return;
        }

        MarkNotificationsReadButton.IsEnabled = false;
        NotificationsStatusText.Text = UiPreferences.Get("NotificationsMarkingRead");
        try
        {
            await CreateStoreService().MarkAllStoreNotificationsReadAsync(accessToken);
            await RefreshNotificationsAsync(showInView: true);
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            NotificationsStatusText.Text = $"{UiPreferences.Get("NotificationsLoadFailed")}\n{exception.Message}";
        }
        finally
        {
            MarkNotificationsReadButton.IsEnabled = _notifications.Any(notification => notification.IsUnread);
        }
    }

    private async Task RefreshNotificationsAsync(bool showInView)
    {
        var accessToken = _accessToken;
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return;
        }

        if (showInView)
        {
            NotificationsStatusText.Text = UiPreferences.Get("NotificationsLoading");
            NotificationsEmptyText.Visibility = Visibility.Collapsed;
        }

        try
        {
            var notifications = await CreateStoreService().LoadStoreNotificationsAsync(accessToken, _userId);
            _notifications.Clear();
            foreach (var notification in notifications)
            {
                _notifications.Add(notification);
            }

            var hasNotifications = _notifications.Count > 0;
            NotificationsEmptyText.Visibility = hasNotifications ? Visibility.Collapsed : Visibility.Visible;
            NotificationsStatusText.Text = hasNotifications
                ? string.Empty
                : UiPreferences.Get("NotificationsEmpty");
            MarkNotificationsReadButton.IsEnabled = _notifications.Any(notification => notification.IsUnread);
            UpdateNotificationsButton();
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            NotificationsStatusText.Text = $"{UiPreferences.Get("NotificationsLoadFailed")}\n{exception.Message}";
            NotificationsEmptyText.Visibility = Visibility.Collapsed;
            if (!showInView)
            {
                AppNotificationService.Show(
                    NotificationsStatusText.Text,
                    NotificationLevel.Warning,
                    UiPreferences.Get("NotificationsTitle"));
            }
        }
    }

    private async void AdminPanelButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenAdminPanelAsync();
    }

    private async void ProfileModerationButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenModerationQueueAsync();
    }

    private void AccountBackButton_Click(object sender, RoutedEventArgs e)
    {
        ClearPendingAdminMagicLink();
        SetAdminMagicLinkMode(false);
        UpdateAccountControls();
        var returnToProduct = _returnToProductAfterAuth && _selectedProduct is not null;
        _returnToProductAfterAuth = false;
        _installProductAfterAuth = false;
        ShowContentView(
            returnToProduct ? ProductDetailsView : CatalogView,
            showSearch: !returnToProduct);
    }

    private void PublishScriptButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_accessToken))
        {
            ShowAccountView(register: false);
            return;
        }

        SubmissionNameBox.Clear();
        SubmissionDescriptionBox.Clear();
        SubmissionCodeBox.Clear();
        SubmissionVersionBox.SelectedIndex = 1;
        SubmissionStatusText.Text = string.Empty;
        ShowContentView(PublishScriptView, showSearch: false);
    }

    private void PublishBackButton_Click(object sender, RoutedEventArgs e)
    {
        ShowContentView(CatalogView, showSearch: true);
    }

    private async void AccountSignInButton_Click(object sender, RoutedEventArgs e)
    {
        await AuthenticateAsync(register: false);
    }

    private async void AccountRegisterButton_Click(object sender, RoutedEventArgs e)
    {
        if (AccountUsernamePanel.Visibility != Visibility.Visible)
        {
            ShowAccountView(register: true, returnToProductAfterAuth: _returnToProductAfterAuth);
            return;
        }

        await AuthenticateAsync(register: true);
    }

    private async Task AuthenticateAsync(bool register)
    {
        var email = AccountEmailBox.Text.Trim();
        var password = AccountPasswordBox.Password;
        var username = AccountUsernameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            AuthStatusText.Text = UiPreferences.Get("StoreCredentialsRequired");
            return;
        }

        if (register && !IsValidUsername(username))
        {
            AuthStatusText.Text = UiPreferences.Get("RegistrationUsernameInvalid");
            AccountUsernameBox.Focus();
            return;
        }

        if (password.Length < 8)
        {
            AuthStatusText.Text = UiPreferences.Get("StorePasswordTooShort");
            return;
        }

        SetAuthenticationButtonsEnabled(false);
        AuthStatusText.Text = UiPreferences.Get(register ? "StoreRegistering" : "StoreSigningIn");

        try
        {
            var service = CreateStoreService();
            if (register && !await service.IsUsernameAvailableAsync(username))
            {
                AuthStatusText.Text = UiPreferences.Get("RegistrationUsernameTaken");
                AccountUsernameBox.Focus();
                return;
            }

            var session = register
                ? await service.SignUpAsync(email, password, username)
                : await service.SignInAsync(email, password);

            if (session is null)
            {
                AuthStatusText.Text = UiPreferences.Get("StoreConfirmEmail");
                return;
            }

            var profile = await service.LoadProfileAsync(session.AccessToken, session.UserId);
            if (!register && profile.RoleTag == "Admin")
            {
                var accountEmail = string.IsNullOrWhiteSpace(session.Email) ? email : session.Email;
                await service.RequestAdminMagicLinkAsync(accountEmail);
                StartAdminMagicLinkResendCooldown();
                _pendingAdminEmail = accountEmail;
                _pendingAdminPasswordToken = session.AccessToken;
                _pendingAdminUserId = session.UserId;
                AccountPasswordBox.Clear();
                SetAdminMagicLinkMode(true);
                UpdateAccountControls();
                AuthStatusText.Text = string.Format(
                    CultureInfo.CurrentCulture,
                    UiPreferences.Get("AdminEmailOtpSent"),
                    accountEmail);
                return;
            }

            var returnToProduct = _returnToProductAfterAuth && _selectedProduct is not null;
            await CompleteAuthenticatedSessionAsync(service, session, profile);
            if (!returnToProduct)
            {
                await RefreshCatalogAsync();
            }
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            AuthStatusText.Text = FormatAdminOtpOrAuthFailure(exception);
        }
        finally
        {
            SetAuthenticationButtonsEnabled(true);
        }
    }

    public async Task HandleAdminMagicLinkAsync(Uri callbackUri)
    {
        var email = _pendingAdminEmail;
        var passwordAccessToken = _pendingAdminPasswordToken;
        var userId = _pendingAdminUserId;
        if (string.IsNullOrWhiteSpace(email)
            || string.IsNullOrWhiteSpace(passwordAccessToken)
            || userId == Guid.Empty)
        {
            var message = UiPreferences.Get("AdminEmailMagicLinkNoPendingSignIn");
            try
            {
                var accessToken = AuthCallbackProtocol.ReadAccessToken(callbackUri);
                await CreateStoreService().SignOutAsync(accessToken);
            }
            catch (Exception exception) when (IsExpectedStoreFailure(exception))
            {
                message += $"\n\n{UiPreferences.Get("AdminEmailOtpFailed")}\n{exception.Message}";
            }

            AppNotificationService.Show(
                message,
                NotificationLevel.Warning,
                UiPreferences.Get("AdminEmailOtpTitle"));
            return;
        }

        if (_isProcessingAdminMagicLink)
        {
            return;
        }

        _isProcessingAdminMagicLink = true;
        SetAuthenticationButtonsEnabled(false);
        ShowContentView(AccountView, showSearch: false);
        AuthStatusText.Text = UiPreferences.Get("AdminEmailMagicLinkVerifying");
        string? magicLinkAccessToken = null;
        try
        {
            var service = CreateStoreService();
            magicLinkAccessToken = AuthCallbackProtocol.ReadAccessToken(callbackUri);
            var refreshToken = AuthCallbackProtocol.ReadRefreshToken(callbackUri);
            var session = await service.GetSessionFromAccessTokenAsync(
                magicLinkAccessToken,
                refreshToken);
            if (session.UserId != userId
                || !string.Equals(session.Email, email, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(UiPreferences.Get("AdminEmailMagicLinkWrongAccount"));
            }

            await service.VerifyAdminEmailLinkAsync(passwordAccessToken, session.AccessToken);
            try
            {
                await service.SignOutAsync(passwordAccessToken);
            }
            catch (Exception exception) when (IsExpectedStoreFailure(exception))
            {
                AppNotificationService.Show(
                    $"{UiPreferences.Get("StoreSignOutFailed")}\n\n{exception.Message}",
                    NotificationLevel.Warning,
                    UiPreferences.Get("StoreAccountTitle"));
            }

            var profile = await service.LoadProfileAsync(session.AccessToken, session.UserId);
            var returnToProduct = _returnToProductAfterAuth && _selectedProduct is not null;
            await CompleteAuthenticatedSessionAsync(service, session, profile);
            if (!returnToProduct)
            {
                await RefreshCatalogAsync();
            }
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            var failureMessage = FormatAdminMagicLinkFailure(exception);
            if (!string.IsNullOrWhiteSpace(magicLinkAccessToken))
            {
                try
                {
                    await CreateStoreService().SignOutAsync(magicLinkAccessToken);
                }
                catch (Exception signOutException) when (IsExpectedStoreFailure(signOutException))
                {
                    failureMessage += $"\n\n{UiPreferences.Get("StoreSignOutFailed")}\n{signOutException.Message}";
                }
            }

            AuthStatusText.Text = failureMessage;
        }
        finally
        {
            _isProcessingAdminMagicLink = false;
            SetAuthenticationButtonsEnabled(true);
        }
    }

    private async void AccountResendMagicLinkButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_pendingAdminEmail))
        {
            AuthStatusText.Text = UiPreferences.Get("AdminEmailOtpExpired");
            return;
        }

        AccountResendMagicLinkButton.IsEnabled = false;
        try
        {
            await CreateStoreService().RequestAdminMagicLinkAsync(_pendingAdminEmail);
            StartAdminMagicLinkResendCooldown();
            AuthStatusText.Text = string.Format(
                CultureInfo.CurrentCulture,
                UiPreferences.Get("AdminEmailOtpSent"),
                _pendingAdminEmail);
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            AuthStatusText.Text = FormatAdminMagicLinkFailure(exception);
        }
        finally
        {
            AccountResendMagicLinkButton.IsEnabled =
                !string.IsNullOrWhiteSpace(_pendingAdminEmail)
                && DateTimeOffset.UtcNow >= _adminMagicLinkResendAvailableAt;
        }
    }

    private void OpenAdminEmailRedirectSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Uri.TryCreate(_projectUrl, UriKind.Absolute, out var projectUri)
                || !projectUri.Host.EndsWith(".supabase.co", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(UiPreferences.Get("AdminEmailOtpTemplateUrlInvalid"));
            }

            var separator = projectUri.Host.IndexOf('.');
            if (separator <= 0)
            {
                throw new InvalidDataException(UiPreferences.Get("AdminEmailOtpTemplateUrlInvalid"));
            }

            var projectRef = projectUri.Host[..separator];
            if (projectRef.Length is < 3 or > 64)
            {
                throw new InvalidDataException(UiPreferences.Get("AdminEmailOtpTemplateUrlInvalid"));
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = $"https://supabase.com/dashboard/project/{Uri.EscapeDataString(projectRef)}/auth/url-configuration",
                UseShellExecute = true
            });
        }
        catch (Exception exception) when (
            exception is InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception
            or InvalidOperationException)
        {
            AppNotificationService.Show(
                $"{UiPreferences.Get("AdminEmailOtpTemplateOpenFailed")}\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("AdminEmailOtpTitle"));
        }
    }

    private void AccountCancelMagicLinkButton_Click(object sender, RoutedEventArgs e)
    {
        var email = _pendingAdminEmail;
        ClearPendingAdminMagicLink();
        SetAdminMagicLinkMode(false);
        AccountEmailBox.Text = email ?? string.Empty;
        AccountPasswordBox.Clear();
        AuthStatusText.Text = UiPreferences.Get("StoreAccountHelp");
        UpdateAccountControls();
        AccountPasswordBox.Focus();
    }

    private async Task CompleteAuthenticatedSessionAsync(
        SupabaseStoreService service,
        SupabaseAuthSession session,
        SupabaseProfile profile)
    {
        var canManageRoles = await service.IsAppOwnerAsync(session.AccessToken);
        var canModerateScripts = profile.RoleTag == "Admin"
            && await service.IsStoreAdminAsync(session.AccessToken);
        _accessToken = session.AccessToken;
        _refreshToken = session.RefreshToken;
        _userId = session.UserId;
        _currentProfile = profile;
        _canManageRoles = canManageRoles;
        _canModerateScripts = canModerateScripts;
        AuthSessionChanged?.Invoke(session);
        ClearPendingAdminMagicLink();
        SetAdminMagicLinkMode(false);
        AccountPasswordBox.Clear();
        UpdateAccountControls();
        if (profile.RoleTag == "Admin" && !canModerateScripts)
        {
            AppNotificationService.Show(
                UiPreferences.Get("ModerationEmailVerificationRequired"),
                NotificationLevel.Warning,
                UiPreferences.Get("ModerationTitle"));
        }

        var returnToProduct = _returnToProductAfterAuth && _selectedProduct is not null;
        var installProductAfterAuth = _installProductAfterAuth && returnToProduct;
        _returnToProductAfterAuth = false;
        _installProductAfterAuth = false;
        ShowContentView(
            returnToProduct ? ProductDetailsView : CatalogView,
            showSearch: !returnToProduct);
        if (returnToProduct)
        {
            await LoadProductSocialAsync(_selectedProduct!.Id);
        }
        if (installProductAfterAuth)
        {
            InstallRequested?.Invoke(_selectedProduct!);
        }
        await RefreshNotificationsAsync(showInView: false);
    }

    private async void SignOutButton_Click(object sender, RoutedEventArgs e)
    {
        var accessToken = _accessToken;
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            UpdateAccountControls();
            return;
        }

        try
        {
            var service = CreateStoreService();
            try
            {
                await service.ClearMyPresenceAsync(accessToken);
            }
            catch (Exception exception) when (IsExpectedStoreFailure(exception))
            {
                AppNotificationService.Show(
                    $"{UiPreferences.Get("PresenceUpdateFailed")}\n{exception.Message}",
                    NotificationLevel.Warning,
                    UiPreferences.Get("PresenceTitle"));
            }

            await service.SignOutAsync(accessToken);
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            AppNotificationService.Show(
                $"{UiPreferences.Get("StoreSignOutFailed")}\n\n{exception.Message}",
                NotificationLevel.Warning,
                UiPreferences.Get("StoreAccountTitle"));
        }
        finally
        {
            ClearAuthenticatedSession();
            AuthSessionChanged?.Invoke(null);
            ShowContentView(CatalogView, showSearch: true);
        }
    }

    private void SelectSubmissionFileButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = UiPreferences.Get("ImportTitle"),
            Filter = $"{UiPreferences.Get("AhkFilter")}|*.ahk",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        try
        {
            var fileInfo = new FileInfo(dialog.FileName);
            if (fileInfo.Length > 262144)
            {
                SubmissionStatusText.Text = UiPreferences.Get("SubmissionCodeTooLarge");
                return;
            }

            SubmissionCodeBox.Text = File.ReadAllText(dialog.FileName);
            SubmissionStatusText.Text = string.Empty;
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or SecurityException)
        {
            SubmissionStatusText.Text = $"{UiPreferences.Get("SubmissionFileReadFailed")}\n{exception.Message}";
        }
    }

    private async void SubmitScriptButton_Click(object sender, RoutedEventArgs e)
    {
        await SubmitScriptAsync();
    }

    private async Task SubmitScriptAsync()
    {
        var name = SubmissionNameBox.Text.Trim();
        var description = SubmissionDescriptionBox.Text.Trim();
        var code = SubmissionCodeBox.Text;
        var version = (SubmissionVersionBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (string.IsNullOrWhiteSpace(name)
            || string.IsNullOrWhiteSpace(code)
            || string.IsNullOrWhiteSpace(version))
        {
            SubmissionStatusText.Text = UiPreferences.Get("SubmissionRequiredFields");
            return;
        }

        if (Encoding.UTF8.GetByteCount(code) > 262144)
        {
            SubmissionStatusText.Text = UiPreferences.Get("SubmissionCodeTooLarge");
            return;
        }

        if (string.IsNullOrWhiteSpace(_accessToken)
            || string.IsNullOrWhiteSpace(_refreshToken))
        {
            SubmissionStatusText.Text = UiPreferences.Get("StoreSessionExpired");
            return;
        }

        SubmitScriptButton.IsEnabled = false;
        SubmissionStatusText.Text = UiPreferences.Get("SubmissionSending");
        try
        {
            var service = CreateStoreService();
            var accessToken = await RefreshAccessTokenForPublishingAsync(service);
            await service.SubmitScriptAsync(
                accessToken,
                _userId,
                name,
                description,
                code,
                version);

            SubmissionNameBox.Clear();
            SubmissionDescriptionBox.Clear();
            SubmissionCodeBox.Clear();
            ShowContentView(CatalogView, showSearch: true);
            AppNotificationService.Show(
                UiPreferences.Get("SubmissionPendingInfo"),
                NotificationLevel.Success,
                UiPreferences.Get("PublishScript"));
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            var sessionExpired = IsInvalidRefreshToken(exception);
            if (sessionExpired)
            {
                ClearAuthenticatedSession();
                AuthSessionChanged?.Invoke(null);
            }

            SubmissionStatusText.Text = $"{UiPreferences.Get("SubmissionFailed")}\n"
                + (sessionExpired ? UiPreferences.Get("StoreSessionExpired") : exception.Message);
        }
        finally
        {
            SubmitScriptButton.IsEnabled = true;
        }
    }

    private async Task<string> RefreshAccessTokenForPublishingAsync(SupabaseStoreService service)
    {
        var refreshToken = _refreshToken;
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            throw new InvalidOperationException(UiPreferences.Get("StoreSessionExpired"));
        }

        var session = await service.RefreshSessionAsync(refreshToken);
        if (session.UserId != _userId)
        {
            ClearAuthenticatedSession();
            AuthSessionChanged?.Invoke(null);
            throw new InvalidDataException(UiPreferences.Get("StoreSessionExpired"));
        }

        _accessToken = session.AccessToken;
        _refreshToken = session.RefreshToken;
        AuthSessionChanged?.Invoke(session);
        return session.AccessToken;
    }

    private async Task OpenMyScriptsAsync(Guid? selectedScriptId = null)
    {
        if (string.IsNullOrWhiteSpace(_accessToken))
        {
            ShowAccountView(register: false);
            return;
        }

        ShowContentView(MyScriptsView, showSearch: false);
        await LoadMyScriptsAsync(selectedScriptId);
    }

    private async Task LoadMyScriptsAsync(Guid? selectedScriptId = null)
    {
        var accessToken = _accessToken;
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return;
        }

        _myScripts.Clear();
        _selectedMyScript = null;
        SetMyScriptEditorEnabled(false);
        MyScriptStatusText.Text = UiPreferences.Get("MyUploadsLoading");
        MyScriptsEmptyText.Visibility = Visibility.Collapsed;

        try
        {
            var scripts = await CreateStoreService().LoadMyScriptsAsync(accessToken, _userId);
            foreach (var script in scripts)
            {
                script.AuthorName = _currentProfile?.Username;
                _myScripts.Add(script);
            }

            MyScriptsCountText.Text = _myScripts.Count.ToString(CultureInfo.CurrentCulture);
            MyScriptsEmptyText.Visibility = _myScripts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            MyScriptStatusText.Text = _myScripts.Count == 0
                ? UiPreferences.Get("MyUploadsEmpty")
                : string.Empty;
            MyScriptsList.SelectedItem = selectedScriptId.HasValue
                ? _myScripts.FirstOrDefault(script => script.Id == selectedScriptId.Value)
                : _myScripts.FirstOrDefault();
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            MyScriptStatusText.Text = $"{UiPreferences.Get("MyUploadsLoadFailed")}\n{exception.Message}";
        }
    }

    private void MyScriptsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedMyScript = MyScriptsList.SelectedItem as StoreProduct;
        if (_selectedMyScript is null)
        {
            MyScriptEditorTitle.Text = UiPreferences.Get("SelectScript");
            MyScriptNameBox.Clear();
            MyScriptDescriptionBox.Clear();
            MyScriptCodeBox.Clear();
            MyScriptStatusText.Text = _myScripts.Count == 0
                ? UiPreferences.Get("MyUploadsEmpty")
                : string.Empty;
            SetMyScriptEditorEnabled(false);
            return;
        }

        MyScriptEditorTitle.Text = _selectedMyScript.Name;
        MyScriptNameBox.Text = _selectedMyScript.Name;
        MyScriptDescriptionBox.Text = _selectedMyScript.Description;
        MyScriptCodeBox.Text = _selectedMyScript.Code;
        MyScriptVersionBox.SelectedIndex = _selectedMyScript.VersionKey == "AhkV1" ? 0 : 1;
        MyScriptStatusText.Text = string.Format(
            CultureInfo.CurrentCulture,
            UiPreferences.Get("MyScriptCurrentStatus"),
            _selectedMyScript.StatusLabel,
            _selectedMyScript.UpdatedAt.ToString("g", CultureInfo.CurrentCulture));
        SetMyScriptEditorEnabled(true);
    }

    private async void UpdateMyScriptButton_Click(object sender, RoutedEventArgs e)
    {
        var script = _selectedMyScript;
        var accessToken = _accessToken;
        var name = MyScriptNameBox.Text.Trim();
        var description = MyScriptDescriptionBox.Text.Trim();
        var code = MyScriptCodeBox.Text;
        var version = (MyScriptVersionBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (script is null || string.IsNullOrWhiteSpace(accessToken))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(code) || version is not ("v1" or "v2"))
        {
            MyScriptStatusText.Text = UiPreferences.Get("SubmissionRequiredFields");
            return;
        }

        if (Encoding.UTF8.GetByteCount(code) > 262144)
        {
            MyScriptStatusText.Text = UiPreferences.Get("SubmissionCodeTooLarge");
            return;
        }

        UpdateMyScriptButton.IsEnabled = false;
        DeleteMyScriptButton.IsEnabled = false;
        MyScriptStatusText.Text = UiPreferences.Get("MyScriptUpdating");
        try
        {
            await CreateStoreService().UpdateOwnStoreScriptAsync(
                accessToken,
                script.Id,
                name,
                description,
                code,
                version);
            RemoveProductFromCatalog(script.Id);
            AppNotificationService.Show(
                UiPreferences.Get("MyScriptUpdateSubmitted"),
                NotificationLevel.Success,
                UiPreferences.Get("MyUploads"));
            await LoadMyScriptsAsync(script.Id);
            await RefreshCatalogAsync(showCatalog: false);
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            MyScriptStatusText.Text = $"{UiPreferences.Get("MyScriptUpdateFailed")}\n{exception.Message}";
        }
        finally
        {
            UpdateMyScriptButton.IsEnabled = _selectedMyScript is not null;
            DeleteMyScriptButton.IsEnabled = _selectedMyScript is not null;
        }
    }

    private async void DeleteMyScriptButton_Click(object sender, RoutedEventArgs e)
    {
        var script = _selectedMyScript;
        var accessToken = _accessToken;
        if (script is null || string.IsNullOrWhiteSpace(accessToken))
        {
            return;
        }

        if (AppDialogService.Confirm(
                Window.GetWindow(this),
                UiPreferences.Get("DeleteScriptTitle"),
                string.Format(CultureInfo.CurrentCulture, UiPreferences.Get("DeleteStoreScriptConfirm"), script.Name))
            != AppDialogChoice.Yes)
        {
            return;
        }

        UpdateMyScriptButton.IsEnabled = false;
        DeleteMyScriptButton.IsEnabled = false;
        try
        {
            await CreateStoreService().DeleteStoreScriptAsync(accessToken, script.Id);
            RemoveProductFromCatalog(script.Id);
            AppNotificationService.Show(
                UiPreferences.Get("DeleteStoreScriptSuccess"),
                NotificationLevel.Success,
                UiPreferences.Get("MyUploads"));
            await LoadMyScriptsAsync();
            await RefreshCatalogAsync(showCatalog: false);
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            MyScriptStatusText.Text = $"{UiPreferences.Get("DeleteStoreScriptFailed")}\n{exception.Message}";
            SetMyScriptEditorEnabled(_selectedMyScript is not null);
        }
    }

    private void SetMyScriptEditorEnabled(bool enabled)
    {
        MyScriptNameBox.IsEnabled = enabled;
        MyScriptDescriptionBox.IsEnabled = enabled;
        MyScriptVersionBox.IsEnabled = enabled;
        MyScriptCodeBox.IsEnabled = enabled;
        UpdateMyScriptButton.IsEnabled = enabled;
        DeleteMyScriptButton.IsEnabled = enabled;
    }

    private void OpenModerationQueueButton_Click(object sender, RoutedEventArgs e)
    {
        _ = OpenModerationQueueAsync();
    }

    private async Task OpenModerationQueueAsync()
    {
        if (!_canModerateScripts || string.IsNullOrWhiteSpace(_accessToken))
        {
            AppNotificationService.Show(
                _currentProfile?.RoleTag == "Admin"
                    ? UiPreferences.Get("ModerationEmailVerificationRequired")
                    : UiPreferences.Get("AdminPanelForbidden"),
                _currentProfile?.RoleTag == "Admin"
                    ? NotificationLevel.Warning
                    : NotificationLevel.Error,
                UiPreferences.Get("ModerationTitle"));
            return;
        }

        ShowContentView(ModerationView, showSearch: false);
        await LoadModerationQueueAsync();
    }

    private async Task LoadModerationQueueAsync()
    {
        var accessToken = _accessToken;
        if (string.IsNullOrWhiteSpace(accessToken) || !_canModerateScripts)
        {
            return;
        }

        _moderationScripts.Clear();
        _selectedModerationScript = null;
        VerifyScriptCheckBox.IsChecked = false;
        ModerationScriptNameText.Text = UiPreferences.Get("SelectScript");
        ModerationScriptDescriptionText.Text = string.Empty;
        ModerationCodePreviewBox.Clear();
        ModerationStatusText.Text = UiPreferences.Get("MyUploadsLoading");
        SetModerationButtonsEnabled(false);
        ModerationEmptyText.Visibility = Visibility.Collapsed;

        try
        {
            var service = CreateStoreService();
            var scripts = await service.LoadModerationQueueAsync(accessToken);
            var profiles = await service.LoadPublicProfilesAsync(scripts.Select(script => script.AuthorId));
            var profilesById = profiles.ToDictionary(profile => profile.UserId);
            foreach (var script in scripts)
            {
                if (profilesById.TryGetValue(script.AuthorId, out var profile))
                {
                    script.AuthorName = profile.Username;
                }

                _moderationScripts.Add(script);
            }

            ModerationCountText.Text = _moderationScripts.Count.ToString(CultureInfo.CurrentCulture);
            ModerationEmptyText.Visibility = _moderationScripts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ModerationStatusText.Text = _moderationScripts.Count == 0
                ? UiPreferences.Get("ModerationEmpty")
                : string.Empty;
            ModerationList.SelectedIndex = _moderationScripts.Count > 0 ? 0 : -1;
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            ModerationStatusText.Text = $"{UiPreferences.Get("ModerationLoadFailed")}\n{exception.Message}";
        }
    }

    private void ModerationList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedModerationScript = ModerationList.SelectedItem as StoreProduct;
        VerifyScriptCheckBox.IsChecked = false;
        if (_selectedModerationScript is null)
        {
            ModerationScriptNameText.Text = UiPreferences.Get("SelectScript");
            ModerationScriptDescriptionText.Text = string.Empty;
            ModerationCodePreviewBox.Clear();
            SetModerationButtonsEnabled(false);
            return;
        }

        ModerationScriptNameText.Text =
            $"{_selectedModerationScript.Name} · {_selectedModerationScript.AuthorLabel}";
        ModerationScriptDescriptionText.Text = _selectedModerationScript.Description;
        ModerationCodePreviewBox.Text = _selectedModerationScript.Code;
        ModerationStatusText.Text = UiPreferences.Get("ModerationReviewReminder");
        SetModerationButtonsEnabled(true);
    }

    private async void ApproveScriptButton_Click(object sender, RoutedEventArgs e)
    {
        await ModerateSelectedScriptAsync(
            "approved",
            VerifyScriptCheckBox.IsChecked == true);
    }

    private async void RejectScriptButton_Click(object sender, RoutedEventArgs e)
    {
        await ModerateSelectedScriptAsync("rejected", false);
    }

    private async Task ModerateSelectedScriptAsync(string status, bool markVerified)
    {
        var script = _selectedModerationScript;
        var accessToken = _accessToken;
        if (script is null || string.IsNullOrWhiteSpace(accessToken) || !_canModerateScripts)
        {
            ModerationStatusText.Text = UiPreferences.Get("AdminPanelForbidden");
            return;
        }

        SetModerationButtonsEnabled(false);
        try
        {
            await CreateStoreService().ModerateStoreScriptAsync(
                accessToken,
                script.Id,
                status,
                markVerified);
            AppNotificationService.Show(
                UiPreferences.Get(status == "approved" ? "ModerationApproved" : "ModerationRejected"),
                NotificationLevel.Success,
                UiPreferences.Get("ModerationTitle"));
            await LoadModerationQueueAsync();
            await RefreshCatalogAsync(showCatalog: false);
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            if (TryHandleStoreAdminAuthorizationFailure(exception))
            {
                return;
            }

            ModerationStatusText.Text = $"{UiPreferences.Get("ModerationActionFailed")}\n{exception.Message}";
            SetModerationButtonsEnabled(_selectedModerationScript is not null);
        }
    }

    private bool TryHandleStoreAdminAuthorizationFailure(Exception exception)
    {
        if (!exception.Message.Contains(
                "Only store administrators can",
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        _canModerateScripts = false;
        UpdateAccountControls();
        var message = UiPreferences.Get("ModerationEmailVerificationRequired");
        ModerationStatusText.Text = message;
        AppNotificationService.Show(
            message,
            NotificationLevel.Warning,
            UiPreferences.Get("ModerationTitle"));
        SetModerationButtonsEnabled(false);
        return true;
    }

    private async void DeleteStoreScriptButton_Click(object sender, RoutedEventArgs e)
    {
        var script = _selectedModerationScript;
        var accessToken = _accessToken;
        if (script is null || string.IsNullOrWhiteSpace(accessToken) || !_canModerateScripts)
        {
            return;
        }

        if (AppDialogService.Confirm(
                Window.GetWindow(this),
                UiPreferences.Get("DeleteScriptTitle"),
                string.Format(CultureInfo.CurrentCulture, UiPreferences.Get("DeleteStoreScriptConfirm"), script.Name))
            != AppDialogChoice.Yes)
        {
            return;
        }

        SetModerationButtonsEnabled(false);
        try
        {
            await CreateStoreService().DeleteStoreScriptAsync(accessToken, script.Id);
            AppNotificationService.Show(
                UiPreferences.Get("DeleteStoreScriptSuccess"),
                NotificationLevel.Success,
                UiPreferences.Get("ModerationTitle"));
            await LoadModerationQueueAsync();
            await RefreshCatalogAsync(showCatalog: false);
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            if (TryHandleStoreAdminAuthorizationFailure(exception))
            {
                return;
            }

            ModerationStatusText.Text = $"{UiPreferences.Get("ModerationActionFailed")}\n{exception.Message}";
            SetModerationButtonsEnabled(_selectedModerationScript is not null);
        }
    }

    private void SetModerationButtonsEnabled(bool enabled)
    {
        ApproveScriptButton.IsEnabled = enabled;
        RejectScriptButton.IsEnabled = enabled;
        DeleteStoreScriptButton.IsEnabled = enabled;
        VerifyScriptCheckBox.IsEnabled = enabled;
    }

    private void RemoveProductFromCatalog(Guid productId)
    {
        var product = _products.FirstOrDefault(item => item.Id == productId);
        if (product is not null)
        {
            _products.Remove(product);
        }

        _productsView?.Refresh();
        UpdateCatalogSummary();
    }

    private void ShowAccountView(
        bool register,
        bool returnToProductAfterAuth = false,
        bool installProductAfterAuth = false)
    {
        _returnToProductAfterAuth = returnToProductAfterAuth;
        _installProductAfterAuth = installProductAfterAuth && returnToProductAfterAuth;
        ClearPendingAdminMagicLink();
        SetAdminMagicLinkMode(false);
        AuthStatusText.Text = UiPreferences.Get("StoreAccountHelp");
        AccountUsernamePanel.Visibility = register ? Visibility.Visible : Visibility.Collapsed;
        UpdateAccountControls();
        ShowContentView(AccountView, showSearch: false);
        if (register)
        {
            AccountUsernameBox.Focus();
        }
        else
        {
            AccountEmailBox.Focus();
        }
    }

    private void UpdateAccountControls()
    {
        var isConfigured = !string.IsNullOrWhiteSpace(_projectUrl)
            && !string.IsNullOrWhiteSpace(_publishableKey);
        var isSignedIn = !string.IsNullOrWhiteSpace(_accessToken);
        var isAdminMagicLinkPending = !string.IsNullOrWhiteSpace(_pendingAdminEmail);
        MyUploadsButton.Visibility = isConfigured && isSignedIn
            ? Visibility.Visible
            : Visibility.Collapsed;
        NotificationsButton.Visibility = isConfigured && isSignedIn
            ? Visibility.Visible
            : Visibility.Collapsed;
        OpenModerationQueueButton.Visibility = isConfigured
            && isSignedIn
            && _currentProfile?.RoleTag == "Admin"
            ? Visibility.Visible
            : Visibility.Collapsed;
        SignInButton.Visibility = isConfigured && !isSignedIn && !isAdminMagicLinkPending
            ? Visibility.Visible
            : Visibility.Collapsed;
        RegisterButton.Visibility = isConfigured && !isSignedIn && !isAdminMagicLinkPending
            ? Visibility.Visible
            : Visibility.Collapsed;
        PublishScriptButton.Visibility = isConfigured && isSignedIn ? Visibility.Visible : Visibility.Collapsed;
        if (isConfigured && isSignedIn)
        {
            if (!_presenceTimer.IsEnabled)
            {
                _presenceTimer.Start();
                _ = RefreshPresenceAsync();
            }
        }
        else
        {
            _presenceTimer.Stop();
        }

        UpdateProductManagementControls();
        UpdateSocialControls();
        UpdateNotificationsButton();
        var signedInProfile = isConfigured && isSignedIn ? _currentProfile : null;
        var avatarUri = signedInProfile is not null && !string.IsNullOrWhiteSpace(signedInProfile.AvatarPath)
            ? CreateStoreService().GetAvatarUri(signedInProfile)
            : null;
        AccountStateChanged?.Invoke(signedInProfile, avatarUri);
    }

    private void SetAuthenticationButtonsEnabled(bool enabled)
    {
        AccountSignInButton.IsEnabled = enabled;
        AccountRegisterButton.IsEnabled = enabled;
        SignInButton.IsEnabled = enabled;
        RegisterButton.IsEnabled = enabled;
        AccountResendMagicLinkButton.IsEnabled = enabled
            && DateTimeOffset.UtcNow >= _adminMagicLinkResendAvailableAt;
    }

    private void ClearAuthenticatedSession()
    {
        _presenceTimer.Stop();
        NotificationsPopup.IsOpen = false;
        _editingStoreCommentId = null;
        StoreCommentBox.Clear();
        for (var index = 0; index < _storeComments.Count; index++)
        {
            _storeComments[index] = _storeComments[index] with { IsMine = false };
        }

        _accessToken = null;
        _refreshToken = null;
        _userId = Guid.Empty;
        _currentProfile = null;
        _canManageRoles = false;
        _canModerateScripts = false;
        _returnToProductAfterAuth = false;
        _installProductAfterAuth = false;
        UpdateSocialControls();
        ClearPendingAdminMagicLink();
        SetAdminMagicLinkMode(false);
        _notifications.Clear();
        AccountPasswordBox.Clear();
        UpdateAccountControls();
    }

    private void SetAdminMagicLinkMode(bool enabled)
    {
        AccountCredentialsPanel.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        AccountMagicLinkPanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        AccountActionButtons.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ClearPendingAdminMagicLink()
    {
        _pendingAdminEmail = null;
        _pendingAdminPasswordToken = null;
        _pendingAdminUserId = Guid.Empty;
        _adminMagicLinkResendTimer.Stop();
        _adminMagicLinkResendAvailableAt = DateTimeOffset.MinValue;
        AccountResendMagicLinkButton.IsEnabled = true;
    }

    private void StartAdminMagicLinkResendCooldown()
    {
        _adminMagicLinkResendAvailableAt = DateTimeOffset.UtcNow.AddSeconds(60);
        AccountResendMagicLinkButton.IsEnabled = false;
        AccountResendMagicLinkButton.Content = string.Format(
            CultureInfo.CurrentCulture,
            UiPreferences.Get("ResendMagicLinkWithSeconds"),
            60);
        _adminMagicLinkResendTimer.Start();
    }

    private void UpdateAdminMagicLinkResendTimer()
    {
        var remaining = (int)Math.Ceiling((_adminMagicLinkResendAvailableAt - DateTimeOffset.UtcNow).TotalSeconds);
        if (remaining > 0)
        {
            AccountResendMagicLinkButton.Content = string.Format(
                CultureInfo.CurrentCulture,
                UiPreferences.Get("ResendMagicLinkWithSeconds"),
                remaining);
            AccountResendMagicLinkButton.IsEnabled = false;
            return;
        }

        _adminMagicLinkResendTimer.Stop();
        AccountResendMagicLinkButton.Content = UiPreferences.Get("ResendMagicLink");
        AccountResendMagicLinkButton.IsEnabled = !string.IsNullOrWhiteSpace(_pendingAdminEmail);
    }

    private static string FormatAdminMagicLinkFailure(Exception exception)
    {
        var message = exception.Message;
        if (message.Contains("over_email_send_rate_limit", StringComparison.OrdinalIgnoreCase)
            || message.Contains("email rate limit", StringComparison.OrdinalIgnoreCase)
            || message.Contains("email_rate_limit", StringComparison.OrdinalIgnoreCase))
        {
            return UiPreferences.Get("AdminEmailOtpRateLimit");
        }

        if (message.Contains("invalid_credentials", StringComparison.OrdinalIgnoreCase))
        {
            return UiPreferences.Get("StoreInvalidCredentials");
        }

        return $"{UiPreferences.Get("AdminEmailOtpFailed")}\n{message}";
    }

    private static string FormatAdminOtpOrAuthFailure(Exception exception)
    {
        var message = exception.Message;
        if (message.Contains("over_email_send_rate_limit", StringComparison.OrdinalIgnoreCase)
            || message.Contains("email rate limit", StringComparison.OrdinalIgnoreCase)
            || message.Contains("email_rate_limit", StringComparison.OrdinalIgnoreCase))
        {
            return UiPreferences.Get("AdminEmailOtpRateLimit");
        }

        if (message.Contains("invalid_credentials", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Invalid login credentials", StringComparison.OrdinalIgnoreCase))
        {
            return UiPreferences.Get("StoreInvalidCredentials");
        }

        if (message.Contains("email_not_confirmed", StringComparison.OrdinalIgnoreCase))
        {
            return UiPreferences.Get("StoreConfirmEmail");
        }

        return $"{UiPreferences.Get("StoreAuthFailed")}\n{message}";
    }

    private void UpdateNotificationsButton()
    {
        var unreadCount = _notifications.Count(notification => notification.IsUnread);
        UnreadNotificationCountText.Text = unreadCount > 99
            ? "99+"
            : unreadCount.ToString(CultureInfo.CurrentCulture);
        UnreadNotificationBadge.Visibility = unreadCount == 0
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void UpdateProductManagementControls()
    {
        var signedIn = !string.IsNullOrWhiteSpace(_accessToken);
        var isOwner = signedIn && _selectedProduct?.AuthorId == _userId;
        EditProductButton.Visibility = isOwner ? Visibility.Visible : Visibility.Collapsed;
        DeleteProductButton.Visibility = isOwner || (signedIn && _canModerateScripts)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private SupabaseStoreService CreateStoreService() => new(_projectUrl, _publishableKey);

    private static bool IsExpectedStoreFailure(Exception exception)
    {
        return exception is HttpRequestException
            or TaskCanceledException
            or JsonException
            or InvalidDataException
            or ArgumentException;
    }

    private static bool IsInvalidRefreshToken(Exception exception)
    {
        return exception is HttpRequestException
            && (exception.Message.Contains("refresh_token_not_found", StringComparison.OrdinalIgnoreCase)
                || exception.Message.Contains("Invalid Refresh Token", StringComparison.OrdinalIgnoreCase));
    }

    private static string GetStoreSocialFailureDetails(Exception exception)
    {
        return exception.Message.Contains("PGRST202", StringComparison.Ordinal)
            ? UiPreferences.Get("StoreSocialSetupRequired")
            : exception.Message;
    }

    private void CatalogBackButton_Click(object sender, RoutedEventArgs e)
    {
        _selectedProduct = null;
        ShowContentView(CatalogView, showSearch: true);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _productsView?.Refresh();
        UpdateCatalogSummary();
    }

    private async void ProductCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: StoreProduct product })
        {
            ShowProduct(product);
            ShowContentView(ProductDetailsView, showSearch: false);
            await LoadProductSocialAsync(product.Id);
        }
    }

    private void InstallProductButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedProduct is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_accessToken))
        {
            ShowAccountView(
                register: false,
                returnToProductAfterAuth: true,
                installProductAfterAuth: true);
            return;
        }

        InstallRequested?.Invoke(_selectedProduct);
    }

    private async void EditProductButton_Click(object sender, RoutedEventArgs e)
    {
        var product = _selectedProduct;
        if (product is null || product.AuthorId != _userId || string.IsNullOrWhiteSpace(_accessToken))
        {
            return;
        }

        await OpenMyScriptsAsync(product.Id);
    }

    private async void DeleteProductButton_Click(object sender, RoutedEventArgs e)
    {
        var product = _selectedProduct;
        var accessToken = _accessToken;
        if (product is null
            || string.IsNullOrWhiteSpace(accessToken)
            || (product.AuthorId != _userId && !_canModerateScripts))
        {
            return;
        }

        if (AppDialogService.Confirm(
                Window.GetWindow(this),
                UiPreferences.Get("DeleteScriptTitle"),
                string.Format(
                    CultureInfo.CurrentCulture,
                    UiPreferences.Get("DeleteStoreScriptConfirm"),
                    product.Name))
            != AppDialogChoice.Yes)
        {
            return;
        }

        DeleteProductButton.IsEnabled = false;
        EditProductButton.IsEnabled = false;
        try
        {
            await CreateStoreService().DeleteStoreScriptAsync(accessToken, product.Id);
            RemoveProductFromCatalog(product.Id);
            _selectedProduct = null;
            AppNotificationService.Show(
                UiPreferences.Get("DeleteStoreScriptSuccess"),
                NotificationLevel.Success,
                UiPreferences.Get("Store"));
            ShowContentView(CatalogView, showSearch: true);
            await RefreshCatalogAsync(showCatalog: false);
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            AppNotificationService.Show(
                $"{UiPreferences.Get("DeleteStoreScriptFailed")}\n{exception.Message}",
                NotificationLevel.Error,
                UiPreferences.Get("Store"));
        }
        finally
        {
            DeleteProductButton.IsEnabled = true;
            EditProductButton.IsEnabled = true;
        }
    }

    private async void AuthorProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedProduct is not null)
        {
            await OpenProfileAsync(
                _selectedProduct.AuthorId,
                fromProductDetails: true,
                isOwnProfile: _selectedProduct.AuthorId == _userId);
        }
    }

    private void ProfileBackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_profileBackToDetails && _selectedProduct is not null)
        {
            _profileBackToDetails = false;
            ShowContentView(ProductDetailsView, showSearch: false);
            return;
        }

        ShowContentView(CatalogView, showSearch: true);
    }

    private async Task OpenProfileAsync(Guid authorId, bool fromProductDetails, bool isOwnProfile)
    {
        _profileBackToDetails = fromProductDetails;
        _profileIsOwn = isOwnProfile;
        _displayedProfile = null;
        _profileProducts.Clear();
        ProfileBackButton.Content = fromProductDetails
            ? UiPreferences.Get("BackToProduct")
            : UiPreferences.Get("BackToCatalog");
        ProfileNameText.Text = FormatAuthorLabel(authorId);
        ProfileAboutText.Text = UiPreferences.Get("ProfileAboutEmpty");
        ProfileAvatarText.Text = authorId.ToString("N")[..1].ToUpperInvariant();
        ProfileAvatarEllipse.Fill = (Brush)FindResource("Theme.Accent");
        ProfileAvatarEllipse.ToolTip = UiPreferences.Get("PresenceLoading");
        ProfileOnlineDot.Visibility = Visibility.Collapsed;
        _profilePresenceUserId = Guid.Empty;
        _profilePresenceFetchedAt = DateTimeOffset.MinValue;
        ProfileEditButton.Visibility = isOwnProfile ? Visibility.Visible : Visibility.Collapsed;
        ProfileSignOutButton.Visibility = isOwnProfile && !string.IsNullOrWhiteSpace(_accessToken)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ProfileModerationButton.Visibility = isOwnProfile && _currentProfile?.RoleTag == "Admin"
            ? Visibility.Visible
            : Visibility.Collapsed;
        ProfilePublishedCountText.Text = "—";
        ProfileVerifiedCountText.Text = "—";
        ProfileFirstPublishedText.Text = "—";
        ProfileStatusText.Text = UiPreferences.Get("ProfileLoading");
        ShowContentView(ProfileView, showSearch: false);

        try
        {
            var service = CreateStoreService();
            var accessToken = _accessToken;
            var profileTask = isOwnProfile && !string.IsNullOrWhiteSpace(accessToken)
                ? service.LoadProfileAsync(accessToken, authorId)
                : service.LoadPublicProfileAsync(authorId);
            var productsTask = service.LoadPublicAuthorScriptsAsync(authorId);
            await Task.WhenAll(profileTask, productsTask);
            var profile = await profileTask;
            var products = await productsTask;
            if (isOwnProfile)
            {
                _currentProfile = profile;
                _canModerateScripts = profile.RoleTag == "Admin" && _canModerateScripts;
                UpdateAccountControls();
            }

            UpdateProfileHeader(profile);
            foreach (var product in products)
            {
                _profileProducts.Add(product);
            }

            ProfilePublishedCountText.Text = products.Count.ToString(CultureInfo.CurrentCulture);
            ProfileVerifiedCountText.Text = products.Count(product => product.IsVerified)
                .ToString(CultureInfo.CurrentCulture);
            ProfileFirstPublishedText.Text = products.Count == 0
                ? UiPreferences.Get("ProfileNoPublicScripts")
                : products.Min(product => product.PublishedAt).ToString("d", CultureInfo.CurrentCulture);
            ProfileStatusText.Text = products.Count == 0
                ? UiPreferences.Get("ProfileNoPublicScripts")
                : string.Empty;
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            ProfileStatusText.Text = $"{UiPreferences.Get("ProfileLoadFailed")}\n{exception.Message}";
        }
    }

    private void ProfileEditButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentProfile is null || !_profileIsOwn)
        {
            return;
        }

        ProfileUsernameBox.Text = _currentProfile.Username;
        ProfileAboutBox.Text = _currentProfile.About;
        ProfileEditStatusText.Text = string.Empty;
        _pendingAvatarBytes = null;
        _pendingAvatarContentType = null;
        _removeAvatar = false;
        UpdateEditorAvatarPreview();
        ShowContentView(ProfileEditView, showSearch: false);
    }

    private void ProfileEditBackButton_Click(object sender, RoutedEventArgs e)
    {
        ShowContentView(ProfileView, showSearch: false);
    }

    private void ChooseAvatarButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = UiPreferences.Get("AvatarDialogTitle"),
            Filter = "Images (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        try
        {
            var fileInfo = new FileInfo(dialog.FileName);
            if (fileInfo.Length > 2 * 1024 * 1024
                || !AvatarContentTypes.ContainsKey(fileInfo.Extension))
            {
                ProfileEditStatusText.Text = UiPreferences.Get("AvatarInvalid");
                return;
            }

            var bytes = File.ReadAllBytes(dialog.FileName);
            if (bytes.Length > 2 * 1024 * 1024)
            {
                ProfileEditStatusText.Text = UiPreferences.Get("AvatarInvalid");
                return;
            }

            var image = CreateBitmapFrame(bytes);
            var cropDialog = new AvatarCropWindow(image)
            {
                Owner = Window.GetWindow(this)
            };
            if (cropDialog.ShowDialog() != true || cropDialog.CroppedAvatarBytes is not { Length: > 0 } croppedBytes)
            {
                return;
            }

            _pendingAvatarBytes = croppedBytes;
            _pendingAvatarContentType = "image/png";
            _removeAvatar = false;
            SetAvatarBrush(
                EditAvatarEllipse,
                EditAvatarText,
                new ImageBrush(CreateBitmapFrame(croppedBytes)) { Stretch = Stretch.UniformToFill });
            ProfileEditStatusText.Text = string.Empty;
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException
            or NotSupportedException
            or FormatException
            or InvalidDataException)
        {
            ProfileEditStatusText.Text = $"{UiPreferences.Get("AvatarInvalid")}\n{exception.Message}";
        }
    }

    private void RemoveAvatarButton_Click(object sender, RoutedEventArgs e)
    {
        _pendingAvatarBytes = null;
        _pendingAvatarContentType = null;
        _removeAvatar = true;
        SetAvatarBrush(EditAvatarEllipse, EditAvatarText, (Brush)FindResource("Theme.Accent"));
    }

    private async void SaveProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentProfile is null || string.IsNullOrWhiteSpace(_accessToken))
        {
            ProfileEditStatusText.Text = UiPreferences.Get("StoreSignInRequired");
            return;
        }

        var username = ProfileUsernameBox.Text.Trim();
        var about = ProfileAboutBox.Text.Trim();
        if (!IsValidUsername(username))
        {
            ProfileEditStatusText.Text = UiPreferences.Get("RegistrationUsernameInvalid");
            ProfileUsernameBox.Focus();
            return;
        }

        if (about.Length > 280)
        {
            ProfileEditStatusText.Text = UiPreferences.Get("ProfileAboutTooLong");
            ProfileAboutBox.Focus();
            return;
        }

        SaveProfileButton.IsEnabled = false;
        ProfileEditStatusText.Text = UiPreferences.Get("ProfileSaving");
        try
        {
            var service = CreateStoreService();
            if (!string.Equals(username, _currentProfile.Username, StringComparison.OrdinalIgnoreCase)
                && !await service.IsUsernameAvailableAsync(username, _userId))
            {
                ProfileEditStatusText.Text = UiPreferences.Get("RegistrationUsernameTaken");
                ProfileUsernameBox.Focus();
                return;
            }

            var oldAvatarPath = _currentProfile.AvatarPath;
            var avatarPath = _removeAvatar ? null : _currentProfile.AvatarPath;
            if (_pendingAvatarBytes is not null && _pendingAvatarContentType is not null)
            {
                await service.UploadAvatarAsync(
                    _accessToken,
                    _userId,
                    _pendingAvatarBytes,
                    _pendingAvatarContentType);
                avatarPath = $"{_userId:D}/avatar";
            }

            await service.UpdateProfileAsync(_accessToken, _userId, username, about, avatarPath);
            Exception? avatarRemovalFailure = null;
            if (_removeAvatar && !string.IsNullOrWhiteSpace(oldAvatarPath))
            {
                try
                {
                    await service.DeleteAvatarAsync(_accessToken, _userId);
                }
                catch (Exception exception) when (IsExpectedStoreFailure(exception))
                {
                    avatarRemovalFailure = exception;
                }
            }

            var refreshedProfile = await service.LoadProfileAsync(_accessToken, _userId);
            _currentProfile = refreshedProfile;
            _canModerateScripts = refreshedProfile.RoleTag == "Admin" && _canModerateScripts;
            _pendingAvatarBytes = null;
            _pendingAvatarContentType = null;
            _removeAvatar = false;
            UpdateProfileHeader(refreshedProfile);
            foreach (var product in _products.Where(product => product.AuthorId == _userId))
            {
                product.AuthorName = refreshedProfile.Username;
            }

            _productsView?.Refresh();
            UpdateAccountControls();
            if (avatarRemovalFailure is null)
            {
                AppNotificationService.Show(
                    UiPreferences.Get("ProfileSaved"),
                    NotificationLevel.Success,
                    UiPreferences.Get("ProfileEditTitle"));
            }
            else
            {
                AppNotificationService.Show(
                    $"{UiPreferences.Get("ProfileSaved")}\n{UiPreferences.Get("AvatarDeleteFailed")}\n{avatarRemovalFailure.Message}",
                    NotificationLevel.Warning,
                    UiPreferences.Get("ProfileEditTitle"));
            }

            ShowContentView(ProfileView, showSearch: false);
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            ProfileEditStatusText.Text = $"{UiPreferences.Get("ProfileSaveFailed")}\n{exception.Message}";
        }
        finally
        {
            SaveProfileButton.IsEnabled = true;
        }
    }

    private async Task OpenAdminPanelAsync()
    {
        if (!_canManageRoles || string.IsNullOrWhiteSpace(_accessToken))
        {
            AppNotificationService.Show(
                UiPreferences.Get("AdminPanelForbidden"),
                NotificationLevel.Error,
                UiPreferences.Get("AdminPanelTitle"));
            return;
        }

        ShowContentView(AdminView, showSearch: false);
        AdminStatusText.Text = UiPreferences.Get("ProfileLoading");
        ProfileAdminButton.IsEnabled = false;
        try
        {
            var profiles = await CreateStoreService().LoadProfilesForAdminAsync(_accessToken);
            _adminProfiles.Clear();
            foreach (var profile in profiles)
            {
                _adminProfiles.Add(profile);
            }

            AdminUserBox.SelectedIndex = _adminProfiles.Count > 0 ? 0 : -1;
            AdminStatusText.Text = string.Empty;
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            AdminStatusText.Text = $"{UiPreferences.Get("ProfileLoadFailed")}\n{exception.Message}";
        }
        finally
        {
            ProfileAdminButton.IsEnabled = true;
        }
    }

    private void AdminUserBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AdminUserBox.SelectedItem is not SupabaseProfile profile)
        {
            return;
        }

        AdminRoleBox.SelectedIndex = profile.RoleTag == "Admin" ? 1 : 0;
        AdminStatusText.Text = string.Empty;
    }

    private async void ApplyAdminRoleButton_Click(object sender, RoutedEventArgs e)
    {
        var accessToken = _accessToken;
        if (!_canManageRoles
            || string.IsNullOrWhiteSpace(accessToken)
            || AdminUserBox.SelectedItem is not SupabaseProfile profile
            || AdminRoleBox.SelectedItem is not ComboBoxItem { Tag: string role })
        {
            AdminStatusText.Text = UiPreferences.Get("AdminPanelForbidden");
            return;
        }

        ApplyAdminRoleButton.IsEnabled = false;
        try
        {
            var service = CreateStoreService();
            await service.SetProfileRoleAsync(accessToken, profile.UserId, role);
            AppNotificationService.Show(
                UiPreferences.Get("AdminRoleSaved"),
                NotificationLevel.Success,
                UiPreferences.Get("AdminPanelTitle"));
            await OpenAdminPanelAsync();
            if (profile.UserId == _userId)
            {
                var refreshedProfile = await service.LoadProfileAsync(accessToken, _userId);
                _currentProfile = refreshedProfile;
                _canModerateScripts = refreshedProfile.RoleTag == "Admin"
                    && await service.IsStoreAdminAsync(accessToken);
                _canManageRoles = await service.IsAppOwnerAsync(accessToken);
                UpdateAccountControls();
            }
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            AdminStatusText.Text = $"{UiPreferences.Get("AdminActionFailed")}\n{exception.Message}";
        }
        finally
        {
            ApplyAdminRoleButton.IsEnabled = true;
        }
    }

    private void AdminBackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentProfile is not null)
        {
            _ = OpenProfileAsync(_userId, fromProductDetails: false, isOwnProfile: true);
        }
        else
        {
            ShowContentView(CatalogView, showSearch: true);
        }
    }

    private void UpdateProfileHeader(SupabaseProfile profile)
    {
        _displayedProfile = profile;
        ProfileAvatarEllipse.ToolTip = string.Format(
            CultureInfo.CurrentCulture,
            UiPreferences.Get("PresenceTooltip"),
            profile.Username,
            UiPreferences.Get("PresenceLoading"));
        ProfileNameText.Text = profile.Username;
        ProfileAboutText.Text = string.IsNullOrWhiteSpace(profile.About)
            ? UiPreferences.Get("ProfileAboutEmpty")
            : profile.About;
        ProfileRoleText.Text = profile.RoleTag == "Admin"
            ? UiPreferences.Get("AdminRole")
            : UiPreferences.Get("PlayerRole");
        if (profile.RoleTag == "Admin")
        {
            ProfileRoleBadge.Background = new SolidColorBrush(Color.FromRgb(194, 55, 70));
            ProfileRoleText.Foreground = Brushes.White;
        }
        else
        {
            ProfileRoleBadge.SetResourceReference(Border.BackgroundProperty, "Theme.SurfaceBackground");
            ProfileRoleText.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextSecondary");
        }

        var fallback = (Brush)FindResource("Theme.Accent");
        if (string.IsNullOrWhiteSpace(profile.AvatarPath))
        {
            SetAvatarBrush(
                ProfileAvatarEllipse,
                ProfileAvatarText,
                fallback,
                profile.Username);
        }
        else
        {
            var image = new BitmapImage(CreateStoreService().GetAvatarUri(profile));
            SetAvatarBrush(
                ProfileAvatarEllipse,
                ProfileAvatarText,
                new ImageBrush(image) { Stretch = Stretch.UniformToFill },
                profile.Username);
        }

        ProfileEditButton.Visibility = _profileIsOwn ? Visibility.Visible : Visibility.Collapsed;
        ProfileSignOutButton.Visibility = _profileIsOwn && !string.IsNullOrWhiteSpace(_accessToken)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ProfileModerationButton.Visibility = _profileIsOwn && profile.RoleTag == "Admin"
            ? Visibility.Visible
            : Visibility.Collapsed;
        ProfileAdminButton.Visibility = _profileIsOwn && _canManageRoles
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateEditorAvatarPreview()
    {
        if (_currentProfile is null)
        {
            return;
        }

        if (_pendingAvatarBytes is not null)
        {
            var frame = CreateBitmapFrame(_pendingAvatarBytes);
            SetAvatarBrush(
                EditAvatarEllipse,
                EditAvatarText,
                new ImageBrush(frame) { Stretch = Stretch.UniformToFill },
                _currentProfile.Username);
        }
        else if (!_removeAvatar && !string.IsNullOrWhiteSpace(_currentProfile.AvatarPath))
        {
            var image = new BitmapImage(CreateStoreService().GetAvatarUri(_currentProfile));
            SetAvatarBrush(
                EditAvatarEllipse,
                EditAvatarText,
                new ImageBrush(image) { Stretch = Stretch.UniformToFill },
                _currentProfile.Username);
        }
        else
        {
            SetAvatarBrush(
                EditAvatarEllipse,
                EditAvatarText,
                (Brush)FindResource("Theme.Accent"),
                _currentProfile.Username);
        }
    }

    private static BitmapFrame CreateBitmapFrame(byte[] bytes)
    {
        using var metadataStream = new MemoryStream(bytes);
        var metadataDecoder = BitmapDecoder.Create(
            metadataStream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.None);
        var metadataFrame = metadataDecoder.Frames.FirstOrDefault()
            ?? throw new InvalidDataException("Выбранный файл не содержит изображения.");
        if (metadataFrame.PixelWidth > 2048 || metadataFrame.PixelHeight > 2048)
        {
            throw new InvalidDataException(UiPreferences.Get("AvatarInvalid"));
        }

        using var imageStream = new MemoryStream(bytes);
        var imageDecoder = BitmapDecoder.Create(
            imageStream,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        return imageDecoder.Frames.FirstOrDefault()
            ?? throw new InvalidDataException("Выбранный файл не содержит изображения.");
    }

    private static void SetAvatarBrush(
        Ellipse avatar,
        TextBlock fallbackText,
        Brush brush,
        string? username = null)
    {
        avatar.Fill = brush;
        fallbackText.Text = string.IsNullOrWhiteSpace(username)
            ? string.Empty
            : username[..1].ToUpper(CultureInfo.CurrentCulture);
        fallbackText.Visibility = brush is ImageBrush ? Visibility.Collapsed : Visibility.Visible;
    }

    private static bool IsValidUsername(string username)
    {
        if (username.Length is < 3 or > 24 || username != username.Trim())
        {
            return false;
        }

        return username.All(character =>
            char.IsLetterOrDigit(character)
            || character is ' ' or '.' or '-' or '_');
    }

    private void ShowContentView(UIElement view, bool showSearch)
    {
        foreach (var contentView in new UIElement[]
        {
            CatalogView,
            ProductDetailsView,
            AccountView,
            PublishScriptView,
            MyScriptsView,
            ModerationView,
            ProfileView,
            ProfileEditView,
            AdminView
        })
        {
            contentView.Visibility = ReferenceEquals(contentView, view)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        SearchAndCategories.Visibility = showSearch ? Visibility.Visible : Visibility.Collapsed;
        SetPresenceActivity(view switch
        {
            var current when ReferenceEquals(current, AccountView) => "account",
            var current when ReferenceEquals(current, PublishScriptView) => "publishing",
            var current when ReferenceEquals(current, MyScriptsView) => "scripts",
            var current when ReferenceEquals(current, ModerationView) => "moderation",
            var current when ReferenceEquals(current, AdminView) => "admin",
            var current when ReferenceEquals(current, ProfileView) || ReferenceEquals(current, ProfileEditView) => "profile",
            _ => "store"
        });
        ShowView(view);
    }

    private async Task RefreshPresenceAsync()
    {
        var accessToken = _accessToken;
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return;
        }

        try
        {
            await CreateStoreService().SetMyPresenceAsync(accessToken, _presenceActivity);
            _presenceFailureNotified = false;
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            if (!_presenceFailureNotified)
            {
                AppNotificationService.Show(
                    $"{UiPreferences.Get("PresenceUpdateFailed")}\n{exception.Message}",
                    NotificationLevel.Warning,
                    UiPreferences.Get("PresenceTitle"));
                _presenceFailureNotified = true;
            }
        }
    }

    private async void ProfileAvatar_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var profile = _displayedProfile;
        var accessToken = _accessToken;
        if (profile is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(accessToken))
        {
            ProfileAvatarEllipse.ToolTip = string.Format(
                CultureInfo.CurrentCulture,
                UiPreferences.Get("PresenceTooltip"),
                profile.Username,
                UiPreferences.Get("PresenceSignInRequired"));
            return;
        }

        if (_profilePresenceUserId == profile.UserId
            && DateTimeOffset.UtcNow - _profilePresenceFetchedAt < TimeSpan.FromSeconds(15))
        {
            return;
        }

        try
        {
            var presence = await CreateStoreService().LoadPlayerPresenceAsync(accessToken, profile.UserId);
            var activity = presence is { IsOnline: true }
                ? UiPreferences.Get($"Activity_{presence.Activity}")
                : UiPreferences.Get("PresenceOffline");
            if (presence is { IsOnline: true })
            {
                activity = $"{UiPreferences.Get("PresenceOnline")} · {activity}";
            }

            ProfileAvatarEllipse.ToolTip = string.Format(
                CultureInfo.CurrentCulture,
                UiPreferences.Get("PresenceTooltip"),
                profile.Username,
                activity);
            ProfileOnlineDot.Visibility = presence is { IsOnline: true }
                ? Visibility.Visible
                : Visibility.Collapsed;
            _profilePresenceUserId = profile.UserId;
            _profilePresenceFetchedAt = DateTimeOffset.UtcNow;
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            ProfileOnlineDot.Visibility = Visibility.Collapsed;
            ProfileAvatarEllipse.ToolTip = string.Format(
                CultureInfo.CurrentCulture,
                UiPreferences.Get("PresenceTooltip"),
                profile.Username,
                UiPreferences.Get("PresenceUnavailable"));
        }
    }

    private static string FormatAuthorLabel(Guid authorId)
    {
        var shortId = authorId.ToString("N")[..6].ToUpperInvariant();
        return $"{UiPreferences.Get("AuthorPrefix")}{shortId}";
    }

    private bool FilterProduct(object item)
    {
        if (item is not StoreProduct product)
        {
            return false;
        }

        var query = SearchBox.Text.Trim();
        return query.Length == 0
            || product.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || product.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || product.AuthorLabel.Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }

    private void ShowProduct(StoreProduct product)
    {
        _selectedProduct = product;
        _storeSocialSummary = new StoreSocialSummary(0, 0, 0, null);
        _editingStoreCommentId = null;
        StoreCommentBox.Clear();
        _storeComments.Clear();
        ProductNameText.Text = product.Name;
        AuthorProfileButton.Content =
            $"{UiPreferences.Get("ViewAuthorProfile")} · {product.AuthorName ?? product.AuthorShortId}";
        ProductDescriptionText.Text = product.Description;
        ProductVersionText.Text = $"{UiPreferences.Get("VersionLabel")}: {product.Version}";
        PublishedAtText.Text = product.PublishedAt.ToString("d", CultureInfo.CurrentCulture);
        UpdatedAtText.Text = product.UpdatedAt.ToString("d", CultureInfo.CurrentCulture);
        ProductTrustText.Text = product.VerificationLabel;
        CodePreviewBox.Text = product.Code;
        StoreSocialStatusText.Text = string.Empty;
        InstallProductButton.IsEnabled = true;
        UpdateProductManagementControls();
        UpdateSocialControls();
    }

    private async Task LoadProductSocialAsync(Guid scriptId)
    {
        if (_selectedProduct?.Id != scriptId)
        {
            return;
        }

        _isSocialBusy = true;
        StoreSocialStatusText.Text = UiPreferences.Get("StoreSocialLoading");
        UpdateSocialControls();
        try
        {
            var service = CreateStoreService();
            var summaryTask = service.LoadStoreScriptSocialSummaryAsync(scriptId, _accessToken);
            var commentsTask = service.LoadStoreScriptCommentsAsync(scriptId, _accessToken);
            await Task.WhenAll(summaryTask, commentsTask);
            if (_selectedProduct?.Id != scriptId)
            {
                return;
            }

            _storeSocialSummary = await summaryTask;
            if (_selectedProduct is not null)
            {
                _selectedProduct.LikeCount = _storeSocialSummary.LikeCount;
                ProductCards.Items.Refresh();
            }

            _storeComments.Clear();
            var viewerId = _userId;
            foreach (var comment in await commentsTask)
            {
                _storeComments.Add(comment with
                {
                    IsMine = viewerId != Guid.Empty && comment.UserId == viewerId
                });
            }

            StoreSocialStatusText.Text = string.Empty;
            UpdateSocialControls();
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            if (_selectedProduct?.Id != scriptId)
            {
                return;
            }

            StoreSocialStatusText.Text = UiPreferences.Get("StoreSocialLoadFailed");
            AppNotificationService.Show(
                $"{UiPreferences.Get("StoreSocialLoadFailed")}\n\n{GetStoreSocialFailureDetails(exception)}",
                NotificationLevel.Warning,
                UiPreferences.Get("StoreDiscussionTitle"));
        }
        finally
        {
            _isSocialBusy = false;
            if (_selectedProduct?.Id == scriptId)
            {
                UpdateSocialControls();
            }
        }
    }

    private async Task SetStoreReactionAsync(short reactionValue)
    {
        var product = _selectedProduct;
        var accessToken = _accessToken;
        if (product is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(accessToken))
        {
            ShowAccountView(register: false, returnToProductAfterAuth: true);
            return;
        }

        var reaction = _storeSocialSummary.MyReaction == reactionValue
            ? (short)0
            : reactionValue;
        _isSocialBusy = true;
        StoreSocialStatusText.Text = UiPreferences.Get("StoreSocialSaving");
        UpdateSocialControls();
        try
        {
            await CreateStoreService().SetStoreScriptReactionAsync(
                accessToken,
                product.Id,
                reaction);
            await LoadProductSocialAsync(product.Id);
        }
        catch (Exception exception) when (IsExpectedStoreFailure(exception))
        {
            StoreSocialStatusText.Text = UiPreferences.Get("StoreSocialActionFailed");
            AppNotificationService.Show(
                $"{UiPreferences.Get("StoreSocialActionFailed")}\n\n{GetStoreSocialFailureDetails(exception)}",
                NotificationLevel.Error,
                UiPreferences.Get("StoreDiscussionTitle"));
        }
        finally
        {
            _isSocialBusy = false;
            UpdateSocialControls();
        }
    }

    private void UpdateSocialControls()
    {
        var isConfigured = !string.IsNullOrWhiteSpace(_projectUrl)
            && !string.IsNullOrWhiteSpace(_publishableKey);
        var isSignedIn = !string.IsNullOrWhiteSpace(_accessToken);
        StoreSocialAuthPrompt.Visibility = isConfigured && !isSignedIn
            ? Visibility.Visible
            : Visibility.Collapsed;
        StoreCommentEditor.Visibility = isConfigured && isSignedIn
            ? Visibility.Visible
            : Visibility.Collapsed;
        var editingComment = _editingStoreCommentId.HasValue;
        StoreCommentPromptText.Text = UiPreferences.Get(
            editingComment ? "StoreCommentEditPrompt" : "StoreCommentPrompt");
        PostStoreCommentButton.Content = UiPreferences.Get(
            editingComment ? "StoreCommentSave" : "StorePostComment");
        CancelStoreCommentEditButton.Visibility = editingComment
            ? Visibility.Visible
            : Visibility.Collapsed;
        CancelStoreCommentEditButton.IsEnabled = isSignedIn && !_isSocialBusy;
        StoreLikeButton.IsEnabled = isConfigured && !_isSocialBusy;
        StoreDislikeButton.IsEnabled = isConfigured && !_isSocialBusy;
        PostStoreCommentButton.IsEnabled = isConfigured && isSignedIn && !_isSocialBusy;
        StoreLikeButton.Style = (Style)FindResource(
            _storeSocialSummary.MyReaction == 1 ? "ActionButton" : "QuietButton");
        StoreDislikeButton.Style = (Style)FindResource(
            _storeSocialSummary.MyReaction == -1 ? "ActionButton" : "QuietButton");
        StoreCommentCountText.Text = string.Format(
            CultureInfo.CurrentCulture,
            UiPreferences.Get("StoreCommentCount"),
            _storeSocialSummary.CommentCount);
        StoreLikeCountText.Text = _storeSocialSummary.LikeCount.ToString(CultureInfo.CurrentCulture);
        StoreDislikeCountText.Text = _storeSocialSummary.DislikeCount.ToString(CultureInfo.CurrentCulture);
        StoreCommentsEmptyText.Visibility = _storeComments.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        StoreCommentsList.Visibility = _storeComments.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void UpdateCatalogSummary()
    {
        var count = _productsView?.Cast<object>().Count() ?? 0;
        ProductCountText.Text = count.ToString(CultureInfo.CurrentCulture);

        var connectionMissing = string.IsNullOrWhiteSpace(_projectUrl)
            || string.IsNullOrWhiteSpace(_publishableKey);
        StoreEmptyState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchLoadingIndicator.Visibility = _isLoading ? Visibility.Visible : Visibility.Collapsed;
        if (_isLoading)
        {
            EmptyStoreText.Text = UiPreferences.Get("StoreLoading");
        }
        else if (_loadError is not null)
        {
            EmptyStoreText.Text = $"{UiPreferences.Get("StoreLoadFailed")}\n\n{_loadError}";
        }
        else if (connectionMissing)
        {
            EmptyStoreText.Text = UiPreferences.Get("StoreConnectionMissing");
        }
        else if (_products.Count == 0)
        {
            EmptyStoreText.Text = UiPreferences.Get("StoreEmpty");
        }
        else
        {
            EmptyStoreText.Text = UiPreferences.Get("StoreNoMatches");
        }

    }

    private static string GetCatalogDuplicateKey(StoreProduct product)
    {
        var name = product.Name.Trim().ToUpperInvariant();
        var description = product.Description.Trim().ToUpperInvariant();
        var code = product.Code.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        return string.Concat(name, "\0", description, "\0", code);
    }

    private static void ShowView(UIElement view)
    {
        view.Visibility = Visibility.Visible;
        var transform = new TranslateTransform(0, 8);
        view.RenderTransform = transform;
        view.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        transform.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
    }
}
