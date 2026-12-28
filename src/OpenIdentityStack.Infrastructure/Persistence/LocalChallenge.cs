namespace OpenIdentityStack.Infrastructure.Persistence;

// Only random handle digests, protected seeds and keyed replay markers are persisted.
public sealed class LocalChallenge
{
    public required string Id { get; init; }
    public required UserId UserId { get; init; }
    public required long SecurityVersion { get; init; }
    public required string Purpose { get; init; }
    public required long Created { get; init; }
    public required long Expires { get; init; }
    public string? ProtectedState { get; init; }
}

public sealed class FactorRecoveryCode
{
    public required string Id { get; init; }
    public required UserId UserId { get; init; }
    public required long SecurityVersion { get; init; }
}
