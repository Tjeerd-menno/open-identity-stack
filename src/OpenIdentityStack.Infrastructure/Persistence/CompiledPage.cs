using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace OpenIdentityStack.Infrastructure.Persistence;

// Reuse the query plan, never the results. EF compiled queries are specific to one model.
internal sealed class CompiledPage<T>(
    Expression<Func<OpenIdentityStackDbContext, int, int, IQueryable<T>>> page)
{
    private readonly ConditionalWeakTable<IModel, Func<OpenIdentityStackDbContext, int, int, IAsyncEnumerable<T>>> queries = new();

    internal async Task<List<T>> ReadAsync(OpenIdentityStackDbContext db, int skip, int take, CancellationToken cancellationToken)
    {
        Func<OpenIdentityStackDbContext, int, int, IAsyncEnumerable<T>> query =
            this.queries.GetValue(db.Model, _ => EF.CompileAsyncQuery(page));
        return await query(db, skip, take).ToListAsync(cancellationToken);
    }
}
