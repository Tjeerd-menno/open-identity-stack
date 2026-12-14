using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.ApplicationPermissions.Dtos;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.ApplicationPermissions;

namespace OpenIdentityStack.Application.ApplicationPermissions.Queries;

public interface IGetRegisteredApplicationQueryHandler
{
    Task<Result<RegisteredApplicationDto>> HandleAsync(GetRegisteredApplicationQuery query, CancellationToken cancellationToken = default);
}

public sealed class GetRegisteredApplicationQueryHandler : IGetRegisteredApplicationQueryHandler
{
    private readonly IApplicationPermissionRegistryRepository repository;

    internal GetRegisteredApplicationQueryHandler(IApplicationPermissionRegistryRepository repository)
    {
        this.repository = repository;
    }

    public async Task<Result<RegisteredApplicationDto>> HandleAsync(GetRegisteredApplicationQuery query, CancellationToken cancellationToken = default)
    {
        RegisteredApplication? application = await this.repository.GetByIdAsync(new RegisteredApplicationId(query.ApplicationId), cancellationToken).ConfigureAwait(false);
        if (application is null)
        {
            return DomainError.NotFound("RegisteredApplication.NotFound", $"Application '{query.ApplicationId}' not found.");
        }

        return application.ToRegisteredApplicationDto();
    }
}
