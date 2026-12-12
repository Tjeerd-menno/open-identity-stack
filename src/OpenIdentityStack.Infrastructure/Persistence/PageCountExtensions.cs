using Microsoft.EntityFrameworkCore;

namespace OpenIdentityStack.Infrastructure.Persistence;

internal static class PageCountExtensions
{
    // A short first page contains every match. An empty later page tells us nothing about the total.
    internal static Task<int> CountForPageAsync<T>(
        this IQueryable<T> query, int page, int pageSize, int returned, CancellationToken cancellationToken) =>
        page == 1 && returned < pageSize
            ? Task.FromResult(returned)
            : query.CountAsync(cancellationToken);
}
