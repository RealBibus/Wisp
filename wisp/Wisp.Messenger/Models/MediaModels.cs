namespace Wisp.Models;

public sealed record MediaPayload(
    string Url,
    string FileName,
    long SizeBytes,
    string Mime,
    string Kind);

public sealed record MediaAttachment(string Url, string Kind, string FileName, long SizeBytes);

public sealed record VoicePayload(string Url, int DurationSec);
