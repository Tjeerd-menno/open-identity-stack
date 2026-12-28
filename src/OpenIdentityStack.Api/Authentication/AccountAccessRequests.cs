using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Roles.Queries;
using OpenIdentityStack.Application.Users.Queries;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Authentication;

public sealed record AccessRequestPage(UserId UserId, string Email, Role[] Available, AccessHistory[] History);
public sealed record AccessHistory(string Role, RoleAccessRequest Request);

public partial class AccountController
{
    [HttpGet("~/Account/AccessRequests")]
    [Authorize(AuthenticationSchemes = "Cookies")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> AccessRequests([FromServices] OpenIdentityStackDbContext db,
        [FromServices] IGetUserEffectiveRolesQueryHandler roles, CancellationToken ct)
    {
        AccessRequestPage? page = await this.LoadRequestsAsync(db, roles, ct);
        return page is null ? this.Forbid("Cookies") : this.View(page);
    }

    [HttpPost("~/Account/AccessRequests")]
    [Authorize(AuthenticationSchemes = "Cookies")]
    [ValidateAntiForgeryToken, EnableRateLimiting("InteractiveLogin")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> RequestAccess([FromServices] OpenIdentityStackDbContext db,
        [FromServices] IGetUserEffectiveRolesQueryHandler roles,
        [FromForm] Guid roleId, [FromForm] int durationMinutes, [FromForm] string? justification, CancellationToken ct)
    {
        AccessRequestPage? page = await this.LoadRequestsAsync(db, roles, ct);
        if (page is null) { return this.Forbid("Cookies"); }
        bool available = page.Available.Any(role => role.Id.Value == roleId);
        if (roleId != Guid.Empty && !available)
        {
            await this.audit.LogAsync(page.UserId.Value.ToString(), "AccessRequest.SubmissionBlocked", "Role",
                roleId.ToString(), "Role is not eligible for self-service access.", CancellationToken.None);
        }

        if (!this.ModelState.IsValid || !available ||
            durationMinutes is < 5 or > 1440 || string.IsNullOrWhiteSpace(justification) ||
            justification.Length > 250 || justification.Any(char.IsControl))
        {
            this.ModelState.AddModelError(string.Empty, "Choose an available role, 5 to 1440 minutes and a single-line justification of up to 250 characters.");
            this.Response.StatusCode = 400;
            return this.View(nameof(AccessRequests), page);
        }

        var request = new RoleAccessRequest
        {
            UserId = page.UserId,
            RoleId = new RoleId(roleId), DurationMinutes = durationMinutes, Justification = justification.Trim()
        };
        db.RoleAccessRequests.Add(request);
        try
        {
            await this.audit.LogAsync(request.UserId.Value.ToString(), "AccessRequest.Submitted", "AccessRequest",
                request.Id.ToString(), $"Role: {roleId}, Minutes: {durationMinutes}", ct);
        }
        catch (DbUpdateException) when (!ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            if (!await db.RoleAccessRequests.AnyAsync(item => item.UserId == request.UserId &&
                item.RoleId == request.RoleId && item.Approved == null, ct)) { throw; }
        }

        return this.RedirectToAction(nameof(AccessRequests));
    }

    private async Task<AccessRequestPage?> LoadRequestsAsync(OpenIdentityStackDbContext db,
        IGetUserEffectiveRolesQueryHandler roles, CancellationToken ct)
    {
        if (!Guid.TryParse(this.User.FindFirstValue(ClaimTypes.NameIdentifier), out Guid subject)) { return null; }
        var id = new UserId(subject);
        string? email = await db.Users.Where(user => user.Id == id && user.Status == UserStatus.Active)
            .Select(user => user.Email).SingleOrDefaultAsync(ct);
        if (email is null) { return null; }
        Result<IReadOnlyList<RoleDto>> effective = await roles.HandleAsync(id, ct);
        if (effective.IsFailure) { return null; }

        List<AccessHistory> history = await (from request in db.RoleAccessRequests.AsNoTracking()
                                             join role in db.Roles on request.RoleId equals role.Id
                                             where request.UserId == id
                                             select new AccessHistory(role.DisplayName, request)).ToListAsync(ct);
        var excluded = effective.Value.Where(role => role.AssignedUntil is null).Select(role => role.Id).ToHashSet();
        excluded.UnionWith(history.Where(entry => entry.Request.Approved is null).Select(entry => entry.Request.RoleId.Value));
        List<Role> custom = await db.Roles.AsNoTracking().Where(role => role.IsActive && !role.IsSystemRole)
            .OrderBy(role => role.DisplayName).ToListAsync(ct);
        return new AccessRequestPage(id, email, custom.Where(role => !excluded.Contains(role.Id.Value) &&
            !UnrestrictedGrantPolicy.IncludesAllPermissions(role.Permissions)).ToArray(),
            history.OrderByDescending(item => item.Request.RequestedAt).ToArray());
    }
}
