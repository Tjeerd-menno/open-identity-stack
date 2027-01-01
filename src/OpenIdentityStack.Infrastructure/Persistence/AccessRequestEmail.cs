namespace OpenIdentityStack.Infrastructure.Persistence;

// An empty administrator address routes a decision to the current account email.
internal sealed class AccessRequestEmail
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? RequestId { get; init; }
    public Guid? FindingId { get; init; }
    public string? HealthNotice { get; init; }
    public Guid? ReviewId { get; init; }
    public Guid? ReviewerId { get; init; }
    public string? ReviewNotice { get; init; }
    public required string Administrator { get; init; }
    public long AvailableAt { get; set; }
    public int Failures { get; set; }
    public string Status { get; set; } = "pending";
    public long QueuedAt { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long? LastAttemptAt { get; set; }
    public long? SentAt { get; set; }
    public string? Recipient { get; set; }
    public string? LastError { get; set; }
    public string? TemplateTestKind { get; init; }
    public Guid? ActionRevision { get; init; }
    public string? ProtectedAccountMessage { get; set; }
    public bool AccountMail { get; init; }
    public string? ProtectedTestMessage { get; set; }
}
