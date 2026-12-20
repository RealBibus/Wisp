using System.IO;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Wisp.Ignis;
using Wisp.Models;

namespace Wisp.Services;

public sealed class ApiClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private const string DefaultBaseUrl = "http://26.68.224.240:8080";

    private readonly HttpClient _http;
    private string? _accessToken;
    private string? _refreshToken;
    private DateTimeOffset? _expiresAt;
    // Ignis Cloud: ключ и sid активной WS-сессии (устанавливаются на noise.ready).
    // Хранятся парой в одной неизменяемой ссылке: ключ и sid всегда согласованы,
    // даже при параллельных Set/Clear из разных WS-соединений.
    private sealed record CloudContext(byte[] Key, string Sid);
    private CloudContext? _cloud;

    public string BaseUrl { get; private set; }
    public string? RefreshToken => _refreshToken;

    /// <summary>Включает шифрование REST (Ignis Cloud) для этой сессии Noise-канала.</summary>
    public void SetCloudContext(byte[] restKey, string sessionId)
    {
        Volatile.Write(ref _cloud, new CloudContext((byte[])restKey.Clone(), sessionId));
        WireCrypto.Set(restKey, sessionId);
    }

    /// <summary>Сбрасывает контекст; с привязкой к sid, чтобы чужое отключение не стёрло активный канал.</summary>
    public void ClearCloudContext(string? sessionId = null)
    {
        CloudContext? current = Volatile.Read(ref _cloud);
        if (sessionId is null || current is null || current.Sid == sessionId)
        {
            Volatile.Write(ref _cloud, null);
        }
        WireCrypto.Clear(sessionId);
    }

    private CloudContext? Cloud => Volatile.Read(ref _cloud);


    public async Task<string> GetAccessTokenAsync(CancellationToken ct = default)
    {
        await EnsureFreshTokenAsync(ct);
        return _accessToken
            ?? throw new ApiException("NO_ACCESS_TOKEN", "Sign in again to continue synchronization.");
    }


    public Uri BuildWebSocketUri(string accessToken)
    {
        Uri baseUri = new(BaseUrl);
        string scheme = baseUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? "wss" : "ws";
        string authority = baseUri.GetComponents(UriComponents.HostAndPort, UriFormat.Unescaped);
        return new Uri($"{scheme}://{authority}/api/v1/ws?token={Uri.EscapeDataString(accessToken)}");
    }

    public ApiClient(string? baseUrl = null)
    {
        string? configured = baseUrl ?? Environment.GetEnvironmentVariable("WISP_API_URL");
        BaseUrl = string.IsNullOrWhiteSpace(configured)
            ? DefaultBaseUrl
            : configured.TrimEnd('/');

        _http = new HttpClient(new SocketsHttpHandler
        {



            UseProxy = false,
            AllowAutoRedirect = true,

            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        })
        {
            BaseAddress = new Uri(BaseUrl + "/"),

            Timeout = TimeSpan.FromMinutes(10)
        };
        Version version = UpdateService.CurrentVersion;
        string versionText = version.Build >= 0 ? version.ToString(3) : version.ToString(2);
        string platform = OperatingSystem.IsWindows() ? "windows"
            : OperatingSystem.IsMacOS() ? "macos"
            : OperatingSystem.IsLinux() ? "linux" : "unknown";
        string osName = OperatingSystem.IsWindows() ? "Windows"
            : OperatingSystem.IsMacOS() ? "macOS"
            : OperatingSystem.IsLinux() ? "Linux" : "Unknown";
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"Wisp-Client/{versionText} ({osName})");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-Platform", platform);
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-Device", "desktop");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-Client-API", $"wisp-desktop/{versionText}");
    }


    public void SetBaseUrl(string baseUrl)
    {
        string normalized = string.IsNullOrWhiteSpace(baseUrl)
            ? DefaultBaseUrl
            : baseUrl.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(normalized)) normalized = DefaultBaseUrl;
        BaseUrl = normalized;
        _http.BaseAddress = new Uri(BaseUrl + "/");
    }

    public void SetTokens(AuthResult auth)
    {
        _accessToken = auth.AccessToken;
        _refreshToken = auth.RefreshToken;
        _expiresAt = auth.ExpiresAt;
    }


    public void UseRefreshToken(string refreshToken)
    {
        _accessToken = null;
        _refreshToken = refreshToken;

        _expiresAt = null;
    }

    public async Task<AuthResult> LoginWithTokenAsync(string token, CancellationToken ct = default)
    {
        AuthResult auth = await SendPublicAsync<AuthResult>(
            HttpMethod.Post, "api/v1/auth/token", new { token }, WithAuthTimeout(ct));
        SetTokens(auth);
        return auth;
    }

    public async Task<AuthResult> RefreshAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_refreshToken))
        {
            throw new ApiException("INVALID_REFRESH_TOKEN", "Your session expired. Sign in again.");
        }

        AuthResult auth = await SendPublicAsync<AuthResult>(
            HttpMethod.Post, "api/v1/auth/refresh", new { refreshToken = _refreshToken }, WithAuthTimeout(ct));
        SetTokens(auth);
        return auth;
    }





    private static CancellationToken WithAuthTimeout(CancellationToken ct)
    {
        CancellationTokenSource? linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(15));
        return linked.Token;
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        string? refresh = _refreshToken;
        _accessToken = null;
        _refreshToken = null;
        _expiresAt = null;
        if (string.IsNullOrWhiteSpace(refresh))
        {
            return;
        }
        try
        {
            await SendPublicAsync<JsonElement>(
                HttpMethod.Post, "api/v1/auth/logout", new { refreshToken = refresh }, ct);
        }
        catch
        {

        }
    }

    public Task<GithubStart> StartGithubAsync(CancellationToken ct = default)
        => SendPublicAsync<GithubStart>(HttpMethod.Get, "api/v1/auth/github/start", null, ct);

    public async Task<byte[]> DownloadAvatarAsync(string url, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using HttpResponseMessage response = await SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<GithubPoll> PollGithubAsync(string state, CancellationToken ct = default)
    {
        GithubPoll poll = await SendPublicAsync<GithubPoll>(
            HttpMethod.Get,
            "api/v1/auth/github/poll?state=" + Uri.EscapeDataString(state),
            null,
            ct);


        if (poll.Auth is not null)
        {
            SetTokens(poll.Auth);
        }
        return poll;
    }

    public Task<TelegramStart> StartTelegramAsync(CancellationToken ct = default)
        => SendPublicAsync<TelegramStart>(HttpMethod.Get, "api/v1/auth/telegram/start", null, ct);

    public async Task<TelegramPoll> PollTelegramAsync(string state, CancellationToken ct = default)
    {
        TelegramPoll poll = await SendPublicAsync<TelegramPoll>(
            HttpMethod.Get,
            "api/v1/auth/telegram/poll?state=" + Uri.EscapeDataString(state),
            null,
            ct);
        if (poll.Auth is not null)
        {
            SetTokens(poll.Auth);
        }
        return poll;
    }

    public async Task<UserProfile> GetMeAsync(CancellationToken ct = default)
    {
        UserEnvelope envelope = await SendAuthenticatedAsync<UserEnvelope>(
            HttpMethod.Get, "api/v1/users/me", null, ct);
        return envelope.User;
    }

    public async Task<UserProfile> UpdateProfileAsync(
        string? nickname, string? username, string? bio, CancellationToken ct = default)
    {
        var body = new Dictionary<string, string>();
        if (nickname is not null) body["nickname"] = nickname;
        if (username is not null) body["username"] = username;
        if (bio is not null) body["bio"] = bio;

        UserEnvelope envelope = await SendAuthenticatedAsync<UserEnvelope>(
            HttpMethod.Patch, "api/v1/users/me", JsonContent.Create(body, options: JsonOptions), ct);
        return envelope.User;
    }

    public async Task<IReadOnlyList<SessionItem>> GetSessionsAsync(CancellationToken ct = default)
    {
        SessionListResponse response = await SendAuthenticatedAsync<SessionListResponse>(
            HttpMethod.Get, "api/v1/sessions", null, ct);
        return response.Items ?? Array.Empty<SessionItem>();
    }

    public Task RevokeSessionAsync(string id, CancellationToken ct = default)
        => SendAuthenticatedEmptyAsync(
            HttpMethod.Delete, "api/v1/sessions/" + Uri.EscapeDataString(id), null, ct);

    public Task RevokeOtherSessionsAsync(CancellationToken ct = default)
        => SendAuthenticatedEmptyAsync(HttpMethod.Delete, "api/v1/sessions/others", null, ct);

    public async Task<IReadOnlyList<BotItem>> GetBotsAsync(CancellationToken ct = default)
    {
        BotListResponse response = await SendAuthenticatedAsync<BotListResponse>(
            HttpMethod.Get, "api/v1/bots", null, ct);
        return response.Items ?? Array.Empty<BotItem>();
    }

    public async Task<BotCreatedResponse> CreateBotAsync(
        string? name, string? description, CancellationToken ct = default,
        string? greeting = null, string? capabilities = null)
    {
        var body = new Dictionary<string, object?>();
        if (!string.IsNullOrWhiteSpace(name)) body["name"] = name;
        if (!string.IsNullOrWhiteSpace(description)) body["description"] = description;
        if (greeting is not null) body["greeting"] = greeting;
        if (capabilities is not null) body["capabilities"] = capabilities;
        return await SendAuthenticatedAsync<BotCreatedResponse>(
            HttpMethod.Post, "api/v1/bots", JsonContent.Create(body, options: JsonOptions), ct);
    }

    public async Task<BotItem> UpdateBotAsync(
        string id, string? name, string? description, string? greeting, string? capabilities,
        CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>();
        if (name is not null) body["name"] = name;
        if (description is not null) body["description"] = description;
        if (greeting is not null) body["greeting"] = greeting;
        if (capabilities is not null) body["capabilities"] = capabilities;
        return await SendAuthenticatedAsync<BotItem>(
            HttpMethod.Patch, "api/v1/bots/" + Uri.EscapeDataString(id),
            JsonContent.Create(body, options: JsonOptions), ct);
    }

    public Task DeleteBotAsync(string id, CancellationToken ct = default)
        => SendAuthenticatedEmptyAsync(
            HttpMethod.Delete, "api/v1/bots/" + Uri.EscapeDataString(id), null, ct);

    public Task<ChatMessage> SendBotMessageAsync(
        string botId, string apiKey, string userId, string text,
        IReadOnlyList<BotButton> buttons, CancellationToken ct = default)
        => SendBotAsync<ChatMessage>(botId, apiKey, "send", new {
            userId, text, buttons
        }, ct);

    public Task<ChatMessage> SendBotCallbackAsync(
        string botUserId, string messageId, string callbackData, CancellationToken ct = default)
        => SendAuthenticatedAsync<ChatMessage>(HttpMethod.Post,
            "api/v1/bots/callback/" + Uri.EscapeDataString(botUserId),
            JsonContent.Create(new { messageId, callbackData }, options: JsonOptions), ct);

    public async Task<UserProfile> UpdateProfileSettingsAsync(
        DateOnly? birthDate, bool? showBirthDate, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>();
        body["birthDate"] = birthDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (showBirthDate is { } show)
            body["showBirthDate"] = show;

        UserEnvelope envelope = await SendAuthenticatedAsync<UserEnvelope>(
            HttpMethod.Patch, "api/v1/profile", JsonContent.Create(body), ct);
        return envelope.User;
    }

    public async Task<UserProfile> UploadAvatarAsync(string filePath, CancellationToken ct = default)
    {
        byte[] bytes = await File.ReadAllBytesAsync(filePath, ct);
        byte[]? sealedBytes = SealPartOrNull("api/v1/users/me/avatar", bytes);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(sealedBytes ?? bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(MediaTypeFor(filePath));
        form.Add(file, "avatar", Path.GetFileName(filePath));

        UserEnvelope envelope = await SendAuthenticatedAsync<UserEnvelope>(
            HttpMethod.Post, "api/v1/users/me/avatar", form, ct);
        return envelope.User;
    }

    public async Task<UserProfile> DeleteAvatarAsync(CancellationToken ct = default)
    {
        UserEnvelope envelope = await SendAuthenticatedAsync<UserEnvelope>(
            HttpMethod.Delete, "api/v1/users/me/avatar", null, ct);
        return envelope.User;
    }

    public async Task<UserProfile> UploadBannerAsync(string filePath, CancellationToken ct = default)
    {
        byte[] bytes = await File.ReadAllBytesAsync(filePath, ct);
        byte[]? sealedBytes = SealPartOrNull("api/v1/users/me/banner", bytes);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(sealedBytes ?? bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(MediaTypeFor(filePath));
        form.Add(file, "banner", Path.GetFileName(filePath));

        UserEnvelope envelope = await SendAuthenticatedAsync<UserEnvelope>(
            HttpMethod.Post, "api/v1/users/me/banner", form, ct);
        return envelope.User;
    }

    public async Task<UserProfile> DeleteBannerAsync(CancellationToken ct = default)
    {
        UserEnvelope envelope = await SendAuthenticatedAsync<UserEnvelope>(
            HttpMethod.Delete, "api/v1/users/me/banner", null, ct);
        return envelope.User;
    }

    public Task HeartbeatAsync(CancellationToken ct = default)
        => SendAuthenticatedEmptyAsync(HttpMethod.Post, "api/v1/presence/heartbeat", null, ct);



    public Task SetStatusAsync(string status, int? durationMinutes, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?> { ["status"] = status, ["durationMinutes"] = durationMinutes };
        return SendAuthenticatedEmptyAsync(
            HttpMethod.Post, "api/v1/presence/status", JsonContent.Create(body, options: JsonOptions), ct);
    }

    public Task MarkReadAsync(string chatId, CancellationToken ct = default)
        => SendAuthenticatedEmptyAsync(
            HttpMethod.Post,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/read",
            null,
            ct);

    public Task<ChatListResponse> GetChatsAsync(CancellationToken ct = default)
        => SendAuthenticatedAsync<ChatListResponse>(HttpMethod.Get, "api/v1/chats?limit=30", null, ct);

    public async Task<ClientConfig> GetClientConfigAsync(CancellationToken ct = default)
    {
        try
        {
            return await SendAuthenticatedAsync<ClientConfig>(
                HttpMethod.Get, "api/v1/client-config", null, ct);
        }
        catch (ApiException)
        {

            return new ClientConfig(true);
        }
    }


    public async Task<RtcConfigResponse> GetRtcConfigAsync(CancellationToken ct = default)
    {
        try
        {
            return await SendAuthenticatedAsync<RtcConfigResponse>(
                HttpMethod.Get, "api/v1/rtc/config", null, ct);
        }
        catch (ApiException)
        {

            return new RtcConfigResponse(null);
        }
    }


    public async Task<IReadOnlyList<UserProfile>> SearchUsersAsync(string query, CancellationToken ct = default)
    {
        var response = await SendAuthenticatedAsync<UserSearchResponse>(
            HttpMethod.Get,
            "api/v1/users/search?q=" + Uri.EscapeDataString(query),
            null,
            ct);
        return response.Users ?? Array.Empty<UserProfile>();
    }


    public async Task<UserProfile> GetUserByUsernameAsync(string username, CancellationToken ct = default)
    {
        UserEnvelope envelope = await SendAuthenticatedAsync<UserEnvelope>(
            HttpMethod.Get,
            "api/v1/users/username/" + Uri.EscapeDataString(username),
            null,
            ct);
        return envelope.User;
    }


    public Task<ChatSummary> CreateChatAsync(string username, bool secret = false, CancellationToken ct = default)
        => SendAuthenticatedAsync<ChatSummary>(
            HttpMethod.Post,
            "api/v1/chats",
            JsonContent.Create(new { username, secret }, options: JsonOptions),
            ct);

    public Task<MessageListResponse> GetMessagesAsync(string chatId, CancellationToken ct = default)
        => SendAuthenticatedAsync<MessageListResponse>(
            HttpMethod.Get,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/messages?limit=100",
            null,
            ct);


    public Task<MessageListResponse> GetPinnedMessagesAsync(string chatId, CancellationToken ct = default)
        => SendAuthenticatedAsync<MessageListResponse>(
            HttpMethod.Get,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/pins",
            null,
            ct);


    public Task<ChatMessage> SendMessageAsync(
        string chatId, string text, string? replyToId = null, CancellationToken ct = default)
        => SendAuthenticatedAsync<ChatMessage>(
            HttpMethod.Post,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/messages",
            JsonContent.Create(new { text, replyToId }, options: JsonOptions),
            ct);

    public Task<ChatMessage> SendMessageAsync(
        string chatId, string text, string? replyToId, string? algorithm, string? kind,
        string? forwardedFrom = null, string? forwardedPreview = null, CancellationToken ct = default)
        => SendAuthenticatedAsync<ChatMessage>(
            HttpMethod.Post,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/messages",
            JsonContent.Create(new { text, replyToId, algorithm, kind, forwardedFrom, forwardedPreview }, options: JsonOptions),
            ct);

    // ---- Ignis (E2EE key bundles) ----

    public Task<IgnisIdentity> GetIgnisIdentityAsync(string userId, CancellationToken ct = default)
        => SendAuthenticatedAsync<IgnisIdentity>(
            HttpMethod.Get,
            "api/v1/ignis/identity/" + Uri.EscapeDataString(userId),
            null,
            ct);

    public Task<IgnisIdentity> PutIgnisIdentityAsync(string x25519, string xwing, CancellationToken ct = default)
        => SendAuthenticatedAsync<IgnisIdentity>(
            HttpMethod.Put,
            "api/v1/ignis/identity",
            JsonContent.Create(new { x25519, xwing }, options: JsonOptions),
            ct);

    public Task<System.Text.Json.JsonElement> GetNoiseServerAsync(CancellationToken ct = default)
        => SendAuthenticatedAsync<System.Text.Json.JsonElement>(
            HttpMethod.Get,
            "api/v1/noise/server",
            null,
            ct);

    public Task<ChatMessage> EditMessageAsync(
        string chatId, string messageId, string text, CancellationToken ct = default)
        => SendAuthenticatedAsync<ChatMessage>(
            HttpMethod.Patch,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/messages/" + Uri.EscapeDataString(messageId),
            JsonContent.Create(new { text }, options: JsonOptions),
            ct);

    public Task<ChatMessage> ForwardMessageAsync(
        string chatId, string fromChatId, string messageId, CancellationToken ct = default)
        => SendAuthenticatedAsync<ChatMessage>(
            HttpMethod.Post,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/messages/forward",
            JsonContent.Create(new { fromChatId, messageId }, options: JsonOptions),
            ct);

    public async Task<ChatMessage> SendVoiceAsync(
        string chatId, byte[] audioBytes, string fileName, string contentType, int durationSec, string? replyToId = null, CancellationToken ct = default)
    {
        string voicePath = "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/messages/voice";
        byte[]? sealedAudio = SealPartOrNull(voicePath, audioBytes);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(sealedAudio ?? audioBytes);


        string mime = string.IsNullOrWhiteSpace(contentType) ? "audio/webm" : contentType;
        file.Headers.ContentType = MediaTypeHeaderValue.TryParse(mime, out var parsed)
            ? parsed
            : new MediaTypeHeaderValue("audio/webm");
        form.Add(file, "audio", string.IsNullOrWhiteSpace(fileName) ? "voice.webm" : fileName);
        form.Add(new StringContent(Math.Max(0, durationSec).ToString(System.Globalization.CultureInfo.InvariantCulture)), "durationSec");
        if (!string.IsNullOrWhiteSpace(replyToId))
            form.Add(new StringContent(replyToId), "replyToId");

        return await SendAuthenticatedAsync<ChatMessage>(
            HttpMethod.Post,
            voicePath,
            form, ct);
    }

    public Task DeleteMessageAsync(
        string chatId, string messageId, bool forEveryone, CancellationToken ct = default)
        => SendAuthenticatedEmptyAsync(
            HttpMethod.Delete,
            "api/v1/chats/" + Uri.EscapeDataString(chatId)
                + "/messages/" + Uri.EscapeDataString(messageId),
            JsonContent.Create(new { forEveryone }, options: JsonOptions),
            ct);

    public Task PinMessageAsync(
        string chatId, string messageId, string scope, CancellationToken ct = default)
        => SendAuthenticatedEmptyAsync(
            HttpMethod.Post,
            PinPath(chatId, messageId),
            JsonContent.Create(new { scope }, options: JsonOptions),
            ct);

    public Task UnpinMessageAsync(
        string chatId, string messageId, string scope, CancellationToken ct = default)
        => SendAuthenticatedEmptyAsync(
            HttpMethod.Delete,
            PinPath(chatId, messageId),
            JsonContent.Create(new { scope }, options: JsonOptions),
            ct);

    private static string PinPath(string chatId, string messageId)
        => "api/v1/chats/" + Uri.EscapeDataString(chatId)
            + "/messages/" + Uri.EscapeDataString(messageId) + "/pin";



    public sealed record VoiceTranscriptResult(string Text, double Confidence, string Source);

    public async Task<VoiceTranscriptResult> GetVoiceTranscriptAsync(string messageId, CancellationToken ct = default)
    {
        var doc = await SendAuthenticatedAsync<System.Text.Json.JsonElement>(
            HttpMethod.Get,
            "api/v1/messages/" + Uri.EscapeDataString(messageId) + "/transcript", null, ct);
        return FromTranscriptJson(doc);
    }


    public async Task<VoiceTranscriptResult> RecognizeVoiceAsync(string messageId, byte[] wav, CancellationToken ct = default)
    {
        string path = "api/v1/messages/" + Uri.EscapeDataString(messageId) + "/transcript/recognize";
        byte[]? sealedWav = SealPartOrNull(path, wav);
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(sealedWav ?? wav);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
        form.Add(file, "audio", "voice.wav");
        var doc = await SendAuthenticatedAsync<System.Text.Json.JsonElement>(
            HttpMethod.Post, path, form, ct);
        return FromTranscriptJson(doc);
    }

    private static VoiceTranscriptResult FromTranscriptJson(System.Text.Json.JsonElement doc)
    {
        string text = doc.TryGetProperty("text", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String
            ? t.GetString() ?? string.Empty : string.Empty;
        double confidence = doc.TryGetProperty("confidence", out var c) && c.TryGetDouble(out double cd) ? cd : 0;
        string source = doc.TryGetProperty("source", out var s) && s.ValueKind == System.Text.Json.JsonValueKind.String
            ? s.GetString() ?? "none" : "none";
        return new VoiceTranscriptResult(text, confidence, source);
    }



    public Task SendTypingAsync(string chatId, bool stopped = false, CancellationToken ct = default)
        => SendAuthenticatedEmptyAsync(
            HttpMethod.Post,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/typing",
            JsonContent.Create(new { stopped }, options: JsonOptions),
            ct);


    public Task SetChatPinnedAsync(string chatId, bool pinned, CancellationToken ct = default)
        => SendAuthenticatedEmptyAsync(
            pinned ? HttpMethod.Post : HttpMethod.Delete,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/pin",
            null,
            ct);



    public Task SetChatMutedAsync(string chatId, bool muted, int? minutes = null, CancellationToken ct = default)
        => SendAuthenticatedEmptyAsync(
            muted ? HttpMethod.Post : HttpMethod.Delete,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/mute",
            muted ? JsonContent.Create(new { minutes }, options: JsonOptions) : null,
            ct);


    public Task DeleteChatAsync(string chatId, CancellationToken ct = default)
        => SendAuthenticatedEmptyAsync(
            HttpMethod.Delete,
            "api/v1/chats/" + Uri.EscapeDataString(chatId),
            null,
            ct);


    public async Task<LimitsConfig> GetLimitsAsync(CancellationToken ct = default)
    {
        LimitsConfig defaults = LimitsConfig.Default;
        try
        {
            JsonElement root = await SendAuthenticatedAsync<JsonElement>(
                HttpMethod.Get, "api/v1/client-config", null, ct);
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("limits", out JsonElement limits)
                || limits.ValueKind != JsonValueKind.Object)
            {
                return defaults;
            }

            return new LimitsConfig(
                ReadInt(limits, "maxTextLength", defaults.MaxTextLength),
                ReadInt(limits, "maxVoiceSeconds", defaults.MaxVoiceSeconds),
                ReadInt(limits, "maxCallMinutes", defaults.MaxCallMinutes),
                ReadLong(limits, "maxFileBytes", defaults.MaxFileBytes));
        }
        catch (ApiException)
        {
            return defaults;
        }
    }

    public Task<PollDto> CreatePollAsync(
        string chatId, string question, IReadOnlyList<string> options, CancellationToken ct = default)
        => SendAuthenticatedAsync<PollDto>(
            HttpMethod.Post,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/polls",
            JsonContent.Create(new { question, options }, options: JsonOptions),
            ct);

    public Task<PollDto> VotePollAsync(
        string chatId, string pollId, string optionId, CancellationToken ct = default)
        => SendAuthenticatedAsync<PollDto>(
            HttpMethod.Post,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/polls/"
                + Uri.EscapeDataString(pollId) + "/vote",
            JsonContent.Create(new { optionId }, options: JsonOptions),
            ct);


    public Task<PollDto> WithdrawPollVoteAsync(
        string chatId, string pollId, CancellationToken ct = default)
        => SendAuthenticatedAsync<PollDto>(
            HttpMethod.Delete,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/polls/"
                + Uri.EscapeDataString(pollId) + "/vote",
            null,
            ct);


    public Task<PollDto> ClosePollAsync(
        string chatId, string pollId, CancellationToken ct = default)
        => SendAuthenticatedAsync<PollDto>(
            HttpMethod.Post,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/polls/"
                + Uri.EscapeDataString(pollId) + "/close",
            null,
            ct);

    public Task<PollDto> GetPollAsync(
        string chatId, string pollId, CancellationToken ct = default)
        => SendAuthenticatedAsync<PollDto>(
            HttpMethod.Get,
            "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/polls/"
                + Uri.EscapeDataString(pollId),
            null,
            ct);


    public async Task<ChatMessage> UploadMediaAsync(
        string chatId,
        Stream data,
        string fileName,
        string mime,
        string kind,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));

        string uploadPath = "api/v1/chats/" + Uri.EscapeDataString(chatId) + "/messages/media";
        // Читаем блоб целиком и шифруем часть (лимит размера уже проверен вызывающим кодом).
        using var plainBuffer = new MemoryStream();
        await data.CopyToAsync(plainBuffer, ct);
        byte[]? sealedBytes = SealPartOrNull(uploadPath, plainBuffer.ToArray());
        Stream uploadStream = sealedBytes is not null
            ? new MemoryStream(sealedBytes, writable: false)
            : plainBuffer;

        using var form = new MultipartFormDataContent();
        var progressStream = new ProgressReportingStream(uploadStream, progress);
        using var file = new StreamContent(progressStream);
        string requestedMime = string.IsNullOrWhiteSpace(mime) ? "application/octet-stream" : mime;
        file.Headers.ContentType = MediaTypeHeaderValue.TryParse(requestedMime, out MediaTypeHeaderValue? parsed)
            ? parsed
            : new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", string.IsNullOrWhiteSpace(fileName) ? "upload.bin" : fileName);
        form.Add(new StringContent(string.IsNullOrWhiteSpace(kind) ? "file" : kind), "kind");

        await EnsureFreshTokenAsync(ct);
        ApiClient.CloudContext? cloud = Cloud;
        using var request = new HttpRequestMessage(HttpMethod.Post, uploadPath) { Content = form };
        if (_accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        }
        // Ignis Cloud: части зашифрованы SealPartOrNull — серверу нужны заголовки сессии,
        // а ответ (JSON) приходит в ign2-конверте и требует расшифровки.
        if (cloud is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Ignis-Cloud", "v1");
            request.Headers.TryAddWithoutValidation("X-Ignis-Session", cloud.Sid);
        }
        using HttpResponseMessage response = await SendAsync(request, ct);
        string responseText = await response.Content.ReadAsStringAsync(ct);
        if (cloud is not null && responseText.StartsWith(IgnisCloudMarker, StringComparison.Ordinal))
        {
            responseText = OpenCloudText(cloud.Key, responseText, HttpMethod.Post, uploadPath);
        }
        EnsureSuccessAsync(response.StatusCode, responseText);
        progress?.Report(100);

        ChatMessage? created = JsonSerializer.Deserialize<ChatMessage>(responseText, JsonOptions);
        return created ?? throw new ApiException("EMPTY_RESPONSE", "The server returned no message.");
    }


    public async Task<string> IssueAdminTokenAsync(
        string adminSecret, string? label, CancellationToken ct = default)
    {
        JsonElement response = await SendAdminAsync<JsonElement>(
            HttpMethod.Post,
            "api/v1/admin/tokens",
            JsonContent.Create(new { label }, options: JsonOptions),
            adminSecret,
            ct);
        string? token = ReadText(response, "token") ?? ReadText(response, "value");
        if (string.IsNullOrWhiteSpace(token))
            throw new ApiException("EMPTY_RESPONSE", "The admin endpoint did not return a token.");
        return token!;
    }


    public async Task<IReadOnlyList<string>> GetAdminLogsAsync(
        string adminSecret, int lines = 200, CancellationToken ct = default)
    {
        int count = Math.Clamp(lines, 1, 10000);
        JsonElement response = await SendAdminAsync<JsonElement>(
            HttpMethod.Get,
            "api/v1/admin/logs?lines=" + count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            null,
            adminSecret,
            ct);

        JsonElement array = response;
        if (response.ValueKind == JsonValueKind.Object
            && response.TryGetProperty("lines", out JsonElement found)
            && found.ValueKind == JsonValueKind.Array)
        {
            array = found;
        }
        var result = new List<string>();
        if (array.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                    result.Add(item.GetString() ?? string.Empty);
            }
        }
        return result;
    }

    public Task UpdateLimitsAsync(
        string adminSecret, LimitsConfig limits, CancellationToken ct = default)
        => SendAdminEmptyAsync(
            HttpMethod.Post,
            "api/v1/admin/limits",
            JsonContent.Create(new
            {
                maxTextLength = limits.MaxTextLength,
                maxVoiceSeconds = limits.MaxVoiceSeconds,
                maxCallMinutes = limits.MaxCallMinutes,
                maxFileBytes = limits.MaxFileBytes
            }, options: JsonOptions),
            adminSecret,
            ct);

    private async Task EnsureFreshTokenAsync(CancellationToken ct)
    {
        if (_refreshToken is null)
        {
            return;
        }


        if (_expiresAt is not null && DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60) < _expiresAt.Value)
        {
            return;
        }
        await RefreshAsync(ct);
    }

    private async Task<T> SendBotAsync<T>(string botId, string apiKey, string action,
        object body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "api/v1/bot-api/" + Uri.EscapeDataString(botId) + "/" + action);
        request.Headers.TryAddWithoutValidation("X-Bot-Api-Key", apiKey);
        request.Content = JsonContent.Create(body, options: JsonOptions);
        using HttpResponseMessage response = await SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        T? result = await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
        return result ?? throw new ApiException("EMPTY_RESPONSE", "The server returned an empty response.");
    }

    private async Task<T> SendPublicAsync<T>(
        HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }
        using HttpResponseMessage response = await SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        T? result = await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
        return result ?? throw new ApiException("EMPTY_RESPONSE", "The server returned an empty response.");
    }

    private async Task<T> SendAuthenticatedAsync<T>(
        HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        await EnsureFreshTokenAsync(ct);
        ApiClient.CloudContext? cloud = Cloud;
        // Multipart: тело не конвертируем (части уже зашифрованы SealPart),
        // но заголовки сессии ставим — сервер шифрует JSON-ответ.
        bool multipart = content is MultipartFormDataContent;
        bool cloudActive = cloud is not null && (IsCloudableContent(content) || multipart);
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (_accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        }
        if (cloudActive && content is not null && !multipart)
        {
            string plain = await content.ReadAsStringAsync(ct);
            request.Content = new StringContent(
                SealCloudText(cloud!.Key, plain, method, path), System.Text.Encoding.UTF8, "application/json");
        }
        if (cloudActive)
        {
            request.Headers.TryAddWithoutValidation("X-Ignis-Cloud", "v1");
            request.Headers.TryAddWithoutValidation("X-Ignis-Session", cloud!.Sid);
        }
        using HttpResponseMessage response = await SendAsync(request, ct);
        string text = await response.Content.ReadAsStringAsync(ct);
        if (cloudActive && text.StartsWith(IgnisCloudMarker, StringComparison.Ordinal))
        {
            text = OpenCloudText(cloud!.Key, text, method, path);
        }
        EnsureSuccessAsync(response.StatusCode, text);
        T? result = JsonSerializer.Deserialize<T>(text, JsonOptions);
        return result ?? throw new ApiException("EMPTY_RESPONSE", "The server returned an empty response.");
    }

    private async Task SendAuthenticatedEmptyAsync(
        HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        await EnsureFreshTokenAsync(ct);
        ApiClient.CloudContext? cloud = Cloud;
        bool multipart = content is MultipartFormDataContent;
        bool cloudActive = cloud is not null && (IsCloudableContent(content) || multipart);
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (_accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        }
        if (cloudActive && content is not null && !multipart)
        {
            string plain = await content.ReadAsStringAsync(ct);
            request.Content = new StringContent(
                SealCloudText(cloud!.Key, plain, method, path), System.Text.Encoding.UTF8, "application/json");
        }
        if (cloudActive)
        {
            request.Headers.TryAddWithoutValidation("X-Ignis-Cloud", "v1");
            request.Headers.TryAddWithoutValidation("X-Ignis-Session", cloud!.Sid);
        }
        using HttpResponseMessage response = await SendAsync(request, ct);
        string text = await response.Content.ReadAsStringAsync(ct);
        if (cloudActive && text.StartsWith(IgnisCloudMarker, StringComparison.Ordinal))
        {
            text = OpenCloudText(cloud!.Key, text, method, path);
        }
        EnsureSuccessAsync(response.StatusCode, text);
    }

    private async Task<T> SendAdminAsync<T>(
        HttpMethod method, string path, HttpContent? content, string adminSecret, CancellationToken ct)
    {
        await EnsureFreshTokenAsync(ct);
        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.TryAddWithoutValidation("X-Admin-Secret", adminSecret ?? string.Empty);
        using HttpResponseMessage response = await SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        T? result = await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
        return result ?? throw new ApiException("EMPTY_RESPONSE", "The server returned an empty response.");
    }

    private async Task SendAdminEmptyAsync(
        HttpMethod method, string path, HttpContent? content, string adminSecret, CancellationToken ct)
    {
        await EnsureFreshTokenAsync(ct);
        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.TryAddWithoutValidation("X-Admin-Secret", adminSecret ?? string.Empty);
        using HttpResponseMessage response = await SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
    }

    private static int ReadInt(JsonElement element, string name, int fallback)
        => element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int parsed)
            ? parsed
            : fallback;

    private static long ReadLong(JsonElement element, string name, long fallback)
        => element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long parsed)
            ? parsed
            : fallback;

    private static string? ReadText(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.String) return element.GetString();
        if (element.ValueKind != JsonValueKind.Object) return null;
        if (element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
            return value.GetString();
        return null;
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await _http.SendAsync(request, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ApiException("TIMEOUT", "The server did not respond in time.");
        }
        catch (HttpRequestException ex)
        {
            throw new ApiException("NETWORK",
                $"Could not reach {BaseUrl}. Is the server running? {ex.Message}");
        }
    }

    // ---- Ignis Cloud: прикладное шифрование REST (XChaCha20-Poly1305) ----

    private const string IgnisCloudMarker = "ign2:";

    /// <summary>Шифруем JSON-тела и пустые запросы; multipart-загрузки идут как есть.</summary>
    private static bool IsCloudableContent(HttpContent? content)
        => content is null || content is JsonContent;
    private static string SealCloudText(byte[] key, string text, HttpMethod method, string path)
        => IgnisCloudCipher.SealText(key, text, IgnisCloudCipher.RestAad(method.Method, path));

    /// <summary>Шифрует содержимое multipart-части; null — канал без Ignis Cloud (шлём открыто).</summary>
    private byte[]? SealPartOrNull(string path, byte[] plain)
    {
        ApiClient.CloudContext? cloud = Cloud;
        return cloud is null
            ? null
            : System.Text.Encoding.UTF8.GetBytes(IgnisCloudCipher.SealPart(cloud.Key, path, plain));
    }

    private string OpenCloudText(byte[] key, string text, HttpMethod method, string path)
    {
        try
        {
            byte[] frame = Convert.FromBase64String(text[IgnisCloudMarker.Length..].Trim());
            return Encoding.UTF8.GetString(
                IgnisCloudCipher.Open(key, frame, IgnisCloudCipher.RestAad(method.Method, path)));
        }
        catch (Exception ex)
        {
            string head = text.Length > 24 ? text[..24] : text;
            ApiClient.CloudContext? ctx = Cloud;
            string sidInfo = ctx is null ? "no-context" : ctx.Sid[..8];
            throw new ApiException("IGNIS_CLOUD",
                $"Failed to decrypt the server response ({method.Method.ToUpperInvariant()} {path}, len={text.Length}, head='{head}', sid={sidInfo}, keyFp={Fingerprint(key)}, ctxKeyFp={(ctx is null ? "-" : Fingerprint(ctx.Key))}, ex={ex.Message}).");
        }
    }

    internal static string Fingerprint(byte[] key)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(key))[..8];

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string text = await response.Content.ReadAsStringAsync(ct);
        EnsureSuccessAsync(response.StatusCode, text);
    }

    private static void EnsureSuccessAsync(HttpStatusCode status, string text)
    {
        if ((int)status is >= 200 and < 300)
        {
            return;
        }

        string code = status.ToString();
        string message = $"The server responded with {(int)status}.";
        try
        {
            ApiErrorEnvelope? envelope = JsonSerializer.Deserialize<ApiErrorEnvelope>(text, JsonOptions);
            if (envelope?.Error is not null)
            {
                if (!string.IsNullOrWhiteSpace(envelope.Error.Code))
                {
                    code = envelope.Error.Code;
                }
                if (!string.IsNullOrWhiteSpace(envelope.Error.Message))
                {
                    message = envelope.Error.Message;
                }
            }
        }
        catch (JsonException)
        {

        }

        throw new ApiException(code, message, status);
    }

    private static string MediaTypeFor(string filePath)
    {
        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            _ => "application/octet-stream"
        };
    }


    private sealed class ProgressReportingStream : Stream
    {
        private readonly Stream _inner;
        private readonly IProgress<double>? _progress;
        private readonly long _total;
        private long _read;

        public ProgressReportingStream(Stream inner, IProgress<double>? progress)
        {
            _inner = inner;
            _progress = progress;
            _total = inner.CanSeek ? Math.Max(0, inner.Length - inner.Position) : 0;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() => _inner.Flush();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = _inner.Read(buffer, offset, count);
            Report(read);
            return read;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        {
            int read = await _inner.ReadAsync(buffer, offset, count, ct);
            Report(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            int read = await _inner.ReadAsync(buffer, ct);
            Report(read);
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask DisposeAsync() => _inner.DisposeAsync();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }

        private void Report(int count)
        {
            if (count <= 0 || _progress is null) return;
            _read += count;
            double value = _total > 0 ? Math.Min(100, _read * 100.0 / _total) : 0;
            _progress.Report(value);
        }
    }

    public void Dispose() => _http.Dispose();
}
