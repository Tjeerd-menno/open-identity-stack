using OpenIdentityStack.Domain.Common;
using SharedKernel;

namespace OpenIdentityStack.Domain.Roles;

public sealed class RoleAccessRequest
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required UserId UserId { get; init; }
    public required RoleId RoleId { get; init; }
    public required int DurationMinutes { get; init; }
    public required string Justification { get; init; }
    public DateTimeOffset RequestedAt { get; init; } = DateTimeOffset.UtcNow;
    public bool? Approved { get; private set; }
    public string? Reviewer { get; private set; }
    public DateTimeOffset? ReviewedAt { get; private set; }
    public long? GrantedUntil { get; private set; }

    public void Review(string reviewer, DateTimeOffset now, long? grantedUntil)
    {
        if (this.Approved.HasValue || reviewer == this.UserId.Value.ToString())
        {
            throw new InvalidOperationException("A pending request requires a different reviewer.");
        }

        this.Reviewer = reviewer;
        this.ReviewedAt = now;
        this.GrantedUntil = grantedUntil;
        this.Approved = grantedUntil.HasValue;
    }
}
