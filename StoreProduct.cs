namespace AHKManager;

public sealed class StoreProduct
{
    public Guid Id { get; init; }
    public Guid AuthorId { get; init; }
    public string? AuthorName { get; set; }
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string VersionKey { get; init; } = "AhkV2";
    public DateTime PublishedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
    public string Code { get; init; } = string.Empty;
    public bool IsVerified { get; init; }
    public string ModerationStatus { get; init; } = "pending";
    public long LikeCount { get; set; }

    public string Version => UiPreferences.Get(VersionKey);
    public string VerificationLabel => UiPreferences.Get(IsVerified ? "VerifiedLabel" : "UnverifiedLabel");
    public string StatusLabel => UiPreferences.Get($"ModerationStatus_{ModerationStatus}");
    public string AuthorShortId => AuthorId.ToString("N")[..6].ToUpperInvariant();
    public string AuthorLabel => string.IsNullOrWhiteSpace(AuthorName)
        ? $"{UiPreferences.Get("AuthorPrefix")}{AuthorShortId}"
        : AuthorName;
}

public sealed record StoreNotification(
    Guid Id,
    string Type,
    string ScriptName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt)
{
    public string Message => string.Format(
        UiPreferences.Get($"Notification_{Type}"),
        ScriptName);
    public string CreatedAtLabel => CreatedAt.ToLocalTime().ToString("g");
    public bool IsUnread => ReadAt is null;
    public string ReadStatusLabel => UiPreferences.Get(IsUnread ? "NotificationUnread" : "NotificationRead");
}

public sealed record StoreComment(
    Guid Id,
    Guid UserId,
    string Username,
    string Body,
    DateTimeOffset CreatedAt,
    Uri? AvatarUri)
{
    public bool IsMine { get; init; }

    public string AvatarInitial => string.IsNullOrWhiteSpace(Username)
        ? "?"
        : Username[..1].ToUpperInvariant();

    public string CreatedAtLabel => CreatedAt.ToLocalTime().ToString("g");
}

public sealed record StoreSocialSummary(
    long CommentCount,
    long LikeCount,
    long DislikeCount,
    short? MyReaction);
