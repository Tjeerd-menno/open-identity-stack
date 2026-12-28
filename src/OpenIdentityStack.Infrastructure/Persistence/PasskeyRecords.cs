namespace OpenIdentityStack.Infrastructure.Persistence;

public sealed class PasskeyRecord
{
    public required string Id { get; init; }
    public required UserId UserId { get; init; }
    public required long SecurityVersion { get; set; }
    public string? RelyingParty { get; set; }
    public required string Credential { get; set; }
    public Guid Revision { get; set; } = Guid.NewGuid();
}

public sealed class PasskeyChallenge
{
    public required string Id { get; init; }
    public required string State { get; init; }
    public required long ExpiresAt { get; init; }
    public UserId? UserId { get; init; }
    public long? SecurityVersion { get; init; }
}
