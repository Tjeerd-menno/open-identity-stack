namespace OpenIdentityStack.Infrastructure.Persistence;

public enum AccountPurpose { Email, Recovery, Invitation, Link }

// One current attempt per account and purpose. Rotation and consumption both
// compare the original revision, including when a resend races a redemption.
public sealed class AccountAction
{
    public required UserId UserId { get; init; }
    public required AccountPurpose Purpose { get; init; }
    public Guid Revision { get; set; }
    public long SecurityVersion { get; set; }
    public long ExpiresAt { get; set; }
    public long RequestedAt { get; set; }
    public required string Destination { get; set; }
    public string? Proof { get; set; }
}
