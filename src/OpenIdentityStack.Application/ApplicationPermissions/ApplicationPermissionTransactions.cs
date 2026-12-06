using OpenIdentityStack.Application.Abstractions;

namespace OpenIdentityStack.Application.ApplicationPermissions;

/// <summary>
/// Runs application-permission mutations in a transaction and owns their audit trail.
/// Audits written during the operation commit with it on success; on failure the transaction
/// rolls back and only the refusals are written afterwards, so denied attempts are never lost.
/// </summary>
public sealed class ApplicationPermissionTransactions
{
    private static readonly AsyncLocal<bool> operationRunning = new();

    private readonly IApplicationPermissionTransactionRunner runner;
    private readonly IApplicationPermissionAuditWriter auditWriter;

    internal ApplicationPermissionTransactions(IApplicationPermissionTransactionRunner runner, IApplicationPermissionAuditWriter auditWriter)
    {
        this.runner = runner;
        this.auditWriter = auditWriter;
        this.Audit = new ApplicationPermissionAudit.Immediate(auditWriter);
    }

    public ApplicationPermissionAudit Audit { get; }

    internal static bool IsOperationRunning => operationRunning.Value;

    public async Task<Result<T>> ExecuteAsync<T>(
        Func<ApplicationPermissionAudit, CancellationToken, Task<Result<T>>> operation,
        CancellationToken cancellationToken = default)
    {
        var audit = new ApplicationPermissionAudit.Transactional();
        Result<T> result = await this.runner.ExecuteAsync(
            async token =>
            {
                Result<T> operationResult = await RunOperationAsync(operation, audit, token).ConfigureAwait(false);
                if (operationResult.IsSuccess)
                {
                    await audit.WriteCommittedAsync(this.auditWriter, token).ConfigureAwait(false);
                }

                return operationResult;
            },
            cancellationToken).ConfigureAwait(false);

        if (result.IsFailure)
        {
            await audit.WriteRolledBackAsync(this.auditWriter, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private static async Task<Result<T>> RunOperationAsync<T>(
        Func<ApplicationPermissionAudit, CancellationToken, Task<Result<T>>> operation,
        ApplicationPermissionAudit audit,
        CancellationToken cancellationToken)
    {
        operationRunning.Value = true;
        try
        {
            return await operation(audit, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            operationRunning.Value = false;
        }
    }
}
