namespace EscapeRoom.Api.Domain;

public sealed class GameSession
{
    public const int InitialLives = 5;

    public Guid Id { get; set; } = Guid.NewGuid();
    public required string PlayerName { get; set; }
    public ExperienceMode ExperienceMode { get; set; } = ExperienceMode.Event;
    public DateTimeOffset StartedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public SessionStatus Status { get; set; } = SessionStatus.InProgress;
    public Guid? CurrentChallengeId { get; set; }
    public Challenge? CurrentChallenge { get; set; }
    public DateTimeOffset? CurrentChallengeStartedAtUtc { get; set; }
    public DateTimeOffset? PausedAtUtc { get; set; }
    public long TotalPausedMilliseconds { get; set; }
    public int PixelRevealCount { get; set; }
    public long CurrentChallengePenaltyMilliseconds { get; set; }
    public long TotalPenaltyMilliseconds { get; set; }
    public int Score { get; set; }
    public int LivesRemaining { get; set; } = InitialLives;
    public List<ChallengeAttempt> Attempts { get; set; } = [];

    /// <summary>
    /// Optimistic concurrency token. Incremented on every update so that two
    /// requests that read the same session cannot both apply their changes,
    /// for example by submitting the same correct answer in parallel.
    /// </summary>
    public int Version { get; set; }
}
