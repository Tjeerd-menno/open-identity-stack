using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Users.Commands;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Federation;

using SharedKernel;
namespace OpenIdentityStack.Application.Tests.Users;

public sealed class LinkUpstreamIdentityUseCaseTests
{
    [Theory]
    [InlineData("test-provider", "ext-user-123", "external@example.com")]
    [InlineData("test-provider", "ext-user-123", null)]
    [InlineData("unknown-provider", "ext-user-123", null)]
    [InlineData("test-provider", "ext-user-123", "updated@example.com")]
    [InlineData("provider2", "ext-user-456", null)]
    public async Task ExecuteAsync_WithoutProof_DeniesLinkAndAuditsAttempt(string providerName, string subjectId, string? email)
    {
        IAuditLog audit = Substitute.For<IAuditLog>();
        var useCase = new LinkUpstreamIdentityUseCase(audit);
        var command = new LinkUpstreamIdentityCommand(
            UserId.Create(), UpstreamProviderId.Create(), providerName, subjectId, email, "admin-1");
        using var cts = new CancellationTokenSource();

        Result<LinkUpstreamIdentityResult> result = await useCase.ExecuteAsync(command, cts.Token);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Forbidden.UpstreamIdentity.ProofRequired");
        await audit.Received(1).LogAsync(
            command.ActorId, "User.UpstreamIdentityLinkDenied", "User", command.UserId.Value.ToString(),
            "Independent account-control proof required.", cts.Token);
    }
}
