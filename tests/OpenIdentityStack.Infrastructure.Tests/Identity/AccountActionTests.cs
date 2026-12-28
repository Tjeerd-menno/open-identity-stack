using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Domain.Sessions;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Audit;
using OpenIdentityStack.Infrastructure.Identity;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Tests.Common;

namespace OpenIdentityStack.Infrastructure.Tests.Identity;

public sealed class AccountActionTests(SqliteTestFixture fixture) : IClassFixture<SqliteTestFixture>
{
    private readonly IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
    private readonly EphemeralDataProtectionProvider keys = new();

    private OpenIdentityStackDbContext CreateContext() => new(new DbContextOptionsBuilder<OpenIdentityStackDbContext>(fixture.Options)
        .AddInterceptors(new AccountNoticeInterceptor(this.keys)).Options);

    [Theory]
    [InlineData(AccountPurpose.Recovery)]
    [InlineData(AccountPurpose.Invitation)]
    public async Task CompetingRedemptions_OnlyOneCanSave(AccountPurpose purpose)
    {
        await fixture.ClearAllDataAsync();
        this.clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        string address = $"{Guid.NewGuid():N}@example.test";
        User user = purpose == AccountPurpose.Invitation ? User.Invite(address, "Owner", this.clock).Value :
            User.CreateLocal(address, "Owner", "original", this.clock).Value;
        if (purpose == AccountPurpose.Recovery) { user.VerifyEmail(this.clock).IsSuccess.ShouldBeTrue(); }
        await using (OpenIdentityStackDbContext seed = this.CreateContext())
        {
            seed.AddRange(user, new AccountAction
            {
                UserId = user.Id, Destination = address, Purpose = purpose, Revision = Guid.NewGuid(),
                ExpiresAt = this.clock.UtcNow.AddMinutes(10).ToUnixTimeSeconds()
            });
            await seed.SaveChangesAsync();
        }
        await using OpenIdentityStackDbContext first = this.CreateContext();
        await using OpenIdentityStackDbContext second = this.CreateContext();
        async Task StageAsync(OpenIdentityStackDbContext db, string hash)
        {
            User target = await db.Users.SingleAsync(u => u.Id == user.Id);
            AccountAction action = await db.AccountActions.SingleAsync(a => a.UserId == user.Id);
            target.SetOwnPassword(hash, this.clock).IsSuccess.ShouldBeTrue();
            if (purpose == AccountPurpose.Invitation) { target.VerifyEmail(this.clock).IsSuccess.ShouldBeTrue(); }
            db.AccountActions.Remove(action);
            db.AuditLogEntries.Add(new AuditLogEntry
            {
                UserId = target.Id.Value.ToString(), EntityId = target.Id.Value.ToString(), EntityType = "User",
                Action = "Account.PasswordChanged", Timestamp = this.clock.UtcNow
            });
        }
        await StageAsync(first, "winner");
        await StageAsync(second, "loser");
        await first.SaveChangesAsync();
        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        await using OpenIdentityStackDbContext verify = this.CreateContext();
        User saved = await verify.Users.SingleAsync(u => u.Id == user.Id);
        saved.PasswordHash.ShouldBe("winner");
        saved.CanAuthenticate().ShouldBeTrue();
        saved.SecurityVersion.ShouldBe(1);
        (await verify.AccountActions.AnyAsync(a => a.UserId == user.Id)).ShouldBeFalse();
        (await verify.AuditLogEntries.CountAsync()).ShouldBe(1);
        AccessRequestEmail notice = await verify.AccessRequestEmails.SingleAsync(e => e.Recipient == address);
        string body = AccountMail.Protector(this.keys, notice).Unprotect(notice.ProtectedAccountMessage!);
        body.ShouldNotContain("winner");
        body.ShouldNotContain("loser");
        body.ShouldContain("Your password changed");
    }

    [Fact]
    public async Task FailedSave_RetainsPasswordSessionAndOutstandingAction()
    {
        await fixture.ClearAllDataAsync();
        this.clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        User user = User.CreateLocal("original@example.test", "Owner", "original", this.clock).Value;
        user.VerifyEmail(this.clock).IsSuccess.ShouldBeTrue();
        UserSession session = UserSession.Create(user.Id, "127.0.0.1", "Testing", this.clock).Value;
        await using OpenIdentityStackDbContext db = this.CreateContext();
        var action = new AccountAction
        {
            UserId = user.Id, Destination = user.Email, Purpose = AccountPurpose.Recovery, Revision = Guid.NewGuid()
        };
        db.AddRange(user, session, action);
        await db.SaveChangesAsync();
        user.SetOwnPassword("pending", this.clock).IsSuccess.ShouldBeTrue();
        await AccountCredentialChanges.TerminateAsync(db, user, this.clock, CancellationToken.None);
        db.AccountActions.Remove(action);
        db.Users.Add(User.Invite(user.Email, "Conflicting account", this.clock).Value);
        await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync());
        await using OpenIdentityStackDbContext verify = this.CreateContext();
        (await verify.Users.SingleAsync()).PasswordHash.ShouldBe("original");
        (await verify.UserSessions.SingleAsync()).Status.ShouldBe(SessionStatus.Active);
        (await verify.AccountActions.SingleAsync()).Revision.ShouldBe(action.Revision);
    }
}
