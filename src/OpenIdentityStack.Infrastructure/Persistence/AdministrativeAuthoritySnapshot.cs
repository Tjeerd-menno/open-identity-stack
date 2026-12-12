using OpenIdentityStack.Application.Abstractions;

namespace OpenIdentityStack.Infrastructure.Persistence;

public sealed class AdministrativeAuthoritySnapshot(OpenIdentityStackDbContext db) : IAdministrativeAuthoritySnapshot
{
    public async Task<long> CaptureAsync(CancellationToken cancellationToken = default) =>
        (await db.CaptureAuthoritySnapshotAsync(false, cancellationToken)).Revision;

    public Task<(long Revision, bool ResourceVerified)> CaptureForAccessAsync(CancellationToken cancellationToken = default) =>
        db.CaptureAuthoritySnapshotAsync(true, cancellationToken);
}
