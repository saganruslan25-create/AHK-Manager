using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AHKManager;

public sealed class SupabaseStoreService
{
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly Uri _projectUri;
    private readonly string _publishableKey;

    public SupabaseStoreService(string projectUrl, string publishableKey)
    {
        if (!Uri.TryCreate(projectUrl, UriKind.Absolute, out var projectUri)
            || projectUri.Scheme != Uri.UriSchemeHttps
            || projectUri.AbsolutePath != "/")
        {
            throw new ArgumentException("Укажи корректный HTTPS Project URL Supabase.", nameof(projectUrl));
        }

        if (!publishableKey.StartsWith("sb_publishable_", StringComparison.Ordinal)
            || publishableKey.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("Нужен публичный ключ Supabase формата sb_publishable_….", nameof(publishableKey));
        }

        _projectUri = projectUri;
        _publishableKey = publishableKey;
    }

    public Task<IReadOnlyList<StoreProduct>> LoadApprovedScriptsAsync(
        CancellationToken cancellationToken = default)
    {
        return LoadScriptsAsync("moderation_status=eq.approved", includeCode: true, cancellationToken);
    }

    public Task<IReadOnlyList<StoreProduct>> LoadApprovedScriptsByIdsAsync(
        IReadOnlyCollection<Guid> scriptIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scriptIds);
        if (scriptIds.Count > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(scriptIds), "За один запит можна передати не більше 100 скриптів.");
        }

        var requestedIds = scriptIds.Distinct().ToArray();
        if (requestedIds.Any(id => id == Guid.Empty))
        {
            throw new ArgumentException("Ідентифікатори скриптів мають бути заповнені.", nameof(scriptIds));
        }
        if (requestedIds.Length == 0)
        {
            return Task.FromResult<IReadOnlyList<StoreProduct>>(Array.Empty<StoreProduct>());
        }

        var idsFilter = $"id=in.({string.Join(",", requestedIds.Select(id => id.ToString("D")))})";
        return LoadScriptsAsync(
            $"{idsFilter}&moderation_status=eq.approved",
            includeCode: true,
            cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, long>> LoadStoreScriptLikeCountsAsync(
        IReadOnlyCollection<Guid> scriptIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scriptIds);
        if (scriptIds.Count > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(scriptIds), "За один запит можна передати не більше 100 скриптів.");
        }

        var requestedIds = scriptIds.Distinct().ToArray();
        if (requestedIds.Any(id => id == Guid.Empty))
        {
            throw new ArgumentException("Ідентифікатори скриптів мають бути заповнені.", nameof(scriptIds));
        }
        if (requestedIds.Length == 0)
        {
            return new Dictionary<Guid, long>();
        }

        using var request = CreateRequest(
            HttpMethod.Post,
            "rest/v1/rpc/get_store_script_social_counts");
        request.Content = JsonContent.Create(new { target_script_ids = requestedIds });
        var responseBody = await SendAsync(request, cancellationToken);
        var rows = JsonSerializer.Deserialize<List<StoreScriptLikeCountRow>>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул некорректную статистику лайков.");
        var requestedIdSet = new HashSet<Guid>(requestedIds);
        var counts = new Dictionary<Guid, long>();
        foreach (var row in rows)
        {
            if (row.ScriptId == Guid.Empty
                || !requestedIdSet.Contains(row.ScriptId)
                || row.LikeCount < 0
                || !counts.TryAdd(row.ScriptId, row.LikeCount))
            {
                throw new InvalidDataException("Supabase вернул некорректную статистику лайков.");
            }
        }

        return counts;
    }

    public Task<IReadOnlyList<StoreProduct>> LoadPublicAuthorScriptsAsync(
        Guid authorId,
        CancellationToken cancellationToken = default)
    {
        return LoadScriptsAsync(
            $"owner_id=eq.{authorId:D}&moderation_status=eq.approved",
            includeCode: false,
            cancellationToken);
    }

    public Task<IReadOnlyList<StoreProduct>> LoadMyScriptsAsync(
        string accessToken,
        Guid ownerId,
        CancellationToken cancellationToken = default)
    {
        return LoadScriptsAsync(
            $"owner_id=eq.{ownerId:D}",
            includeCode: true,
            cancellationToken,
            accessToken);
    }

    public Task<IReadOnlyList<StoreProduct>> LoadModerationQueueAsync(
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        return LoadScriptsAsync(
            "moderation_status=eq.pending",
            includeCode: true,
            cancellationToken,
            accessToken);
    }

    private async Task<IReadOnlyList<StoreProduct>> LoadScriptsAsync(
        string filters,
        bool includeCode,
        CancellationToken cancellationToken,
        string? accessToken = null)
    {
        var fields = includeCode
            ? "id,owner_id,name,description,code,ahk_version,is_verified,moderation_status,created_at,updated_at"
            : "id,owner_id,name,description,ahk_version,is_verified,moderation_status,created_at,updated_at";
        var requestUri = new Uri(
            _projectUri,
            $"rest/v1/store_scripts?select={fields}&{filters}&order=created_at.desc&limit=100");
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Add("apikey", _publishableKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken ?? _publishableKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await HttpClient.SendAsync(request, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Supabase вернул {(int)response.StatusCode} ({response.ReasonPhrase}): {responseBody}");
        }

        var rows = JsonSerializer.Deserialize<List<StoreScriptRow>>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул пустой или некорректный ответ.");

        return rows.Select(row => new StoreProduct
        {
            Id = row.Id,
            AuthorId = row.OwnerId,
            Name = row.Name,
            Description = row.Description,
            VersionKey = row.AhkVersion switch
            {
                "v1" => "AhkV1",
                "v2" => "AhkV2",
                _ => throw new InvalidDataException($"Неизвестная версия AutoHotkey: {row.AhkVersion}")
            },
            PublishedAt = row.CreatedAt,
            UpdatedAt = row.UpdatedAt ?? row.CreatedAt,
            Code = row.Code,
            IsVerified = row.IsVerified,
            ModerationStatus = row.ModerationStatus
        }).ToArray();
    }

    public async Task<SupabaseAuthSession?> SignUpAsync(
        string email,
        string password,
        string username,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "auth/v1/signup");
        request.Content = JsonContent.Create(new
        {
            email,
            password,
            data = new { username }
        });
        var responseBody = await SendAsync(request, cancellationToken);
        var response = JsonSerializer.Deserialize<AuthResponse>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул пустой ответ при регистрации.");

        return CreateSession(response);
    }

    public async Task<bool> IsUsernameAvailableAsync(
        string username,
        Guid? excludingUserId = null,
        CancellationToken cancellationToken = default)
    {
        var encodedUsername = Uri.EscapeDataString(username);
        var excludedUserFilter = excludingUserId.HasValue
            ? $"&id=neq.{excludingUserId.Value:D}"
            : string.Empty;
        using var request = CreateRequest(
            HttpMethod.Get,
            $"rest/v1/profiles?select=id&username=ilike.{encodedUsername}{excludedUserFilter}&limit=1");
        var responseBody = await SendAsync(request, cancellationToken);
        var rows = JsonSerializer.Deserialize<List<ProfileIdRow>>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул некорректный ответ при проверке ника.");
        return rows.Count == 0;
    }

    public async Task<SupabaseProfile> LoadPublicProfileAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Get,
            $"rest/v1/profiles?select=id,username,about,avatar_path,role_tag,updated_at&id=eq.{userId:D}&limit=1");
        var responseBody = await SendAsync(request, cancellationToken);
        var rows = JsonSerializer.Deserialize<List<ProfileRow>>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул некорректный ответ публичного профиля.");
        var profile = rows.SingleOrDefault()
            ?? throw new InvalidDataException("Публичный профиль не найден.");
        return ToProfile(profile);
    }

    public async Task<IReadOnlyList<SupabaseProfile>> LoadPublicProfilesAsync(
        IEnumerable<Guid> userIds,
        CancellationToken cancellationToken = default)
    {
        var ids = userIds.Distinct().Take(100).ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        var encodedIds = Uri.EscapeDataString(string.Join(",", ids.Select(id => id.ToString("D"))));
        using var request = CreateRequest(
            HttpMethod.Get,
            $"rest/v1/profiles?select=id,username,about,avatar_path,role_tag,updated_at&id=in.({encodedIds})");
        var responseBody = await SendAsync(request, cancellationToken);
        var rows = JsonSerializer.Deserialize<List<ProfileRow>>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул некорректный список публичных профилей.");
        return rows.Select(ToProfile).ToArray();
    }

    public async Task<SupabaseProfile> LoadProfileAsync(
        string accessToken,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Get,
            $"rest/v1/profiles?select=id,username,about,avatar_path,role_tag,updated_at&id=eq.{userId:D}&limit=1",
            accessToken);
        var responseBody = await SendAsync(request, cancellationToken);
        var rows = JsonSerializer.Deserialize<List<ProfileRow>>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул некорректный ответ профиля.");
        var profile = rows.SingleOrDefault()
            ?? throw new InvalidDataException("Профиль не найден. Проверь, что SQL-настройка профилей выполнена.");
        return ToProfile(profile);
    }

    public async Task SetMyPresenceAsync(
        string accessToken,
        string activity,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "rest/v1/rpc/set_my_presence", accessToken);
        request.Content = JsonContent.Create(new { new_activity = activity });
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task ClearMyPresenceAsync(
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "rest/v1/rpc/clear_my_presence", accessToken);
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task<SupabasePlayerPresence?> LoadPlayerPresenceAsync(
        string accessToken,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Get,
            $"rest/v1/player_presence?select=user_id,activity,last_seen_at&user_id=eq.{userId:D}&limit=1",
            accessToken);
        var responseBody = await SendAsync(request, cancellationToken);
        var rows = JsonSerializer.Deserialize<List<PlayerPresenceRow>>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул некорректный статус игрока.");
        var row = rows.SingleOrDefault();
        return row is null
            ? null
            : new SupabasePlayerPresence(row.UserId, row.Activity, row.LastSeenAt);
    }

    public async Task UpdateProfileAsync(
        string accessToken,
        Guid userId,
        string username,
        string about,
        string? avatarPath,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Patch,
            $"rest/v1/profiles?id=eq.{userId:D}",
            accessToken);
        request.Headers.TryAddWithoutValidation("Prefer", "return=minimal");
        request.Content = JsonContent.Create(new
        {
            username,
            about,
            avatar_path = avatarPath
        });
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task UploadAvatarAsync(
        string accessToken,
        Guid userId,
        byte[] content,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        var path = $"storage/v1/object/profile-avatars/{userId:D}/avatar";
        using var request = CreateRequest(HttpMethod.Post, path, accessToken);
        request.Headers.TryAddWithoutValidation("x-upsert", "true");
        request.Content = new ByteArrayContent(content);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task DeleteAvatarAsync(
        string accessToken,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Delete,
            $"storage/v1/object/profile-avatars/{userId:D}/avatar",
            accessToken);
        _ = await SendAsync(request, cancellationToken);
    }

    public Uri GetAvatarUri(SupabaseProfile profile)
    {
        return GetAvatarUri(profile.UserId, profile.UpdatedAt);
    }

    public Uri GetAvatarUri(Guid userId, DateTimeOffset? updatedAt)
    {
        var path = $"storage/v1/object/public/profile-avatars/{userId:D}/avatar";
        var version = updatedAt is { } timestamp && timestamp != default
            ? timestamp.Ticks
            : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return new Uri(_projectUri, $"{path}?v={version}");
    }

    public async Task<bool> IsAppOwnerAsync(
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "rest/v1/rpc/is_app_owner", accessToken);
        request.Content = JsonContent.Create(new { });
        var responseBody = await SendAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<bool>(responseBody, JsonOptions);
    }

    public async Task<bool> IsStoreAdminAsync(
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "rest/v1/rpc/is_store_admin", accessToken);
        request.Content = JsonContent.Create(new { });
        var responseBody = await SendAsync(request, cancellationToken);
        return JsonSerializer.Deserialize<bool>(responseBody, JsonOptions);
    }

    public async Task<IReadOnlyList<SupabaseProfile>> LoadProfilesForAdminAsync(
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Get,
            "rest/v1/profiles?select=id,username,about,avatar_path,role_tag,updated_at&order=username.asc&limit=200",
            accessToken);
        var responseBody = await SendAsync(request, cancellationToken);
        var rows = JsonSerializer.Deserialize<List<ProfileRow>>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул некорректный список профилей.");
        return rows.Select(ToProfile).ToArray();
    }

    public async Task SetProfileRoleAsync(
        string accessToken,
        Guid userId,
        string role,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "rest/v1/rpc/set_profile_role", accessToken);
        request.Content = JsonContent.Create(new
        {
            target_user_id = userId,
            new_role = role
        });
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task<SupabaseAuthSession> SignInAsync(
        string email,
        string password,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "auth/v1/token?grant_type=password");
        request.Content = JsonContent.Create(new { email, password });
        var responseBody = await SendAsync(request, cancellationToken);
        var response = JsonSerializer.Deserialize<AuthResponse>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул пустой ответ при входе.");

        return CreateSession(response)
            ?? throw new InvalidDataException("Supabase не выдал сеанс входа.");
    }

    public async Task<SupabaseAuthSession> RefreshSessionAsync(
        string refreshToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            throw new ArgumentException("Refresh token не может быть пустым.", nameof(refreshToken));
        }

        using var request = CreateRequest(HttpMethod.Post, "auth/v1/token?grant_type=refresh_token");
        request.Content = JsonContent.Create(new { refresh_token = refreshToken });
        var responseBody = await SendAsync(request, cancellationToken);
        var response = JsonSerializer.Deserialize<AuthResponse>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул пустой ответ при обновлении сеанса.");
        var session = CreateSession(response)
            ?? throw new InvalidDataException("Supabase не обновил сеанс входа.");
        return string.IsNullOrWhiteSpace(session.RefreshToken)
            ? session with { RefreshToken = refreshToken }
            : session;
    }

    public async Task RequestAdminMagicLinkAsync(
        string email,
        CancellationToken cancellationToken = default)
    {
        var redirectTo = Uri.EscapeDataString(AuthCallbackProtocol.RedirectUri.AbsoluteUri);
        using var request = CreateRequest(
            HttpMethod.Post,
            $"auth/v1/otp?redirect_to={redirectTo}");
        request.Content = JsonContent.Create(new
        {
            email,
            create_user = false
        });
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task<SupabaseAuthSession> GetSessionFromAccessTokenAsync(
        string accessToken,
        string? refreshToken = null,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Get, "auth/v1/user", accessToken);
        var responseBody = await SendAsync(request, cancellationToken);
        var user = JsonSerializer.Deserialize<AuthUser>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул пустой профиль пользователя.");
        if (user.Id == Guid.Empty)
        {
            throw new InvalidDataException("В ответе Supabase отсутствует идентификатор пользователя.");
        }

        return new SupabaseAuthSession(user.Id, user.Email ?? string.Empty, accessToken, refreshToken ?? string.Empty);
    }

    public async Task VerifyAdminEmailLinkAsync(
        string passwordAccessToken,
        string emailAccessToken,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(_projectUri, "functions/v1/verify-admin-email-otp"));
        request.Headers.Add("apikey", _publishableKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", emailAccessToken);
        request.Content = JsonContent.Create(new { password_access_token = passwordAccessToken });
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task<IReadOnlyList<StoreNotification>> LoadStoreNotificationsAsync(
        string accessToken,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Get,
            $"rest/v1/store_notifications?select=id,notification_type,script_name,created_at,read_at&user_id=eq.{userId:D}&order=created_at.desc&limit=100",
            accessToken);
        var responseBody = await SendAsync(request, cancellationToken);
        var rows = JsonSerializer.Deserialize<List<StoreNotificationRow>>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул некорректный список уведомлений.");

        return rows.Select(row => new StoreNotification(
            row.Id,
            row.NotificationType,
            row.ScriptName,
            row.CreatedAt,
            row.ReadAt)).ToArray();
    }

    public async Task MarkAllStoreNotificationsReadAsync(
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Post,
            "rest/v1/rpc/mark_store_notifications_read",
            accessToken);
        request.Content = JsonContent.Create(new { });
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task<StoreSocialSummary> LoadStoreScriptSocialSummaryAsync(
        Guid scriptId,
        string? accessToken = null,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Post,
            "rest/v1/rpc/get_store_script_social_summary",
            accessToken);
        request.Content = JsonContent.Create(new { target_script_id = scriptId });
        var responseBody = await SendAsync(request, cancellationToken);
        var rows = JsonSerializer.Deserialize<List<StoreSocialSummaryRow>>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул некорректную статистику публикации.");
        var row = rows.SingleOrDefault()
            ?? throw new InvalidDataException("Статистика публикации не найдена.");

        if (row.CommentCount < 0
            || row.LikeCount < 0
            || row.DislikeCount < 0
            || row.MyReaction is not (null or -1 or 1))
        {
            throw new InvalidDataException("Supabase вернул некорректную статистику публикации.");
        }

        return new StoreSocialSummary(
            row.CommentCount,
            row.LikeCount,
            row.DislikeCount,
            row.MyReaction);
    }

    public async Task<IReadOnlyList<StoreComment>> LoadStoreScriptCommentsAsync(
        Guid scriptId,
        string? accessToken = null,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(
            HttpMethod.Post,
            "rest/v1/rpc/load_store_script_comments",
            accessToken);
        request.Content = JsonContent.Create(new { target_script_id = scriptId });
        var responseBody = await SendAsync(request, cancellationToken);
        var rows = JsonSerializer.Deserialize<List<StoreCommentRow>>(responseBody, JsonOptions)
            ?? throw new InvalidDataException("Supabase вернул некорректный список комментариев.");

        return rows.Select(row =>
        {
            if (row.Id == Guid.Empty
                || row.UserId == Guid.Empty
                || string.IsNullOrWhiteSpace(row.Username)
                || string.IsNullOrWhiteSpace(row.Body)
                || row.Body.Length > 1000)
            {
                throw new InvalidDataException("Supabase вернул некорректный комментарий.");
            }

            var avatarUri = string.IsNullOrWhiteSpace(row.AvatarPath)
                ? null
                : GetAvatarUri(row.UserId, row.AvatarUpdatedAt);
            return new StoreComment(
                row.Id,
                row.UserId,
                row.Username,
                row.Body,
                row.CreatedAt,
                avatarUri);
        }).ToArray();
    }

    public async Task AddStoreScriptCommentAsync(
        string accessToken,
        Guid scriptId,
        string body,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Trim().Length > 1000)
        {
            throw new ArgumentException("Комментарий должен содержать от 1 до 1000 символов.", nameof(body));
        }

        using var request = CreateRequest(
            HttpMethod.Post,
            "rest/v1/rpc/add_store_script_comment",
            accessToken);
        request.Content = JsonContent.Create(new
        {
            target_script_id = scriptId,
            comment_body = body
        });
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task UpdateStoreScriptCommentAsync(
        string accessToken,
        Guid commentId,
        string body,
        CancellationToken cancellationToken = default)
    {
        if (commentId == Guid.Empty)
        {
            throw new ArgumentException("Нужен корректный идентификатор комментария.", nameof(commentId));
        }
        if (string.IsNullOrWhiteSpace(body) || body.Trim().Length > 1000)
        {
            throw new ArgumentException("Комментарий должен содержать от 1 до 1000 символов.", nameof(body));
        }

        using var request = CreateRequest(
            HttpMethod.Post,
            "rest/v1/rpc/update_store_script_comment",
            accessToken);
        request.Content = JsonContent.Create(new
        {
            target_comment_id = commentId,
            comment_body = body
        });
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task DeleteStoreScriptCommentAsync(
        string accessToken,
        Guid commentId,
        CancellationToken cancellationToken = default)
    {
        if (commentId == Guid.Empty)
        {
            throw new ArgumentException("Нужен корректный идентификатор комментария.", nameof(commentId));
        }

        using var request = CreateRequest(
            HttpMethod.Post,
            "rest/v1/rpc/delete_store_script_comment",
            accessToken);
        request.Content = JsonContent.Create(new { target_comment_id = commentId });
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task SetStoreScriptReactionAsync(
        string accessToken,
        Guid scriptId,
        short reaction,
        CancellationToken cancellationToken = default)
    {
        if (reaction is not (-1 or 0 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(reaction));
        }

        using var request = CreateRequest(
            HttpMethod.Post,
            "rest/v1/rpc/set_store_script_reaction",
            accessToken);
        request.Content = JsonContent.Create(new
        {
            target_script_id = scriptId,
            reaction_value = reaction
        });
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task SignOutAsync(
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "auth/v1/logout?scope=local", accessToken);
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task SubmitScriptAsync(
        string accessToken,
        Guid ownerId,
        string name,
        string description,
        string code,
        string ahkVersion,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "rest/v1/store_scripts", accessToken);
        request.Headers.TryAddWithoutValidation("Prefer", "return=minimal");
        request.Content = JsonContent.Create(new
        {
            owner_id = ownerId,
            name,
            description,
            code,
            ahk_version = ahkVersion
        });
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task UpdateOwnStoreScriptAsync(
        string accessToken,
        Guid scriptId,
        string name,
        string description,
        string code,
        string ahkVersion,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "rest/v1/rpc/update_own_store_script", accessToken);
        request.Content = JsonContent.Create(new
        {
            target_script_id = scriptId,
            new_name = name,
            new_description = description,
            new_code = code,
            new_ahk_version = ahkVersion
        });
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task ModerateStoreScriptAsync(
        string accessToken,
        Guid scriptId,
        string moderationStatus,
        bool isVerified,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "rest/v1/rpc/moderate_store_script", accessToken);
        request.Content = JsonContent.Create(new
        {
            target_script_id = scriptId,
            new_status = moderationStatus,
            mark_verified = isVerified
        });
        _ = await SendAsync(request, cancellationToken);
    }

    public async Task DeleteStoreScriptAsync(
        string accessToken,
        Guid scriptId,
        CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(HttpMethod.Post, "rest/v1/rpc/delete_store_script", accessToken);
        request.Content = JsonContent.Create(new { target_script_id = scriptId });
        _ = await SendAsync(request, cancellationToken);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path, string? accessToken = null)
    {
        var request = new HttpRequestMessage(method, new Uri(_projectUri, path));
        request.Headers.Add("apikey", _publishableKey);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            accessToken ?? _publishableKey);
        return request;
    }

    private static async Task<string> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        using var response = await HttpClient.SendAsync(request, cancellationToken);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Supabase вернул {(int)response.StatusCode} ({response.ReasonPhrase}): {responseBody}");
        }

        return responseBody;
    }

    private static SupabaseAuthSession? CreateSession(AuthResponse response)
    {
        if (string.IsNullOrWhiteSpace(response.AccessToken))
        {
            return null;
        }

        if (response.User is null || response.User.Id == Guid.Empty)
        {
            throw new InvalidDataException("В ответе Supabase отсутствует идентификатор пользователя.");
        }

        return new SupabaseAuthSession(
            response.User.Id,
            response.User.Email ?? string.Empty,
            response.AccessToken,
            response.RefreshToken ?? string.Empty);
    }

    private static SupabaseProfile ToProfile(ProfileRow row)
    {
        if (row.Id == Guid.Empty || string.IsNullOrWhiteSpace(row.Username))
        {
            throw new InvalidDataException("Supabase вернул неполный профиль.");
        }

        return new SupabaseProfile(
            row.Id,
            row.Username,
            row.About,
            row.AvatarPath,
            row.RoleTag == "Admin" ? "Admin" : "Player",
            row.UpdatedAt);
    }

    private sealed class ProfileIdRow
    {
        [JsonPropertyName("id")]
        public Guid Id { get; init; }
    }

    private sealed class PlayerPresenceRow
    {
        [JsonPropertyName("user_id")]
        public Guid UserId { get; init; }

        [JsonPropertyName("activity")]
        public string Activity { get; init; } = string.Empty;

        [JsonPropertyName("last_seen_at")]
        public DateTimeOffset LastSeenAt { get; init; }
    }

    private sealed class ProfileRow
    {
        [JsonPropertyName("id")]
        public Guid Id { get; init; }

        [JsonPropertyName("username")]
        public string Username { get; init; } = string.Empty;

        [JsonPropertyName("about")]
        public string About { get; init; } = string.Empty;

        [JsonPropertyName("avatar_path")]
        public string? AvatarPath { get; init; }

        [JsonPropertyName("role_tag")]
        public string RoleTag { get; init; } = "Player";

        [JsonPropertyName("updated_at")]
        public DateTimeOffset UpdatedAt { get; init; }
    }

    private sealed class StoreScriptRow
    {
        [JsonPropertyName("id")]
        public Guid Id { get; init; }

        [JsonPropertyName("owner_id")]
        public Guid OwnerId { get; init; }

        [JsonPropertyName("name")]
        public string Name { get; init; } = string.Empty;

        [JsonPropertyName("description")]
        public string Description { get; init; } = string.Empty;

        [JsonPropertyName("code")]
        public string Code { get; init; } = string.Empty;

        [JsonPropertyName("ahk_version")]
        public string AhkVersion { get; init; } = string.Empty;

        [JsonPropertyName("is_verified")]
        public bool IsVerified { get; init; }

        [JsonPropertyName("moderation_status")]
        public string ModerationStatus { get; init; } = "pending";

        [JsonPropertyName("created_at")]
        public DateTime CreatedAt { get; init; }

        [JsonPropertyName("updated_at")]
        public DateTime? UpdatedAt { get; init; }
    }

    private sealed class StoreNotificationRow
    {
        [JsonPropertyName("id")]
        public Guid Id { get; init; }

        [JsonPropertyName("notification_type")]
        public string NotificationType { get; init; } = string.Empty;

        [JsonPropertyName("script_name")]
        public string ScriptName { get; init; } = string.Empty;

        [JsonPropertyName("created_at")]
        public DateTimeOffset CreatedAt { get; init; }

        [JsonPropertyName("read_at")]
        public DateTimeOffset? ReadAt { get; init; }
    }

    private sealed class StoreSocialSummaryRow
    {
        [JsonPropertyName("comment_count")]
        public long CommentCount { get; init; }

        [JsonPropertyName("like_count")]
        public long LikeCount { get; init; }

        [JsonPropertyName("dislike_count")]
        public long DislikeCount { get; init; }

        [JsonPropertyName("my_reaction")]
        public short? MyReaction { get; init; }
    }

    private sealed class StoreScriptLikeCountRow
    {
        [JsonPropertyName("script_id")]
        public Guid ScriptId { get; init; }

        [JsonPropertyName("like_count")]
        public long LikeCount { get; init; }
    }

    private sealed class StoreCommentRow
    {
        [JsonPropertyName("id")]
        public Guid Id { get; init; }

        [JsonPropertyName("user_id")]
        public Guid UserId { get; init; }

        [JsonPropertyName("username")]
        public string Username { get; init; } = string.Empty;

        [JsonPropertyName("avatar_path")]
        public string? AvatarPath { get; init; }

        [JsonPropertyName("avatar_updated_at")]
        public DateTimeOffset? AvatarUpdatedAt { get; init; }

        [JsonPropertyName("body")]
        public string Body { get; init; } = string.Empty;

        [JsonPropertyName("created_at")]
        public DateTimeOffset CreatedAt { get; init; }
    }

    private sealed class AuthResponse
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; init; }

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; init; }

        [JsonPropertyName("user")]
        public AuthUser? User { get; init; }
    }

    private sealed class AuthUser
    {
        [JsonPropertyName("id")]
        public Guid Id { get; init; }

        [JsonPropertyName("email")]
        public string? Email { get; init; }
    }
}

public sealed record SupabaseAuthSession(
    Guid UserId,
    string Email,
    string AccessToken,
    string RefreshToken = "");

public sealed record SupabaseProfile(
    Guid UserId,
    string Username,
    string About,
    string? AvatarPath,
    string RoleTag,
    DateTimeOffset UpdatedAt);

public sealed record SupabasePlayerPresence(Guid UserId, string Activity, DateTimeOffset LastSeenAt)
{
    public bool IsOnline => DateTimeOffset.UtcNow - LastSeenAt <= TimeSpan.FromSeconds(90);
}
