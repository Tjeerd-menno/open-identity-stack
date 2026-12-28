using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;

namespace OpenIdentityStack.Infrastructure.Persistence.Groups;

internal sealed class GroupRepository : IGroupRepository
{
    private static readonly CompiledPage<Group> defaultPage = new((db, skip, take) =>
        db.Groups.AsNoTracking()
            .OrderBy(g => g.Name)
            .Skip(skip).Take(take));

    private readonly OpenIdentityStackDbContext dbContext;

    public GroupRepository(OpenIdentityStackDbContext dbContext)
    {
        this.dbContext = dbContext;
    }

    public async Task<Group?> GetByIdAsync(GroupId id, CancellationToken cancellationToken = default)
    {
        // We include Mappings and Memberships? Use Cases might need them.
        // AddUserToGroup needs memberships to check overlap (though aggregate handles it, we should load it).
        // Group.AddMember -> checks _memberships.Any.
        // So we MUST include Memberships.
        
        return await this.dbContext.Groups
            .Include(g => g.Memberships)
            .Include(g => g.Mappings)
            .AsSplitQuery()
            .FirstOrDefaultAsync(g => g.Id == id, cancellationToken);
    }

    public async Task<bool> ExistsByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        return await this.dbContext.Groups.AnyAsync(g => g.Name == name, cancellationToken);
    }

    public async Task<IReadOnlyList<Group>> GetGroupsForUserAsync(UserId userId, CancellationToken cancellationToken = default)
    {
        var approvals = from directory in this.dbContext.DirectoryGroups
                        from contribution in directory.Contributions
                        where contribution.UserId == userId && contribution.GroupId == directory.LocalId
                            && directory.Members.Any(m => m.UserId == userId)
                        select new { contribution.GroupId, directory.ApprovedAccess };
        var assignments = await this.dbContext.Groups.AsNoTracking()
            .Where(g => g.Memberships.Any(m => m.UserId == userId) || approvals.Any(a => a.GroupId == g.Id))
            .Select(g => new
            {
                Group = g,
                Manual = g.Memberships.Any(m => m.UserId == userId),
                Approvals = approvals.Where(a => a.GroupId == g.Id).Select(a => a.ApprovedAccess).ToList()
            }).ToListAsync(cancellationToken);
        List<Group> groups = [];
        foreach (var assignment in assignments)
        {
            if (assignment.Manual || (await DirectoryAccess.ResolveAsync(this.dbContext, assignment.Group, cancellationToken)).Fingerprint is { } approved
                && assignment.Approvals.Contains(approved, StringComparer.Ordinal))
            {
                groups.Add(assignment.Group);
            }
        }
        return groups;
    }

    public async Task<(IReadOnlyList<Group> Items, int TotalCount)> ListAsync(int page, int pageSize, string? search, CancellationToken cancellationToken = default)
    {
        IQueryable<Group> unfiltered = this.dbContext.Groups.AsNoTracking();
        IQueryable<Group> query = unfiltered;

        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(g => g.Name.Contains(search));
        }

        List<Group> items = ReferenceEquals(query, unfiltered)
            ? await defaultPage.ReadAsync(this.dbContext, (page - 1) * pageSize, pageSize, cancellationToken)
            : await query
                .OrderBy(g => g.Name)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(cancellationToken);

        int totalCount = await query.CountForPageAsync(page, pageSize, items.Count, cancellationToken);
        return (items, totalCount);
    }

    public async Task AddAsync(Group group, CancellationToken cancellationToken = default)
    {
        await this.dbContext.Groups.AddAsync(group, cancellationToken);
    }

    public void Remove(Group group)
    {
        this.dbContext.Groups.Remove(group);
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await this.dbContext.SaveChangesAsync(cancellationToken);
    }
}
