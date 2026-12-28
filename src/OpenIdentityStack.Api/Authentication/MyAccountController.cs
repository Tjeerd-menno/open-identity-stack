using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Sessions;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Authentication;

public sealed record AccountProfile(Guid Revision, string Email, bool Verified, string DisplayName,
    string? Locale, string? ZoneInfo, bool Local, bool HasPassword, string Source);

[Authorize(AuthenticationSchemes = "Cookies")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[AutoValidateAntiforgeryToken]
[Route("Account")]
public sealed partial class MyAccountController : Controller
{
    private readonly OpenIdentityStackDbContext db;
    private readonly IDateTimeProvider clock;
    private readonly IAuditLog audit;

    public MyAccountController(OpenIdentityStackDbContext db, IDateTimeProvider clock, IAuditLog audit)
    {
        this.db = db;
        this.clock = clock;
        this.audit = audit;
    }

    private SessionId CurrentSession => new(Guid.Parse(this.User.FindFirstValue("sid")!));

    private async Task<User?> CurrentAsync(CancellationToken ct)
    {
        if (!Guid.TryParse(this.User.FindFirstValue(ClaimTypes.NameIdentifier), out Guid subject) ||
            !Guid.TryParse(this.User.FindFirstValue("sid"), out Guid session)) { return null; }
        var id = new UserId(subject);
        var sid = new SessionId(session);
        DateTimeOffset now = this.clock.UtcNow;
        return await this.db.Users.SingleOrDefaultAsync(user => user.Id == id && user.Status == UserStatus.Active &&
            !user.RequiresPasswordChange && this.db.UserSessions.Any(s => s.UserId == id && s.Id == sid &&
                s.Status == SessionStatus.Active && s.UserSecurityVersion == user.SecurityVersion && s.ExpiresAt >= now), ct);
    }

    private bool Fresh(User user) =>
        this.User.FindFirstValue(AdministrativeActorContext.HumanSubjectClaim) == user.Id.Value.ToString() &&
        long.TryParse(this.User.FindFirstValue(AdministrativeActorContext.HumanAuthenticationClaim),
            NumberStyles.None, CultureInfo.InvariantCulture, out long timestamp) &&
        this.clock.UtcNow.ToUnixTimeSeconds() - timestamp is >= 0 and <= 300;

    private async Task<IActionResult> DeniedAsync(User? user, string action, string message = "This change is unavailable. Sign in again and retry.")
    {
        // Drop unsuccessful mutations before saving the independent denial.
        this.db.ChangeTracker.Clear();
        string actor = user?.Id.Value.ToString() ?? "anonymous";
        await this.audit.LogAsync(actor, action + "Denied", "User", actor, null, CancellationToken.None);
        this.Response.StatusCode = StatusCodes.Status400BadRequest;
        return this.View("Notice", message);
    }

    private static AccountProfile ProfileOf(User user)
    {
        bool local = user.OwnsProfile();
        string source = local ? "Local account" : "Managed by " + string.Join(", ", user.UpstreamIdentities
            .Where(i => i.AssociationEvidence != IdentityAssociationEvidence.UserConfirmed).Select(i => i.ProviderName));
        return new(user.ProfileRevision, user.Email, user.EmailVerified, user.DisplayName, user.Locale, user.ZoneInfo,
            local, user.HasPassword(), source);
    }

    [HttpGet("")]
    public async Task<IActionResult> Home(CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        return user is null ? this.Challenge("Cookies") : this.View(ProfileOf(user));
    }

    [HttpPost("Profile"), EnableRateLimiting("InteractiveLogin")]
    public async Task<IActionResult> SaveProfile([FromForm] Guid? revision, [FromForm] string? displayName,
        [FromForm] string? locale, [FromForm] string? zoneInfo, CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        if (user is null || !user.OwnsProfile()) { return await this.DeniedAsync(user, "Account.Profile"); }
        if (revision != user.ProfileRevision) { return await this.StaleProfileAsync(user); }
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 256 || displayName.Any(char.IsControl))
        {
            this.ModelState.AddModelError(nameof(displayName), "Enter a display name of 1 to 256 characters.");
        }
        if (locale is not null && (locale.Length > 35 || !CultureInfo.GetCultures(CultureTypes.AllCultures)
            .Any(c => string.Equals(c.Name, locale, StringComparison.OrdinalIgnoreCase))))
        {
            this.ModelState.AddModelError(nameof(locale), "Use a language tag such as nl-NL.");
        }
        if (zoneInfo is not null && (zoneInfo.Length > 128 || !TimeZoneInfo.TryFindSystemTimeZoneById(zoneInfo, out _)))
        {
            this.ModelState.AddModelError(nameof(zoneInfo), "Enter a time zone such as Europe/Amsterdam.");
        }
        if (!this.ModelState.IsValid)
        {
            this.Response.StatusCode = StatusCodes.Status400BadRequest;
            return this.View("Home", ProfileOf(user) with { DisplayName = displayName ?? "", Locale = locale, ZoneInfo = zoneInfo });
        }
        if (user.UpdateDisplayName(displayName!, this.clock).IsFailure ||
            user.UpdateProfile(user.GetProfileData() with { Locale = locale, ZoneInfo = zoneInfo }, this.clock).IsFailure)
        {
            return await this.DeniedAsync(user, "Account.Profile");
        }
        try
        {
            string actor = user.Id.Value.ToString();
            await this.audit.LogAsync(actor, "Account.ProfileChanged", "User", actor, null, ct);
        }
        catch (DbUpdateConcurrencyException) { return await this.StaleProfileAsync(user); }
        this.TempData["Status"] = "Profile saved.";
        return this.RedirectToAction(nameof(Home));
    }

    private Task<IActionResult> StaleProfileAsync(User user) => this.DeniedAsync(user, "Account.Profile",
        "Your profile changed. Reload My Account before saving again.");
}
