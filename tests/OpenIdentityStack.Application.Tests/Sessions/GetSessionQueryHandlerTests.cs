using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Sessions.Queries;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Sessions;

namespace OpenIdentityStack.Application.Tests.Sessions;

public sealed class GetSessionQueryHandlerTests
{
    private readonly ISessionRepository sessionRepository = Substitute.For<ISessionRepository>();
    private readonly IDateTimeProvider dateTimeProvider = Substitute.For<IDateTimeProvider>();
    private readonly GetSessionQueryHandler handler;

    public GetSessionQueryHandlerTests()
    {
        this.dateTimeProvider.UtcNow.Returns(new DateTimeOffset(2024, 6, 1, 12, 0, 0, TimeSpan.Zero));
        this.handler = new GetSessionQueryHandler(this.sessionRepository);
    }

    [Fact]
    public async Task HandleAsync_WhenSessionIsMissing_ReturnsNull()
    {
        var sessionId = SessionId.Create();
        this.sessionRepository.GetByIdAsync(sessionId, Arg.Any<CancellationToken>())
            .Returns((UserSession?)null);

        GetSessionResult? result = await this.handler.HandleAsync(new GetSessionQuery(sessionId));

        result.ShouldBeNull();
    }

    [Fact]
    public async Task HandleAsync_WhenSessionExists_ReturnsSessionFields()
    {
        var userId = UserId.Create();
        UserSession session = UserSession.Create(userId, "192.0.2.10", "TestAgent", this.dateTimeProvider).Value;
        session.AddClientSession("management-web-client", this.dateTimeProvider);
        this.sessionRepository.GetByIdAsync(session.Id, Arg.Any<CancellationToken>())
            .Returns(session);

        GetSessionResult? result = await this.handler.HandleAsync(new GetSessionQuery(session.Id));

        result.ShouldNotBeNull();
        result.Id.ShouldBe(session.Id);
        result.UserId.ShouldBe(userId);
        result.IpAddress.ShouldBe("192.0.2.10");
        result.UserAgent.ShouldBe("TestAgent");
        result.Status.ShouldBe(SessionStatus.Active);
        result.ClientCount.ShouldBe(1);
        result.Applications.ShouldBeNull();
        await this.sessionRepository.DidNotReceive().GetApplicationNamesAsync(Arg.Any<string[]>(), Arg.Any<CancellationToken>());
        result.LastActivityAt.ShouldBe(session.LastActivityAt);
        result.ExpiresAt.ShouldBe(session.ExpiresAt);
        result.CreatedAt.ShouldBe(session.CreatedAt);
    }

    [Fact]
    public async Task HandleAsync_WhenAuthorized_ResolvesNamesInOneBatchAndKeepsUnknownClients()
    {
        UserSession session = UserSession.Create(UserId.Create(), "192.0.2.10", "TestAgent", this.dateTimeProvider).Value;
        session.AddClientSession("inventory", this.dateTimeProvider);
        session.AddClientSession("archived", this.dateTimeProvider);
        this.sessionRepository.GetByIdAsync(session.Id, Arg.Any<CancellationToken>()).Returns(session);
        this.sessionRepository.GetApplicationNamesAsync(Arg.Any<string[]>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<string, string> { ["inventory"] = "Inventory portal" });

        GetSessionResult? result = await this.handler.HandleAsync(new GetSessionQuery(session.Id, IncludeApplications: true));

        result.ShouldNotBeNull();
        result.Applications.ShouldNotBeNull();
        result.Applications["inventory"].ShouldBe("Inventory portal");
        result.Applications["archived"].ShouldBeNull();
        await this.sessionRepository.Received(1).GetApplicationNamesAsync(Arg.Is<string[]>(ids => ids.Length == 2), Arg.Any<CancellationToken>());
    }
}
