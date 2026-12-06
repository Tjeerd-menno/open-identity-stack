using OpenIdentityStack.Application.Abstractions;

namespace OpenIdentityStack.Application.ApplicationPermissions;

/// <summary>
/// The only way application-permission use cases write audit entries.
/// <see cref="ApplicationPermissionTransactions.Audit"/> writes immediately and refuses to run inside a transaction;
/// inside <see cref="ApplicationPermissionTransactions.ExecuteAsync{T}"/> use the instance passed to the operation,
/// which keeps refusals (denials and failure codes) even when the mutation rolls back.
/// </summary>
public abstract class ApplicationPermissionAudit
{
    public const string Succeeded = "Succeeded";

    private protected ApplicationPermissionAudit()
    {
    }

    public abstract Task WriteAsync(string action, string actorId, string? applicationId, string result, CancellationToken cancellationToken = default);

    internal sealed class Immediate : ApplicationPermissionAudit
    {
        private readonly IApplicationPermissionAuditWriter writer;

        internal Immediate(IApplicationPermissionAuditWriter writer)
        {
            this.writer = writer;
        }

        public override Task WriteAsync(string action, string actorId, string? applicationId, string result, CancellationToken cancellationToken = default)
        {
            if (ApplicationPermissionTransactions.IsOperationRunning)
            {
                throw new InvalidOperationException(
                    $"Audit '{action}' was written through ApplicationPermissionTransactions.Audit inside a transaction, so a rollback would erase it. "
                    + "Write it through the ApplicationPermissionAudit passed to the ApplicationPermissionTransactions.ExecuteAsync operation instead.");
            }

            return this.writer.WriteAsync(action, actorId, applicationId, result, cancellationToken);
        }
    }

    internal sealed class Transactional : ApplicationPermissionAudit
    {
        private readonly List<Entry> entries = [];

        public override Task WriteAsync(string action, string actorId, string? applicationId, string result, CancellationToken cancellationToken = default)
        {
            this.entries.Add(new Entry(action, actorId, applicationId, result));
            return Task.CompletedTask;
        }

        internal async Task WriteCommittedAsync(IApplicationPermissionAuditWriter writer, CancellationToken cancellationToken)
        {
            foreach (Entry entry in this.entries)
            {
                await writer.WriteAsync(entry.Action, entry.ActorId, entry.ApplicationId, entry.Result, cancellationToken).ConfigureAwait(false);
            }
        }

        internal async Task WriteRolledBackAsync(IApplicationPermissionAuditWriter writer, CancellationToken cancellationToken)
        {
            foreach (Entry entry in this.entries.Where(static entry => !string.Equals(entry.Result, Succeeded, StringComparison.Ordinal)))
            {
                await writer.WriteAsync(entry.Action, entry.ActorId, entry.ApplicationId, entry.Result, cancellationToken).ConfigureAwait(false);
            }
        }

        private sealed record Entry(string Action, string ActorId, string? ApplicationId, string Result);
    }
}
