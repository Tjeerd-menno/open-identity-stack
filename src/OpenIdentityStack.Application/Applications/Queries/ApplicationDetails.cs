using OpenIdentityStack.Domain.Applications;
using DomainApplication = OpenIdentityStack.Domain.Applications.Application;
using DomainApplicationId = OpenIdentityStack.Domain.Applications.ApplicationId;

namespace OpenIdentityStack.Application.Applications.Queries;

public sealed record ApplicationDetails(
    DomainApplicationId Id,
    string ClientId,
    string DisplayName,
    string? Description,
    ApplicationProfile Profile,
    OAuthClientType ClientType,
    ApplicationStatus Status,
    IReadOnlyList<string> AllowedGrantTypes,
    IReadOnlyList<string> AllowedScopes,
    IReadOnlyList<string> RedirectUris,
    IReadOnlyList<string> PostLogoutRedirectUris,
    bool RequirePkce,
    bool RequireConsent,
    bool RequiresMigrationReview,
    string? MigrationSource,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ModifiedAt)
{
    public long Revision { get; init; }

    internal static ApplicationDetails From(DomainApplication application) =>
        new(
            application.Id,
            application.ClientId,
            application.DisplayName,
            application.Description,
            application.Profile,
            application.ClientType,
            application.Status,
            application.AllowedGrantTypes,
            application.AllowedScopes,
            application.RedirectUris,
            application.PostLogoutRedirectUris,
            application.RequirePkce,
            application.RequireConsent,
            application.RequiresMigrationReview,
            application.MigrationSource,
            application.CreatedAt,
            application.ModifiedAt) { Revision = application.Revision };
}
