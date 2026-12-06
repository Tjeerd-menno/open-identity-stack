using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.ApplicationPermissions;
using SharedKernel;

namespace OpenIdentityStack.Application.Tests.ApplicationPermissions;

public sealed class ApplicationPermissionTransactionsTests
{
    private readonly RollingBackTransactionRunner runner = new();
    private readonly RecordingAuditWriter writer;
    private readonly ApplicationPermissionTransactions transactions;

    public ApplicationPermissionTransactionsTests()
    {
        this.writer = new RecordingAuditWriter(this.runner);
        this.transactions = new ApplicationPermissionTransactions(this.runner, this.writer);
    }

    [Fact]
    public async Task ExecuteAsync_WhenOperationFails_WritesRefusalsAfterRollbackAndDropsSuccesses()
    {
        Result<int> result = await this.transactions.ExecuteAsync<int>(
            async (audit, cancellationToken) =>
            {
                await audit.WriteAsync("DeletePermission", "actor-1", "app-1", ApplicationPermissionAudit.Succeeded, cancellationToken);
                await audit.WriteAsync("DeletePermission", "actor-1", "app-1", "Denied", cancellationToken);
                return DomainError.Forbidden("Test.Forbidden", "Denied.");
            },
            TestContext.Current.CancellationToken);

        result.IsFailure.ShouldBeTrue();
        this.runner.RolledBack.ShouldBeTrue();
        this.writer.Entries.ShouldBe([new AuditEntry("DeletePermission", "Denied", InTransaction: false)]);
    }

    [Fact]
    public async Task ExecuteAsync_WhenOperationSucceeds_WritesEveryAuditInsideTheTransaction()
    {
        Result<int> result = await this.transactions.ExecuteAsync<int>(
            async (audit, cancellationToken) =>
            {
                await audit.WriteAsync("DeletePermission", "actor-1", "app-1", ApplicationPermissionAudit.Succeeded, cancellationToken);
                return 1;
            },
            TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        this.runner.RolledBack.ShouldBeFalse();
        this.writer.Entries.ShouldBe([new AuditEntry("DeletePermission", ApplicationPermissionAudit.Succeeded, InTransaction: true)]);
    }

    [Fact]
    public async Task ImmediateAudit_InsideTransaction_ThrowsAndNamesTheTransactionalAudit()
    {
        InvalidOperationException exception = await Should.ThrowAsync<InvalidOperationException>(() =>
            this.transactions.ExecuteAsync<int>(
                async (_, cancellationToken) =>
                {
                    await this.transactions.Audit.WriteAsync("DeletePermission", "actor-1", "app-1", "Denied", cancellationToken);
                    return 1;
                },
                TestContext.Current.CancellationToken));

        exception.Message.ShouldContain("ApplicationPermissionAudit passed to the ApplicationPermissionTransactions.ExecuteAsync operation");
        this.writer.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task ImmediateAudit_OutsideTransaction_WritesNow()
    {
        await this.transactions.Audit.WriteAsync("ListPermissionHistory", "actor-1", null, "Denied", TestContext.Current.CancellationToken);

        this.writer.Entries.ShouldBe([new AuditEntry("ListPermissionHistory", "Denied", InTransaction: false)]);
    }

    private sealed record AuditEntry(string Action, string Result, bool InTransaction);

    private sealed class RollingBackTransactionRunner : IApplicationPermissionTransactionRunner
    {
        public bool InTransaction { get; private set; }

        public bool RolledBack { get; private set; }

        public async Task<Result<T>> ExecuteAsync<T>(
            Func<CancellationToken, Task<Result<T>>> operation,
            CancellationToken cancellationToken = default)
        {
            this.InTransaction = true;
            try
            {
                Result<T> result = await operation(cancellationToken);
                this.RolledBack = result.IsFailure;
                return result;
            }
            catch
            {
                this.RolledBack = true;
                throw;
            }
            finally
            {
                this.InTransaction = false;
            }
        }
    }

    private sealed class RecordingAuditWriter(RollingBackTransactionRunner runner) : IApplicationPermissionAuditWriter
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task WriteAsync(string action, string actorId, string? applicationId, string? result, CancellationToken cancellationToken = default)
        {
            this.Entries.Add(new AuditEntry(action, result ?? string.Empty, runner.InTransaction));
            return Task.CompletedTask;
        }
    }
}
