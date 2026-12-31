using OpenIdentityStack.Application.Audit.Queries;

namespace OpenIdentityStack.Application.Abstractions;

public interface IAuditEntryReader
{
    Task<IReadOnlyList<string>> ListActionsAsync(CancellationToken cancellationToken);

    Task<ListAuditEntriesResult> ListAsync(
        ListAuditEntriesQuery query,
        CancellationToken cancellationToken = default);
}
