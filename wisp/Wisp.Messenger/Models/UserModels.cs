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
    string? BannerUrl = null);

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
