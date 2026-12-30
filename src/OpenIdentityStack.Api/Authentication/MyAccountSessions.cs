using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Sessions;
using OpenIdentityStack.Domain.Users;

namespace OpenIdentityStack.Api.Authentication;

public sealed record SessionSummary(Guid Id, bool Current, string Device, DateTimeOffset Created, DateTimeOffset LastSeen,
    DateTimeOffset Expiry, string[] Clients);
public sealed record ActivityItem(string Action, DateTimeOffset Timestamp)
{
    public string Label => this.Action switch
    {
        "Account.SignedIn" => "Signed in",
        "Account.PasswordChanged" => "Password changed",
        "Password.Removed" => "Password removed",
        "Account.EmailChanged" => "Email address verified",
        "Account.EmailRequested" => "Email verification requested",
        "User.PasswordReset" => "Password reset by administrator",
        "Account.PasswordChangeRequired" => "Password change required",
        "Account.RecoveryRequested" => "Password recovery requested",
        "Passkey.Registered" => "Passkey added",
        "Passkey.Removed" => "Passkey removed",
        "Passkey.Verified" => "Passkey verified",
        "Account.IdentityLinked" => "Sign-in provider connected",
        "Account.IdentityRemoved" => "Sign-in provider disconnected",
        "Totp.Activated" => "Authenticator enabled",
        "Totp.Removed" => "Authenticator removed",
        "Recovery.Assisted" => "Assisted recovery initiated",
        "Recovery.Redeemed" => "Recovery code used",
        "Recovery.Generated" => "Recovery codes issued",
        "Account.ConsentWithdrawn" => "Application consent withdrawn",
        "Session.RevokedAll" => "Multiple sessions ended",
        "Session.Revoked" => "Session ended",
        "Session.LoggedOut" => "Signed out",
        "Account.Activated" => "Account activated",
        _ => "Security update"
    };
}
public sealed record SecurityPage(SessionSummary[] Active, ActivityItem[] Activity, int Page, bool HasNext,
    int PendingLogout, int CompletedLogout);

public sealed partial class MyAccountController
{
    private static readonly string[] personalActions =
    [
        "Account.SignedIn", "Password.Removed", "Account.PasswordChanged", "Account.EmailChanged", "Account.EmailRequested", "User.PasswordReset",
        "Account.PasswordChangeRequired", "Account.RecoveryRequested", "Passkey.Registered", "Passkey.Removed", "Passkey.Verified",
        "Account.IdentityLinked", "Account.IdentityRemoved", "Totp.Activated", "Totp.Removed", "Recovery.Assisted",
        "Recovery.Redeemed", "Recovery.Generated", "Account.ConsentWithdrawn", "Session.RevokedAll", "Account.Activated"
    ];

    [HttpGet("Sessions")]
    public async Task<IActionResult> Sessions(CancellationToken ct, int page = 1)
    {
        const int size = 10;
        User? user = await this.CurrentAsync(ct);
        if (user is null) { return this.Challenge("Cookies"); }
        if (page is < 1 or > 10000) { return this.BadRequest(); }
        string subject = user.Id.Value.ToString();
        List<ActivityItem> activity = await this.db.AuditLogEntries.AsNoTracking().Where(e =>
            (e.EntityType == "User" && e.EntityId == subject && personalActions.Contains(e.Action)) ||
            (e.EntityType == "Session" && e.UserId == subject && (e.Action == "Session.Revoked" || e.Action == "Session.LoggedOut")))
            .OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.Id)
            .Skip((page - 1) * size).Take(size + 1).Select(e => new ActivityItem(e.Action, e.Timestamp)).ToListAsync(ct);
        DateTimeOffset now = this.clock.UtcNow;
        IQueryable<UserSession> mine = this.db.UserSessions.AsNoTracking().Where(s => s.UserId == user.Id);
        List<UserSession> sessions = await mine.Where(s => s.Status == SessionStatus.Active && s.ExpiresAt >= now &&
            s.UserSecurityVersion == user.SecurityVersion).Include(s => s.ClientSessions).OrderByDescending(s => s.LastActivityAt).ToListAsync(ct);
        IQueryable<ClientSession> ended = mine.Where(s => s.Status == SessionStatus.Revoked || s.Status == SessionStatus.LoggedOut)
            .SelectMany(s => s.ClientSessions).Where(c => c.BackChannelLogoutUri != null && c.BackChannelLogoutUri != "");
        int pending = await ended.CountAsync(c => c.LogoutStatus == LogoutStatus.Pending || c.LogoutStatus == LogoutStatus.Failed, ct);
        int completed = await ended.CountAsync(c => c.LogoutStatus == LogoutStatus.Completed, ct);
        SessionSummary[] active = sessions.Select(s => new SessionSummary(s.Id.Value, s.Id == this.CurrentSession,
            Browser(s.UserAgent), s.CreatedAt, s.LastActivityAt, s.ExpiresAt, s.ClientSessions.Select(c => c.ClientId).ToArray())).ToArray();
        this.ViewData["ZoneInfo"] = user.ZoneInfo;
        return this.View(new SecurityPage(active, activity.Take(size).ToArray(), page, activity.Count > size, pending, completed));
    }

    private static string Browser(string agent)
    {
        if (agent.Contains("Edg/", StringComparison.Ordinal)) { return "Edge"; }
        if (agent.Contains("Firefox/", StringComparison.Ordinal)) { return "Firefox"; }
        if (agent.Contains("Chrome/", StringComparison.Ordinal)) { return "Chrome"; }
        if (agent.Contains("Safari/", StringComparison.Ordinal)) { return "Safari"; }
        return "Other device";
    }

    [HttpPost("Sessions"), EnableRateLimiting("InteractiveLogin")]
    public async Task<IActionResult> Revoke([FromForm] string? operation, [FromForm] Guid? id, [FromForm] bool confirm,
        [FromServices] ICredentialTerminationService termination, CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        if (user is null || !confirm || operation is not ("one" or "others" or "all") || !this.ModelState.IsValid)
        {
            return await this.DeniedAsync(user, "Account.Revocation");
        }
        string actor = user.Id.Value.ToString();
        bool success;
        try
        {
            if (operation == "one")
            {
                var sid = new SessionId(id.GetValueOrDefault());
                success = await this.db.UserSessions.AnyAsync(s => s.Id == sid && s.UserId == user.Id, ct) &&
                    (await termination.TerminateSessionAsync(sid, actor, "Personal sign-out", cancellationToken: ct)).IsSuccess;
            }
            else
            {
                success = (await termination.TerminateAllSessionsAsync(user.Id, actor, "Personal sign-out",
                    operation == "others" ? this.CurrentSession : null, ct)).IsSuccess;
            }
        }
        catch (DbUpdateException) { success = false; }
        if (!success) { return await this.DeniedAsync(user, "Account.Revocation", "Could not end the session. Refresh and retry."); }
        if (operation == "all" || (operation == "one" && id == this.CurrentSession.Value))
        {
            await this.HttpContext.SignOutAsync("Cookies");
            return this.View("Notice", "Signed out. Application logout notifications may still be pending.");
        }
        return this.RedirectToAction(nameof(Sessions));
    }
}
