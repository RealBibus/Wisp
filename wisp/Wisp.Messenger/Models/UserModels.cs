namespace Wisp.Models;

public sealed record UserProfile(
    string Id,
    string Username,
    string Nickname,
    string Bio,
    string? AvatarUrl,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool Online = false,
    DateTimeOffset? LastSeenAt = null,
    string? AvatarDisplayUrl = null,
    string Status = "",
    DateTimeOffset? StatusUntil = null,
    string? BannerUrl = null,
    DateOnly? BirthDate = null,
    bool ShowBirthDate = false,
    bool IsBot = false);

public sealed record SessionItem(
    string Id,
    string? Device,
    string? Platform,
    string? Ip,
    string? City,
    string? UserAgent,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSeenAt,
    bool Current)
{
    public string Title => string.IsNullOrWhiteSpace(Device) ? "Unknown device" : Device!;
    public string PlatformText => string.IsNullOrWhiteSpace(Platform) ? string.Empty : Platform!;
    public string LocationText
    {
        get
        {
            string ip = Ip?.Trim() ?? string.Empty;
            string city = City?.Trim() ?? string.Empty;
            if (ip.Length == 0 && city.Length == 0) return string.Empty;
            if (ip.Length > 0 && city.Length > 0) return city + " · " + ip;
            return city.Length > 0 ? city : ip;
        }
    }
    public string LastSeenText => LastSeenAt is { } seen
        ? "Last seen " + seen.ToString("yyyy-MM-dd HH:mm")
        : "Last seen unknown";
    public string CreatedText => "Created " + CreatedAt.ToString("yyyy-MM-dd HH:mm");
}

public sealed record SessionListResponse(IReadOnlyList<SessionItem>? Items);

public sealed record BotItem(
    string Id,
    string? Name,
    string? Description,
    DateTimeOffset CreatedAt,
    string? BotUserId = null,
    string? Username = null,
    string? Greeting = null,
    string? Capabilities = null)
{
    public string Title => string.IsNullOrWhiteSpace(Name) ? "Unnamed bot" : Name!;
    public string CreatedText => "Created " + CreatedAt.ToString("yyyy-MM-dd HH:mm");
}

public sealed record BotListResponse(IReadOnlyList<BotItem>? Items);

public sealed record BotCreatedResponse(BotItem Bot, string? ApiKey);

public sealed record AuthResult(
    UserProfile User,
    string TokenType,
    string AccessToken,
    string RefreshToken,
    long ExpiresIn,
    DateTimeOffset ExpiresAt);

public sealed record UserEnvelope(UserProfile User);

public sealed record UserSearchResponse(IReadOnlyList<UserProfile> Users);

public sealed record GithubStart(
    string AuthorizeUrl,
    string State,
    DateTimeOffset ExpiresAt);

public sealed record GithubPoll(
    string Status,
    AuthResult? Auth);

public sealed record TelegramStart(
    string Link,
    string State,
    DateTimeOffset ExpiresAt);

public sealed record TelegramPoll(
    string Status,
    AuthResult? Auth);

public sealed record ServerEntry(string Id, string Name, string Url);
