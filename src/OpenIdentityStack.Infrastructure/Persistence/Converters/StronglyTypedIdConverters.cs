using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Federation;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Settings;

using DomainApplicationId = OpenIdentityStack.Domain.Applications.ApplicationId;
namespace OpenIdentityStack.Infrastructure.Persistence.Converters;

public class UserIdConverter : ValueConverter<UserId, Guid>
{
    public UserIdConverter() : base(id => id.Value, guid => new UserId(guid)) { }
}

public class RoleIdConverter : ValueConverter<RoleId, Guid>
{
    public RoleIdConverter() : base(id => id.Value, guid => new RoleId(guid)) { }
}

public class GroupIdConverter : ValueConverter<GroupId, Guid>
{
    public GroupIdConverter() : base(id => id.Value, guid => new GroupId(guid)) { }
}

public class SessionIdConverter : ValueConverter<SessionId, Guid>
{
    public SessionIdConverter() : base(id => id.Value, guid => new SessionId(guid)) { }
}

/// <summary>
/// EF Core value converter for ProviderId.
/// </summary>
public class ProviderIdConverter : ValueConverter<ProviderId, Guid>
{
    public ProviderIdConverter() : base(id => id.Value, guid => new ProviderId(guid)) { }
}

public class UpstreamProviderIdConverter : ValueConverter<UpstreamProviderId, Guid>
{
    public UpstreamProviderIdConverter() : base(id => id.Value, guid => new UpstreamProviderId(guid)) { }
}

public class ApplicationIdConverter : ValueConverter<DomainApplicationId, Guid>
{
    public ApplicationIdConverter() : base(id => id.Value, guid => new DomainApplicationId(guid)) { }
}

public class AuthenticationSettingsIdConverter : ValueConverter<AuthenticationSettingsId, Guid>
{
    public AuthenticationSettingsIdConverter() : base(id => id.Value, guid => new AuthenticationSettingsId(guid)) { }
}

public class RegisteredApplicationIdConverter : ValueConverter<RegisteredApplicationId, Guid>
{
    public RegisteredApplicationIdConverter() : base(id => id.Value, guid => new RegisteredApplicationId(guid)) { }
}

public class ApplicationPermissionIdConverter : ValueConverter<ApplicationPermissionId, Guid>
{
    public ApplicationPermissionIdConverter() : base(id => id.Value, guid => new ApplicationPermissionId(guid)) { }
}

public class DelegatedMaintainerIdConverter : ValueConverter<DelegatedMaintainerId, Guid>
{
    public DelegatedMaintainerIdConverter() : base(id => id.Value, guid => new DelegatedMaintainerId(guid)) { }
}
