using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Resources;
using OpenIdentityStack.Domain.Resources;
using SharedKernel;

namespace OpenIdentityStack.Application.AdministrativeAccess;

public sealed class AdministrativeAccessEvaluator(IResourcePermissionService resources, IAdministrativeAuthoritySnapshot authoritySnapshot)
    : IAdministrativeAccessProjectionEvaluator
{
    public async Task<Result<IReadOnlyList<string>>> EvaluateAsync(AdministrativeAccessRequest request, CancellationToken cancellationToken = default)
    {
        Result<AdministrativeAccessEvaluation> result = await this.EvaluateProjectionAsync(request, cancellationToken);
        return result.IsSuccess ? result.Value.Permissions.ToList() : result.Error;
    }

    public async Task<Result<AdministrativeAccessEvaluation>> EvaluateProjectionAsync(
        AdministrativeAccessRequest request,
        CancellationToken cancellationToken = default)
    {
        // Bind the later mutation fence to these authorization reads. A use-case capture
        // must reuse this revision rather than accepting a revocation that happened in between.
        // The same revision keys the projection cache. It moves with role, grant, and credential
        // withdrawal, so the next request evaluates current authority with no time-to-live window.
        (long revision, bool verified) = await authoritySnapshot.CaptureForAccessAsync(cancellationToken);
        Result<ResourceTokenProjection> current = await resources.ProjectAsync(new ResourceTokenRequest(request.ClientId,
            [ProtectedResource.AdministrativeScope], [ProtectedResource.AdministrativeAudience], request.UserId,
            request.TokenPermissions, [ProtectedResource.AdministrativeAudience], AuthorityRevision: revision)
            { AdministrativeResourceVerified = verified }, cancellationToken);
        if (current.IsFailure) { return current.Error; }
        if (!current.Value.Audiences.SequenceEqual([ProtectedResource.AdministrativeAudience]) || current.Value.Permissions.Count == 0)
        {
            return ResourceAccessErrors.NotGranted;
        }
        return new AdministrativeAccessEvaluation(current.Value.Permissions.ToList(), current.Value.GrantRevisions);
    }
}
