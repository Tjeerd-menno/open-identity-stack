using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Api.Common;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Infrastructure.Identity;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Admin;

public sealed record HealthPreferences(Guid Revision, string[] Categories, string[] Severities, string[] Recipients, bool Recovery);
public sealed record HealthHistory(HealthObservation[] Observations, HealthFinding[] Findings, HealthDelivery[] Deliveries);
public sealed record HealthAcknowledgement(string Threshold);

internal static class HealthAlertsApi
{
    private const string path = "/api/admin/identity-health/alerts";

    internal static async Task AuditAsync(HttpContext context, RequestDelegate next)
    {
        if (!context.Request.Path.StartsWithSegments(path)) { await next(context); return; }
        context.Response.Headers.CacheControl = "no-store";
        await next(context);
        if (context.Response.StatusCode is not (401 or 403 or 409)) { return; }
        await context.RequestServices.GetRequiredService<IAdministrativeApprovalAudit>().LogAsync(
            AdministrativeActorContext.ResolveAuditActorId(context.User), "HealthAlert.Denied", "HealthAlert",
            context.Request.RouteValues["id"]?.ToString() ?? "global",
            $"{context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName} {context.Response.StatusCode}", CancellationToken.None);
    }

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/admin/identity-health/alerts").WithTags("Identity health").RequireAuthorization(Permissions.System.ViewMetrics);
        group.MapGet("", HistoryAsync).WithName("GetHealthAlerts");
        RouteGroupBuilder manage = group.MapGroup("").RequireAuthorization(Permissions.System.ManageSettings);
        manage.AddEndpointFilter(async (context, next) =>
        {
            if (context.HttpContext.RequestServices.GetRequiredService<IAdministrativeActorContext>().Current is not { IsHuman: true })
            { return Results.StatusCode(403); }
            try { return await next(context); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
            catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" }) { return Results.Conflict(); }
        });
        manage.MapPost("/{id:guid}/acknowledge", AcknowledgeAsync).WithName("AcknowledgeHealthAlert").Produces(204).Produces(403).Produces(409);
        manage.MapGet("/notifications", async (OpenIdentityStackDbContext db, CancellationToken ct) =>
            View(await db.HealthSubscriptions.AsNoTracking().SingleOrDefaultAsync(ct) ?? new())).WithName("GetHealthNotifications");
        manage.MapPut("/notifications", SaveAsync).WithName("SaveHealthNotifications").Produces<HealthPreferences>().Produces(400).Produces(409)
            .Produces<AdministrativeApprovalProblemDetails>(403, "application/problem+json");
    }

    private static HealthPreferences View(HealthSubscription settings) =>
        new(settings.Revision, settings.Categories, settings.Severities, settings.Recipients, settings.Recovery);

    private static async Task<string[]> VisibleAsync(HttpContext context, AdministrativeRequestAuthorization authorization)
    {
        var index = PermissionGrantIndex.Create(await authorization.EvaluateAsync(context.User));
        return HealthFindings.Visibility.Where(pair => pair.Value.All(index.Covers)).Select(pair => pair.Key).ToArray();
    }

    private static async Task<HealthHistory> HistoryAsync(HttpContext context, AdministrativeRequestAuthorization authorization,
        OpenIdentityStackDbContext db, HealthFindings findings, CancellationToken ct)
    {
        string[] visible = await VisibleAsync(context, authorization);
        HealthObservation[] samples = await db.HealthObservations.AsNoTracking().Where(s => visible.Contains(s.Category))
            .OrderBy(s => s.Category).ToArrayAsync(ct);
        HealthFinding[] rows = await db.HealthFindings.AsNoTracking().Where(f => visible.Contains(f.Category))
            .OrderBy(f => f.ResolvedAt != null).ThenByDescending(f => f.LastSeen).ThenBy(f => f.Id).ToArrayAsync(ct);
        if (!(await authorization.EvaluateAsync(context.User)).Any(p => Permissions.Matches(p, Permissions.AuditLogs.Read)))
        {
            foreach (HealthFinding row in rows) { row.AcknowledgedBy = null; }
        }
        HealthDelivery[] deliveries = visible.Contains("mail") ? await findings.DeliveriesAsync(rows.Select(f => f.Id).ToArray(), ct) : [];
        return new(samples, rows, deliveries);
    }

    private static async Task<IResult> AcknowledgeAsync(Guid id, HealthAcknowledgement input, HttpContext context, AdministrativeRequestAuthorization authorization,
        OpenIdentityStackDbContext db, IAdministrativeActorContext actor, IAdministrativeApproval approval, IDateTimeProvider clock, IAuditLog audit, CancellationToken ct)
    {
        await approval.CaptureAuthorityAsync(ct);
        string[] visible = await VisibleAsync(context, authorization);
        HealthFinding? row = await db.HealthFindings.SingleOrDefaultAsync(f => f.Id == id && visible.Contains(f.Category), ct);
        if (row is null) { return Results.StatusCode(403); }
        if (row.ResolvedAt.HasValue || row.Unknown || input.Threshold != row.Threshold || row.AcknowledgedThreshold == row.Threshold)
        { return Results.Conflict(); }
        row.AcknowledgedAt = clock.UtcNow;
        row.AcknowledgedBy = actor.AuditActorId;
        row.AcknowledgedThreshold = row.Threshold;
        row.Revision++;
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(actor.AuditActorId, "HealthAlert.Acknowledged", "HealthFinding", id.ToString(), row.Threshold, CancellationToken.None);
        return Results.NoContent();
    }

    private static async Task<IResult> SaveAsync(HealthPreferences input, OpenIdentityStackDbContext db, IAccessMailSettings mail,
        [FromHeader(Name = AdministrativeActorContext.ApprovalHeader)] string? administrativeApproval,
        IAdministrativeApproval approval, IAdministrativeActorContext actor, IAuditLog audit, CancellationToken ct)
    {
        await approval.CaptureAuthorityAsync(ct);
        Result allowed = await approval.RequireAsync("HealthNotifications.Save", "global", cancellationToken: ct);
        if (allowed.IsFailure) { return ErrorResultMapper.ToErrorResult(allowed.Error); }
        MailConfiguration options = await mail.ReadAsync(ct);
        if (input.Categories is null || input.Severities is null || input.Recipients is null ||
            input.Categories.Any(c => c is null or "mail" || !HealthFindings.Visibility.ContainsKey(c)) ||
            input.Severities.Any(s => s is not ("warning" or "critical")) ||
            input.Recipients.Any(r => string.IsNullOrWhiteSpace(r) || !options.Administrators.Contains(r, StringComparer.OrdinalIgnoreCase)))
        { return Results.BadRequest(); }
        HealthSubscription? row = await db.HealthSubscriptions.SingleOrDefaultAsync(ct);
        if ((row?.Revision ?? Guid.Empty) != input.Revision) { return Results.Conflict(); }
        if (row is null) { row = new(); db.HealthSubscriptions.Add(row); }
        row.Revision = Guid.NewGuid();
        row.Categories = input.Categories.Distinct().ToArray();
        row.Severities = input.Severities.Distinct().ToArray();
        row.Recipients = input.Recipients.Select(r => r.ToLowerInvariant()).Distinct().ToArray();
        row.Recovery = input.Recovery;
        await db.SaveChangesAsync(ct);
        await approval.RecordOutcomeAsync(true, CancellationToken.None);
        await audit.LogAsync(actor.AuditActorId, "HealthNotifications.Saved", "HealthSubscription", "global",
            $"Recipients {row.Recipients.Length}, categories {string.Join(',', row.Categories)}", CancellationToken.None);
        return TypedResults.Ok(View(row));
    }
}
