using System.Text.Json;

namespace Wisp.Models;

public sealed record LimitsConfig(
    int MaxTextLength,
    int MaxVoiceSeconds,
    int MaxCallMinutes,
    long MaxFileBytes)
{
    public static LimitsConfig Default { get; } = new(4000, 300, 0, 524288000);
}

public sealed record ClientConfig(
    bool AllowDeleteOthersMessages,
    IReadOnlyDictionary<string, bool>? ServiceToggles = null);

public sealed record RtcConfigResponse(IReadOnlyList<JsonElement>? IceServers);

public sealed record ApiErrorEnvelope(ApiError Error);

public sealed record ApiError(
    string Code,
    string Message,
    JsonElement? Details,
    string? RequestId);
