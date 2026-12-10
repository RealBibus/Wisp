using System.Text.Json.Serialization;

namespace Wisp.Models;

public sealed record PollOption(string Id, string Text, int Votes)
{


    public IReadOnlyList<string> Voters { get; init; } = Array.Empty<string>();
}

public sealed record PollDto(
    string Id,
    string Question,
    IReadOnlyList<PollOption> Options,
    int TotalVotes,
    bool Closed,
    string? MyVoteOptionId)
{

    public bool VotedOptionIdSet { get; init; }

    [JsonConstructor]
    public PollDto(
        string id,
        string question,
        IReadOnlyList<PollOption> options,
        int totalVotes,
        bool closed,
        bool votedOptionIdSet,
        string? myVoteOptionId)
        : this(id, question, options, totalVotes, closed, myVoteOptionId)
    {
        VotedOptionIdSet = votedOptionIdSet;
    }
}


public sealed record ParsedPoll(
    string PollId,
    string Question,
    IReadOnlyList<string> Options,
    IReadOnlyList<PollOption> PollOptions);
