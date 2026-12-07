using OpenIdentityStack.Application.ApplicationPermissions.Validators;
using SharedKernel;

namespace OpenIdentityStack.Application.ApplicationPermissions;

/// <summary>
/// The only supported way to fetch a remote permission manifest: it enforces HTTPS, the destination
/// policy, a deadline, the size limit, no redirects and the content type.
/// </summary>
public interface IRemotePermissionManifestFetcher
{
    /// <param name="manifestBaseUrl">Base URL; the fetcher appends <c>/.well-known/permissions</c>.</param>
    /// <param name="expectedApplicationIdentifier">
    /// The registered application's identifier, or <see langword="null"/> when importing a new application whose identifier comes from the manifest.
    /// </param>
    Task<Result<PermissionManifestDocument>> FetchAsync(
        string manifestBaseUrl,
        string? expectedApplicationIdentifier,
        CancellationToken cancellationToken = default);
}
