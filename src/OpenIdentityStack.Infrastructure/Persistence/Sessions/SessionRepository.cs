using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Sessions;

namespace OpenIdentityStack.Infrastructure.Persistence.Sessions;

/// <summary>
/// EF Core implementation of the session repository.
/// </summary>
public sealed class SessionRepository : ISessionRepository
{
    private static readonly CompiledPage<UserSession> defaultPage = new((db, skip, take) =>
        db.UserSessions.AsNoTracking().Include(s => s.ClientSessions)
            .OrderByDescending(s => s.CreatedAt)
            .Skip(skip).Take(take));

    private readonly OpenIdentityStackDbContext context;

    /// <summary>
    /// Initializes a new instance of the <see cref="SessionRepository"/> class.
    /// </summary>
    public SessionRepository(OpenIdentityStackDbContext context)
    {
        this.context = context;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, string>> GetApplicationNamesAsync(string[] clientIds, CancellationToken cancellationToken)
    {
        return await this.context.Applications.AsNoTracking()
            .Where(app => clientIds.Contains(app.ClientId))
            .Select(app => new { app.ClientId, app.DisplayName })
            .ToDictionaryAsync(app => app.ClientId, app => app.DisplayName, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<UserSession?> GetByIdAsync(SessionId id, CancellationToken cancellationToken = default)
    {
        return await this.context.UserSessions
            .Include(s => s.ClientSessions)
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
    }

    /// <inheritdoc/>
    async Task<SessionValidationSnapshot?> ISessionRepository.GetValidationSnapshotAsync(SessionId id, CancellationToken cancellationToken)
    {
        var row = await this.context.UserSessions
            .AsNoTracking()
            .Where(session => session.Id == id)
            .Select(session => new
            {
                session.UserId,
                session.Status,
                session.ExpiresAt,
                session.UserSecurityVersion,
            })
            .FirstOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : new SessionValidationSnapshot(row.UserId, row.Status, row.ExpiresAt, row.UserSecurityVersion);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<UserSession>> GetActiveByUserIdAsync(
        UserId userId,
        CancellationToken cancellationToken = default)
    {
        return await this.context.UserSessions
            .Include(s => s.ClientSessions)
            .Where(s => s.UserId == userId && s.Status == SessionStatus.Active)
            .OrderByDescending(s => s.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task AddAsync(UserSession session, CancellationToken cancellationToken = default)
    {
        await this.context.UserSessions.AddAsync(session, cancellationToken);
        string actor = session.UserId.Value.ToString();
        this.context.AuditLogEntries.Add(new Audit.AuditLogEntry
        {
            UserId = actor, Action = "Account.SignedIn", EntityType = "User", EntityId = actor, Timestamp = session.CreatedAt
        });
        await this.context.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task UpdateAsync(UserSession session, CancellationToken cancellationToken = default)
    {
        if (this.context.Entry(session).State == EntityState.Detached)
        {
            throw new InvalidOperationException("Load the session through this repository before updating it.");
        }
        // All mutation use cases load tracked sessions. Save only their changed properties so
        // an activity request cannot overwrite a revocation committed by another context.
        await this.context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<UserSession>> GetTerminalSessionsWithPendingLogoutNotificationsAsync(
        DateTimeOffset dueBefore,
        int maximumCount,
        CancellationToken cancellationToken = default)
    {
        return await this.context.UserSessions
            .Include(s => s.ClientSessions)
            .Where(s => s.Status != SessionStatus.Active && s.ClientSessions.Any(c =>
                !string.IsNullOrWhiteSpace(c.BackChannelLogoutUri) &&
                (c.LogoutStatus == LogoutStatus.Pending || c.LogoutStatus == LogoutStatus.Failed) &&
                c.NextLogoutAttemptAt != null && c.NextLogoutAttemptAt <= dueBefore))
            .OrderBy(s => s.CreatedAt)
            .Take(maximumCount)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<(IReadOnlyList<UserSession> Sessions, int TotalCount)> ListAsync(
        int page,
        int pageSize,
        UserId? userIdFilter = null,
        SessionStatus? statusFilter = null,
        string? search = null,
        CancellationToken cancellationToken = default)
    {
        IQueryable<UserSession> unfiltered = this.context.UserSessions
            .AsNoTracking()
            .Include(s => s.ClientSessions);
        IQueryable<UserSession> query = unfiltered;

        if (userIdFilter.HasValue)
        {
            query = query.Where(s => s.UserId == userIdFilter.Value);
        }

        if (statusFilter.HasValue)
        {
            query = query.Where(s => s.Status == statusFilter.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            string term = search.Trim().ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // Parameterless ToLower translates to SQL for both PostgreSQL and SQLite.
            query = query.Where(s => s.IpAddress.ToLower().Contains(term) || s.UserAgent.ToLower().Contains(term));
#pragma warning restore CA1304, CA1311, CA1862
        }

        List<UserSession> sessions = ReferenceEquals(query, unfiltered)
            ? await defaultPage.ReadAsync(this.context, (page - 1) * pageSize, pageSize, cancellationToken)
            : await query
                .OrderByDescending(s => s.CreatedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(cancellationToken);

        int totalCount = await query.CountForPageAsync(page, pageSize, sessions.Count, cancellationToken);
        return (sessions, totalCount);
    }
}
