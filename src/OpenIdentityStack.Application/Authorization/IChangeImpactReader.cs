namespace OpenIdentityStack.Application.Authorization;

public sealed record ImpactedUser(Guid Id, string DisplayName, string Email, IReadOnlyList<string> Permissions);

public sealed record ChangeImpact(string? Notice, int TotalCount, IReadOnlyList<ImpactedUser> Users)
{
    public int? RetainedCount { get; init; }
}

public interface IChangeImpactReader
{
    Task<ChangeImpact> ReadAsync(Guid subjectId, string change, string target, int page, CancellationToken cancellationToken);
}
