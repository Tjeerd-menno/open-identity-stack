using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenIdentityStack.Application.Roles.Queries;
using OpenIdentityStack.Application.Users.Queries;
using OpenIdentityStack.Infrastructure.Resources;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Identity;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Tests.Common;

namespace OpenIdentityStack.Infrastructure.Tests.Identity;

public sealed class AccessMailTests(SqliteTestFixture fixture) : IClassFixture<SqliteTestFixture>
{
    private readonly EphemeralDataProtectionProvider testKeys = new();

    private readonly IOptions<AccessMailOptions> settings = Options.Create(new AccessMailOptions
    {
        Enabled = true, Host = "smtp.example.test", From = "identity@example.test",
        Administrators = ["review@example.test", "REVIEW@example.test", "backup@example.test"],
        ReviewUrl = "https://admin.example.test/access-requests", AccountUrl = "https://login.example.test/Account/AccessRequests"
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InfrastructureRegistrationFollowsOptIn(bool enabled)
    {
        IConfigurationRoot config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AccessRequestEmail:Enabled"] = enabled.ToString(),
            ["AccessRequestEmail:Host"] = this.settings.Value.Host,
            ["AccessRequestEmail:From"] = this.settings.Value.From,
            ["AccessRequestEmail:Administrators:0"] = this.settings.Value.Administrators[0],
            ["AccessRequestEmail:ReviewUrl"] = this.settings.Value.ReviewUrl,
            ["AccessRequestEmail:AccountUrl"] = this.settings.Value.AccountUrl
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddInfrastructure("Data Source=:memory:", config, "Testing");
        services.Any(service => service.ServiceType == typeof(IHostedService) &&
            service.ImplementationType == typeof(AccessMailWorker)).ShouldBeTrue();
        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IAccessMailSender>().ShouldBeOfType<SmtpAccessMailSender>();
        OpenIdentityStackDbContext db = scope.ServiceProvider.GetRequiredService<OpenIdentityStackDbContext>();
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();
        await SeedAsync(db);
        (await db.AccessRequestEmails.CountAsync()).ShouldBe(enabled ? 1 : 0);
    }

    [Fact]
    public async Task SavedSettingsControlQueueAndTestWithoutRevealingOrRedirectingSecrets()
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = this.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await db.Database.BeginTransactionAsync();
        var sender = new RecordingSender();
        var protection = new EphemeralDataProtectionProvider();
        var service = new AccessMailSettings(db, this.settings, protection, sender);
        MailConfiguration initial = await service.ReadAsync(CancellationToken.None);
        string password = Guid.NewGuid().ToString();
        MailConfiguration paused = (await service.SaveAsync(initial with
        {
            Username = "mailer", Enabled = false, Administrators = ["ops@example.test", "ops@example.test"]
        }, password, CancellationToken.None)).Value;
        paused.HasPassword.ShouldBeTrue();
        paused.Administrators.Length.ShouldBe(1);
        AccessMailOptions stored = await db.AccessMailSettings.AsNoTracking().SingleAsync();
        stored.Password.ShouldBeNull();
        stored.ProtectedPassword.ShouldNotBe(password);
        stored.Protector(protection).Unprotect(stored.ProtectedPassword!).ShouldBe(password);
        (await service.SaveAsync(initial, null, CancellationToken.None)).IsFailure.ShouldBeTrue();
        (await service.SaveAsync(paused with { Host = "other.example.test" }, null, CancellationToken.None)).IsFailure.ShouldBeTrue();
        (await service.SendTestAsync(paused.Revision, "other@example.test", CancellationToken.None)).IsFailure.ShouldBeTrue();
        (await service.SendTestAsync(paused.Revision, "ops@example.test", CancellationToken.None)).IsSuccess.ShouldBeTrue();
        sender.Messages.Single().Subject.ShouldContain("test email");
        MailConfiguration enabled = (await service.SaveAsync(paused with { Enabled = true }, null, CancellationToken.None)).Value;
        (await service.SendTestAsync(paused.Revision, "ops@example.test", CancellationToken.None)).IsFailure.ShouldBeTrue();
        await SeedAsync(db);
        (await db.AccessRequestEmails.SingleAsync(item => item.Status == "pending")).Administrator.ShouldBe("ops@example.test");
        (await service.HistoryAsync("sent", 1, CancellationToken.None)).Items.Single().Kind.ShouldBe("Test email");
        MailConfiguration disabled = (await service.SaveAsync(enabled with { Enabled = false, Username = null }, null, CancellationToken.None)).Value;
        disabled.HasPassword.ShouldBeFalse();
        await this.Worker(sender).ProcessAsync(db, CancellationToken.None);
        sender.Messages.Count.ShouldBe(1);
        await service.SaveAsync(disabled with { Enabled = true }, null, CancellationToken.None);
        await this.Worker(sender).ProcessAsync(db, CancellationToken.None);
        sender.Messages.Count.ShouldBe(2);
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task TemplatesMustFitRealDurationsAndUpdatedLinks()
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = this.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await db.Database.BeginTransactionAsync();
        var sender = new RecordingSender();
        var service = new AccessMailSettings(db, this.settings, this.testKeys, sender);
        string subject = new string('x', 104) + string.Concat(Enumerable.Repeat("{{request_id}}", 4)) + "{{duration_minutes}}";
        var draft = new MailDraft("submitted", Guid.Empty, subject, "Review this request.");
        (await service.SaveTemplateAsync(draft, "editor", CancellationToken.None)).IsFailure.ShouldBeTrue();
        (await db.AccessMailTemplateVersions.CountAsync()).ShouldBe(0);

        draft = draft with { Subject = "{{review_url}}" };
        (await service.SaveTemplateAsync(draft, "editor", CancellationToken.None)).IsSuccess.ShouldBeTrue();
        MailConfiguration initial = await service.ReadAsync(CancellationToken.None);
        string longUrl = initial.ReviewUrl + "/" + new string('a', 250);
        (await service.SaveAsync(initial with { ReviewUrl = longUrl }, null, CancellationToken.None)).IsFailure.ShouldBeTrue();
        (await service.ReadAsync(CancellationToken.None)).ReviewUrl.ShouldBe(initial.ReviewUrl);

        // A deployment can still change configuration outside the console.
        await SeedAsync(db);
        this.settings.Value.ReviewUrl = longUrl;
        await this.Worker(sender).ProcessAsync(db, CancellationToken.None);
        sender.Messages.ShouldBeEmpty();
        MailDeliveryPage failed = await service.HistoryAsync("failed", 1, CancellationToken.None);
        failed.Items.ShouldNotBeEmpty();
        foreach (MailDelivery delivery in failed.Items)
        {
            delivery.LastError!.ShouldContain("template");
            delivery.NextRetryAt.ShouldBeNull();
            delivery.CanRetry.ShouldBeTrue();
        }
        await transaction.RollbackAsync();
    }

    [Theory]
    [InlineData("submitted", "{{review_url}}")]
    [InlineData("approved", "{{expires_at}} {{account_url}}")]
    [InlineData("denied", "{{account_url}}")]
    public async Task TemplatesRenderSampleAndRealValuesOnlyAfterPublication(string kind, string link)
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = this.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await db.Database.BeginTransactionAsync();
        var sender = new RecordingSender();
        var service = new AccessMailSettings(db, this.settings, this.testKeys, sender);
        var draft = new MailDraft(kind, Guid.Empty, "Access for {{duration_minutes}} minutes", "Reference {{request_id}}\n" + link);
        MailContent sample = (await service.PreviewAsync(draft, CancellationToken.None)).Value;
        sample.Subject.ShouldBe("Access for 60 minutes");
        sample.Body.ShouldNotContain("{{");
        (await service.SendTestAsync(Guid.Empty, "review@example.test", CancellationToken.None, draft)).IsSuccess.ShouldBeTrue();
        sender.Messages.Single().Subject.ShouldBe("[Test] " + sample.Subject);
        sender.Messages.Single().Body.ShouldBe(sample.Body);
        (await db.AccessMailTemplates.CountAsync()).ShouldBe(0);
        (await service.SaveTemplateAsync(draft, "editor", CancellationToken.None)).IsSuccess.ShouldBeTrue();
        (await service.SaveTemplateAsync(draft, "editor", CancellationToken.None)).IsFailure.ShouldBeTrue();
        RoleAccessRequest request = await SeedAsync(db);
        if (kind != "submitted")
        {
            request.Review("reviewer", DateTimeOffset.UtcNow, kind == "approved" ? DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeSeconds() : null);
            await db.SaveChangesAsync();
        }
        await this.Worker(sender).ProcessAsync(db, CancellationToken.None);
        var delivered = sender.Messages.Where(item => item.Subject == "Access for 15 minutes").ToList();
        delivered.Count.ShouldBe(kind == "submitted" ? 2 : 1);
        delivered.First().Body.ShouldContain(request.Id.ToString());
        delivered.First().Body.ShouldNotContain(request.Justification);
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task FailedDraftRetryUsesProtectedSampleAndClearsItAfterSuccess()
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = this.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await db.Database.BeginTransactionAsync();
        var sender = new RecordingSender { FailOnce = true };
        var service = new AccessMailSettings(db, this.settings, this.testKeys, sender);
        var draft = new MailDraft("approved", Guid.Empty, "My subject", "Unpublished sample");
        (await service.SendTestAsync(Guid.Empty, "review@example.test", CancellationToken.None, draft)).IsFailure.ShouldBeTrue();
        AccessRequestEmail failed = await db.AccessRequestEmails.AsNoTracking().SingleAsync();
        failed.ProtectedTestMessage!.ShouldNotContain(draft.Body);
        (await service.RetryAsync(failed.Id, 1, CancellationToken.None)).IsSuccess.ShouldBeTrue();
        await this.Worker(sender).ProcessAsync(db, CancellationToken.None);
        sender.Messages.Single().Body.ShouldBe(draft.Body);
        (await db.AccessRequestEmails.AsNoTracking().SingleAsync()).ProtectedTestMessage.ShouldBeNull();
        await transaction.RollbackAsync();
    }

    [Theory]
    [InlineData("Hello\r\nInjected", "Body")]
    [InlineData("Subject", "{{justification}}")]
    [InlineData("Subject", "{{expires_at}}")]
    [InlineData("Subject", "{{request_id}")]
    [InlineData("Subject", " ")]
    public void TemplateRejectsUnsafeOrUnavailableFields(string subject, string body)
    {
        MailTemplates.Sample(new MailDraft("denied", Guid.Empty, subject, body), this.settings.Value).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void ConfigurationRequiresValidRecipientsAndSecureLinks()
    {
        AccessMailOptions options = this.settings.Value;
        options.IsValid().ShouldBeTrue();
        options.AccountUrl = "http://login.example.test/";
        options.IsValid().ShouldBeFalse();
        options.AccountUrl = "https://login.example.test/";
        options.Administrators = [];
        options.IsValid().ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyCommittedRequestsAndDecisionsReachTheirRecipients(bool approved)
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = this.CreateContext();
        RoleAccessRequest request = await SeedAsync(db);
        var sender = new RecordingSender();
        AccessMailWorker worker = this.Worker(sender);
        await worker.ProcessAsync(db, CancellationToken.None);
        sender.Messages.Select(mail => mail.Address).Order().ShouldBe(["backup@example.test", "review@example.test"]);
        sender.Messages.All(mail => mail.Body.Contains(this.settings.Value.ReviewUrl, StringComparison.Ordinal)).ShouldBeTrue();
        request.Review("reviewer", DateTimeOffset.UtcNow, approved ? DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeSeconds() : null);
        await db.SaveChangesAsync();
        await db.SaveChangesAsync();
        await using OpenIdentityStackDbContext restarted = this.CreateContext();
        await worker.ProcessAsync(restarted, CancellationToken.None);
        await worker.ProcessAsync(restarted, CancellationToken.None);
        sender.Messages.Count.ShouldBe(3);
        (string Address, string Subject, string Body) decision = sender.Messages.Last();
        decision.Address.ShouldBe("requester@example.test");
        decision.Subject.ShouldContain(approved ? "approved" : "denied");
        decision.Body.ShouldContain(this.settings.Value.AccountUrl);
        decision.Body.ShouldContain("15 minutes");
        decision.Body.Contains("Scheduled expiry", StringComparison.Ordinal).ShouldBe(approved);
        sender.Messages.All(mail => !mail.Body.Contains(request.Justification, StringComparison.Ordinal)).ShouldBeTrue();
        var service = new AccessMailSettings(restarted, this.settings, new EphemeralDataProtectionProvider(), sender);
        MailDeliveryPage history = await service.HistoryAsync("sent", 1, CancellationToken.None);
        history.Total.ShouldBe(3);
        MailDelivery sent = history.Items.Single(item => item.Recipient == "requester@example.test");
        sent.Kind.ShouldBe(approved ? "Request approved" : "Request denied");
        sent.SentAt.ShouldNotBeNull();
        sent.CanRetry.ShouldBeFalse();
        (await service.RetryAsync(sent.Id, sent.Failures, CancellationToken.None)).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task RollbackDiscardsNotifications()
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = this.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await db.Database.BeginTransactionAsync();
        await SeedAsync(db);
        (await db.AccessRequestEmails.CountAsync()).ShouldBe(2);
        await transaction.RollbackAsync();
        (await db.AccessRequestEmails.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ConcurrentWorkers_TakeOneFreshSnapshotForTheSameOccurrence()
    {
        DbContextOptions<OpenIdentityStackDbContext> options = new DbContextOptionsBuilder<OpenIdentityStackDbContext>()
            .UseSqlite($"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False").Options;
        await using var db = new OpenIdentityStackDbContext(options);
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(now);
        Role role = Role.Create("scheduled", null).Value;
        var schedule = new AccessReview
        {
            Scope = "role", TargetId = role.Id.Value, Target = role.Name, State = "open", IntervalDays = 1,
            OpenedAt = now.AddDays(-1).ToUnixTimeSeconds(), DueAt = now.AddHours(-12).ToUnixTimeSeconds(),
            NextRun = now.ToUnixTimeSeconds()
        };
        User user = User.CreateFederated("member@example.test", "Member", clock).Value;
        db.AddRange(schedule, role, user, RoleAssignment.ForUser(user.Id, role.Id).Value);
        await db.SaveChangesAsync();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task PollAsync()
        {
            await using var workerDb = new OpenIdentityStackDbContext(options);
            var service = new AccessReviewService(workerDb, Substitute.For<IGetUserEffectiveRolesQueryHandler>(), clock);
            await ready.Task;
            await service.TickAsync(default);
        }
        var both = Task.WhenAll(PollAsync(), PollAsync());
        ready.SetResult();
        await both;
        AccessReview next = await db.AccessReviews.AsNoTracking().Include(r => r.Items).SingleAsync(r => r.ScheduleId == schedule.Id);
        next.Occurrence.ShouldBe(now.ToUnixTimeSeconds());
        next.Items.Count.ShouldBe(1);
        schedule.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReviewSchedule_CoalescesMissedCyclesAndChecksRecipientsBeforeDispatch()
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = fixture.CreateDbContext();
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(-12);
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(start);
        User reviewer = User.CreateLocal("owner@example.test", "Owner", Guid.NewGuid().ToString(), clock).Value;
        reviewer.VerifyEmail(clock).IsSuccess.ShouldBeTrue();
        Role role = Role.Create("support", null).Value;
        role.SetPermissions(["users:read"]);
        db.AddRange(reviewer, role, RoleAssignment.ForUser(reviewer.Id, role.Id).Value);
        var review = new AccessReview
        {
            Scope = "role", TargetId = role.Id.Value, Target = role.Name, ReviewerId = reviewer.Id.Value,
            DueAt = start.AddDays(2).ToUnixTimeSeconds(), IntervalDays = 3
        };
        db.AccessReviews.Add(review);
        await db.SaveChangesAsync();
        IGetUserEffectiveRolesQueryHandler roles = Substitute.For<IGetUserEffectiveRolesQueryHandler>();
        Result<IReadOnlyList<RoleDto>> effective = new List<RoleDto> { new(role.Id.Value, "admin", "Admin", null, false, true, ["*"]) };
        roles.HandleAsync(reviewer.Id, Arg.Any<CancellationToken>()).Returns(effective);
        var services = new ServiceCollection();
        services.AddSingleton(db);
        services.AddSingleton(roles);
        services.AddSingleton(clock);
        services.AddScoped<AccessReviewService>();
        await using ServiceProvider provider = services.BuildServiceProvider();
        var sender = new RecordingSender();
        var worker = new AccessMailWorker(provider.GetRequiredService<IServiceScopeFactory>(), this.settings,
            sender, NullLogger<AccessMailWorker>.Instance, this.testKeys);
        var service = new AccessReviewService(db, roles, clock);
        await service.OpenAsync(review, "test", default);
        await db.SaveChangesAsync();
        await worker.ProcessAsync(db, default);
        sender.Messages.Single().Address.ShouldBe(reviewer.Email);
        sender.Messages.Single().Body.ShouldContain("https://admin.example.test/access-reviews");
        clock.UtcNow.Returns(start.AddDays(1));
        await service.TickAsync(default);
        await service.TickAsync(default);
        (await db.AccessRequestEmails.CountAsync(e => e.ReviewNotice == "due")).ShouldBe(1);
        review.Items.Single().ReviewerId = null;
        await db.SaveChangesAsync();
        await worker.ProcessAsync(db, default);
        sender.Messages.Count.ShouldBe(1);
        review.Items.Single().ReviewerId = reviewer.Id.Value;
        review.Paused = true;
        db.RoleAssignments.Remove(await db.RoleAssignments.SingleAsync());
        await db.SaveChangesAsync();
        clock.UtcNow.Returns(start.AddDays(10));
        await service.TickAsync(default);
        (await db.AccessReviews.CountAsync()).ShouldBe(1);
        review.Paused = false;
        await db.SaveChangesAsync();
        await service.TickAsync(default);
        await service.TickAsync(default);
        (await db.AccessRequestEmails.CountAsync(e => e.ReviewNotice == "overdue")).ShouldBe(1);
        AccessReview next = await db.AccessReviews.Include(r => r.Items).SingleAsync(r => r.ScheduleId == review.Id);
        next.Occurrence.ShouldBe(start.AddDays(9).ToUnixTimeSeconds());
        next.DueAt.ShouldBe(start.AddDays(12).ToUnixTimeSeconds());
        next.Items.ShouldBeEmpty();
        review.Items.Count.ShouldBe(1);
        review.NextRun.ShouldBe(start.AddDays(12).ToUnixTimeSeconds());
        review.State = "cancelled";
        await db.SaveChangesAsync();
        await worker.ProcessAsync(db, default);
        sender.Messages.Count.ShouldBe(1);
    }

    [Fact]
    public async Task FailedRecipientRetriesIndependentlyAndLeasedMessagesAreSkipped()
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = this.CreateContext();
        await SeedAsync(db);
        await using OpenIdentityStackDbContext second = this.CreateContext();
        var sender = new RecordingSender { FailOnce = true };
        AccessMailWorker worker = this.Worker(sender);
        sender.DuringDelivery = () => worker.ProcessAsync(second, CancellationToken.None);
        await worker.ProcessAsync(db, CancellationToken.None);
        await worker.ProcessAsync(second, CancellationToken.None);
        sender.Messages.Count.ShouldBe(1);
        AccessRequestEmail pending = await second.AccessRequestEmails.AsNoTracking().SingleAsync(row => row.Status == "failed");
        pending.Failures.ShouldBe(1);
        pending.AvailableAt.ShouldBeGreaterThan(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await second.AccessRequestEmails.Where(row => row.Status == "failed")
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.AvailableAt, 0L));
        await worker.ProcessAsync(second, CancellationToken.None);
        sender.Messages.Count.ShouldBe(2);
        sender.Messages.Select(mail => mail.Address).Distinct().Count().ShouldBe(2);
        (await db.AccessRequestEmails.CountAsync(row => row.Status == "sent")).ShouldBe(2);
    }

    [Fact]
    public async Task HistoryRetryIsAtomicAndDoesNotExposeRawExceptions()
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = this.CreateContext();
        var sender = new RecordingSender { FailOnce = true };
        var service = new AccessMailSettings(db, this.settings, new EphemeralDataProtectionProvider(), sender);
        await SeedAsync(db);
        (await service.HistoryAsync("pending", 1, CancellationToken.None)).Total.ShouldBe(2);
        AccessMailWorker worker = this.Worker(sender);
        await worker.ProcessAsync(db, CancellationToken.None);
        MailDelivery failed = (await service.HistoryAsync("failed", 1, CancellationToken.None)).Items.Single();
        failed.CanRetry.ShouldBeTrue();
        failed.NextRetryAt.ShouldNotBeNull();
        failed.LastError!.ShouldContain("timed out");
        failed.LastError!.ShouldNotContain("private detail");
        (await service.RetryAsync(failed.Id, 0, CancellationToken.None)).IsFailure.ShouldBeTrue();
        (await service.RetryAsync(failed.Id, 1, CancellationToken.None)).IsSuccess.ShouldBeTrue();
        (await service.RetryAsync(failed.Id, 1, CancellationToken.None)).IsFailure.ShouldBeTrue();
        (await service.HistoryAsync("pending", 1, CancellationToken.None)).Items.Single().Id.ShouldBe(failed.Id);
        await worker.ProcessAsync(db, CancellationToken.None);
        MailDeliveryPage delivered = await service.HistoryAsync("sent", 1, CancellationToken.None);
        delivered.Total.ShouldBe(2);
        delivered.Items.Single(item => item.Id == failed.Id).LastError.ShouldBe(failed.LastError);
        sender.Messages.Count.ShouldBe(2);
    }

    [Fact]
    public async Task RemovedReviewerIsSkippedAndCannotBeRetried()
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = this.CreateContext();
        var sender = new RecordingSender();
        var service = new AccessMailSettings(db, this.settings, new EphemeralDataProtectionProvider(), sender);
        await SeedAsync(db);
        this.settings.Value.Administrators = ["backup@example.test"];
        await this.Worker(sender).ProcessAsync(db, CancellationToken.None);
        sender.Messages.Single().Address.ShouldBe("backup@example.test");
        MailDelivery skipped = (await service.HistoryAsync("skipped", 1, CancellationToken.None)).Items.Single();
        skipped.SentAt.ShouldBeNull();
        skipped.CanRetry.ShouldBeFalse();
        (await service.RetryAsync(skipped.Id, 0, CancellationToken.None)).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task TestEmailFailureWaitsForExplicitRetry()
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = this.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction = await db.Database.BeginTransactionAsync();
        this.settings.Value.Enabled = false;
        var sender = new RecordingSender { FailOnce = true };
        var service = new AccessMailSettings(db, this.settings, new EphemeralDataProtectionProvider(), sender);
        (await service.SendTestAsync(Guid.Empty, "review@example.test", CancellationToken.None)).IsFailure.ShouldBeTrue();
        AccessMailWorker worker = this.Worker(sender);
        await worker.ProcessAsync(db, CancellationToken.None);
        sender.Messages.ShouldBeEmpty();
        MailDelivery failed = (await service.HistoryAsync("failed", 1, CancellationToken.None)).Items.Single();
        failed.NextRetryAt.ShouldBeNull();
        (await service.RetryAsync(failed.Id, failed.Failures, CancellationToken.None)).IsSuccess.ShouldBeTrue();
        await worker.ProcessAsync(db, CancellationToken.None);
        sender.Messages.Single().Subject.ShouldContain("test email");
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task AccountMail_UsesTrustedIssuerAndSingleUsePurposeAndNeverLeaksTheLinkIntoHistory()
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = this.CreateContext();
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx = await db.Database.BeginTransactionAsync();
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        clock.UtcNow.Returns(now);
        var sender = new RecordingSender { FailOnce = true };
        var settings = new AccessMailSettings(db, this.settings, this.testKeys, sender);
        IConfigurationRoot configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenIddict:Issuer"] = "https://issuer.example.test"
        }).Build();
        var mail = new AccountMail(db, this.testKeys, configuration, clock);
        User user = User.CreateLocal("review@example.test", "Reviewer", "stored-hash", clock).Value;
        user.VerifyEmail(clock).IsSuccess.ShouldBeTrue();
        db.Users.Add(user);
        (await mail.IssueAsync(user, AccountPurpose.Recovery, user.Email, CancellationToken.None)).ShouldBeTrue();
        await db.SaveChangesAsync();
        (await mail.IssueAsync(user, AccountPurpose.Recovery, user.Email, CancellationToken.None)).ShouldBeFalse();
        AccessMailWorker worker = this.Worker(sender);
        await worker.ProcessAsync(db, CancellationToken.None);
        MailDelivery failed = (await settings.HistoryAsync("failed", 1, CancellationToken.None)).Items.Single();
        failed.Kind.ShouldBe("Account security");
        failed.NextRetryAt.ShouldNotBeNull();
        (await settings.RetryAsync(failed.Id, failed.Failures, CancellationToken.None)).IsSuccess.ShouldBeTrue();
        await worker.ProcessAsync(db, CancellationToken.None);
        string body = sender.Messages.Single().Body;
        body.ShouldContain("https://issuer.example.test/Account/Reset#");
        string code = body.Split('#')[1].Split('\n')[0];
        (await mail.FindAsync(AccountPurpose.Email, code, CancellationToken.None)).ShouldBeNull();
        (await mail.FindAsync(AccountPurpose.Recovery, code, CancellationToken.None)).ShouldNotBeNull();
        (await db.AccessRequestEmails.AsNoTracking().SingleAsync()).ProtectedAccountMessage.ShouldBeNull();
        clock.UtcNow.Returns(now.AddMinutes(15));
        (await mail.FindAsync(AccountPurpose.Recovery, code, CancellationToken.None)).ShouldBeNull();
        (await mail.IssueAsync(user, AccountPurpose.Recovery, user.Email, CancellationToken.None)).ShouldBeTrue();
        await db.SaveChangesAsync();
        clock.UtcNow.Returns(now);
        (await mail.FindAsync(AccountPurpose.Recovery, code, CancellationToken.None)).ShouldBeNull();
        user.PasswordHash.ShouldBe("stored-hash");
        await tx.RollbackAsync();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task RecoveryRequiresSuccessfulDeliveryEvenWhenResolutionOverlapsMail(bool paused, bool fail)
    {
        await using var db = new OpenIdentityStackDbContext(new DbContextOptionsBuilder<OpenIdentityStackDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();
        db.HealthSubscriptions.Add(new HealthSubscription
        {
            Categories = ["providers"], Severities = ["critical"], Recipients = ["review@example.test"], Recovery = true
        });
        await db.SaveChangesAsync();
        var sender = new RecordingSender { FailOnce = fail };
        AccessMailWorker mail = this.Worker(sender);
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        var findings = new HealthFindings(db, clock, new AccessMailSettings(db, this.settings, this.testKeys, sender));
        Task Resolve() => findings.EvaluateAsync("providers", (_, _) => Task.FromResult<List<HealthSignal>>([]), default);

        this.settings.Value.Enabled = !paused;
        await findings.EvaluateAsync("providers", (_, _) => Task.FromResult<List<HealthSignal>>(
            [new("default", "critical", "unavailable")]), default);
        if (paused)
        {
            await mail.ProcessAsync(db, default);
            sender.Messages.ShouldBeEmpty();
            this.settings.Value.Enabled = true;
        }
        else
        {
            sender.DuringDelivery = async () =>
            {
                await Resolve();
                await mail.ProcessAsync(db, default);
                sender.Messages.ShouldBeEmpty();
            };
        }
        await mail.ProcessAsync(db, default);
        sender.Messages.Count.ShouldBe(fail ? 0 : 1);
        if (paused)
        {
            this.settings.Value.Enabled = false;
            await Resolve();
            this.settings.Value.Enabled = true;
        }
        // Expire the lease taken by the overlapping worker.
        await db.AccessRequestEmails.Where(e => e.HealthNotice == "recovered")
            .ExecuteUpdateAsync(setters => setters.SetProperty(e => e.AvailableAt, 0L));
        await mail.ProcessAsync(db, default);
        await mail.ProcessAsync(db, default);
        sender.Messages.Count.ShouldBe(fail ? 0 : 2);
        if (!fail) { sender.Messages.Last().Subject.ShouldContain("recovered"); }
    }

    [Fact]
    public async Task HealthFindings_SerializeWorkersPreserveHistoryAndRecheckDelivery()
    {
        DbContextOptions<OpenIdentityStackDbContext> options = new DbContextOptionsBuilder<OpenIdentityStackDbContext>()
            .UseSqlite($"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False").Options;
        await using var db = new OpenIdentityStackDbContext(options);
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();
        DateTimeOffset start = DateTimeOffset.UtcNow;
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(start);
        var sender = new RecordingSender();
        AccessMailWorker mail = this.Worker(sender);
        async Task Poll(string? threshold, string category = "credentials")
        {
            await using var store = new OpenIdentityStackDbContext(options);
            var service = new HealthFindings(store, clock, new AccessMailSettings(store, this.settings, this.testKeys, sender));
            await service.EvaluateAsync(category, (_, _) =>
            {
                if (threshold == "unknown") { throw new IOException("private detail"); }
                return Task.FromResult<List<HealthSignal>>(threshold is null ? [] :
                    [new("private-target", threshold == "7d" ? "critical" : "warning", threshold)]);
            }, default);
        }
        await Poll("30d", "owners");
        (await db.AccessRequestEmails.CountAsync()).ShouldBe(0);
        var route = new HealthSubscription
        {
            Categories = ["credentials"], Severities = ["warning", "critical"], Recipients = ["review@example.test"], Recovery = true
        };
        db.HealthSubscriptions.Add(route);
        await db.SaveChangesAsync();
        await Poll("overdue", "reviews");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Replica() { await gate.Task; await Poll("30d"); }
        var concurrent = Task.WhenAll(Replica(), Replica());
        gate.SetResult();
        await concurrent;
        (await db.AccessRequestEmails.CountAsync()).ShouldBe(1);
        await Poll("unknown");
        await mail.ProcessAsync(db, default);
        sender.Messages.ShouldBeEmpty();
        (await db.AccessRequestEmails.AsNoTracking().SingleAsync()).Status.ShouldBe("pending");
        await Poll("30d");
        await mail.ProcessAsync(db, default);
        sender.Messages.Count.ShouldBe(1);
        HealthFinding first = await db.HealthFindings.SingleAsync(f => f.Category == "credentials");
        first.AcknowledgedAt = start;
        first.AcknowledgedBy = "operator";
        first.AcknowledgedThreshold = first.Threshold;
        await db.SaveChangesAsync();
        clock.UtcNow.Returns(start.AddDays(1));
        await Poll("unknown");
        await db.Entry(first).ReloadAsync();
        first.Unknown.ShouldBeTrue();
        first.ResolvedAt.ShouldBeNull();
        first.FirstSeen.ShouldBe(first.LastSeen);
        await Poll("14d");
        (await db.AccessRequestEmails.CountAsync()).ShouldBe(1);
        await Poll("7d");
        await db.Entry(first).ReloadAsync();
        first.AcknowledgedBy.ShouldBe("operator");
        first.Unknown.ShouldBeFalse();
        sender.FailOnce = true;
        await mail.ProcessAsync(db, default);
        AccessRequestEmail failed = await db.AccessRequestEmails.AsNoTracking().SingleAsync(e => e.Status == "failed");
        failed.LastError!.ShouldNotContain("private detail");
        var settings = new AccessMailSettings(db, this.settings, this.testKeys, sender);
        var health = new HealthFindings(db, clock, settings);
        (await health.DeliveryFailedAsync(default)).ShouldBeFalse();
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            (await settings.RetryAsync(failed.Id, attempt, default)).IsSuccess.ShouldBeTrue();
            if (attempt == 3) { break; }
            sender.FailOnce = true;
            await mail.ProcessAsync(db, default);
        }
        (await health.DeliveryFailedAsync(default)).ShouldBeTrue();
        await Poll("failed", "mail");
        (await db.AccessRequestEmails.CountAsync()).ShouldBe(2);
        await mail.ProcessAsync(db, default);
        (await health.DeliveryFailedAsync(default)).ShouldBeFalse();
        await Poll(null, "mail");
        await Poll(null);
        await Poll(null);
        await mail.ProcessAsync(db, default);
        sender.Messages.Count.ShouldBe(3);
        sender.Messages.Last().Subject.ShouldContain("recovered");
        sender.Messages.ShouldAllBe(m => !m.Body.Contains("private-target"));
        await Poll("7d");
        route.Recipients = [];
        await db.SaveChangesAsync();
        await mail.ProcessAsync(db, default);
        sender.Messages.Count.ShouldBe(3);
        (await db.AccessRequestEmails.CountAsync(e => e.Status == "skipped")).ShouldBe(1);
        (await db.HealthFindings.CountAsync(f => f.Category == "credentials")).ShouldBe(2);
        (await db.HealthFindings.SingleAsync(f => f.Category == "credentials" && f.ResolvedAt == null)).Id.ShouldNotBe(first.Id);
    }

    private OpenIdentityStackDbContext CreateContext() => new(new DbContextOptionsBuilder<OpenIdentityStackDbContext>(fixture.Options)
        .AddInterceptors(new AccessMailInterceptor(this.settings)).Options);

    private AccessMailWorker Worker(RecordingSender sender) =>
        new(Substitute.For<IServiceScopeFactory>(), this.settings, sender, NullLogger<AccessMailWorker>.Instance, this.testKeys);

    private static async Task<RoleAccessRequest> SeedAsync(OpenIdentityStackDbContext db)
    {
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        User user = User.CreateLocal("requester@example.test", "Requester", Guid.NewGuid().ToString(), clock).Value;
        Role role = Role.Create("custom", "Custom", null).Value;
        var request = new RoleAccessRequest
        {
            UserId = user.Id, RoleId = role.Id, DurationMinutes = 15, Justification = "Private incident details"
        };
        db.AddRange(role, user, request);
        await db.SaveChangesAsync();
        return request;
    }

    private sealed class RecordingSender : IAccessMailSender
    {
        public List<(string Address, string Subject, string Body)> Messages { get; } = [];
        public bool FailOnce { get; set; }
        public Func<Task>? DuringDelivery { get; set; }

        public async Task SendAsync(AccessMailOptions options, string recipient, string subject, string body, CancellationToken ct)
        {
            if (this.DuringDelivery is { } callback)
            {
                this.DuringDelivery = null;
                await callback();
            }
            if (this.FailOnce && recipient == "review@example.test")
            {
                this.FailOnce = false;
                throw new TimeoutException("private detail");
            }
            this.Messages.Add((recipient, subject, body));
        }
    }
}
