using Microsoft.AspNetCore.Mvc;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Api.Common;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Infrastructure.Identity;
using SharedKernel;

namespace OpenIdentityStack.Api.Settings;

internal static class EmailSettingsApi
{
    internal sealed class SaveEmailSettings
    {
        public required MailConfiguration Settings { get; init; }
        public string? Password { get; init; }
    }

    internal sealed record TestEmail(Guid Revision, string Recipient, MailDraft? Template = null);
    internal sealed record RetryDelivery(int Failures);
    internal sealed record RestoreTemplate(Guid CurrentRevision);

    public static void MapEmailSettingsApi(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/admin/email-settings")
            .WithTags("Email notifications").RequireAuthorization(Permissions.System.ManageSettings);
        group.MapGet("", async (IAccessMailSettings mail, HttpResponse response, CancellationToken ct) =>
        {
            response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(await mail.ReadAsync(ct));
        }).WithName("GetEmailSettings");
        group.MapGet("/templates", async (IAccessMailSettings mail, HttpResponse response, CancellationToken ct) =>
        {
            response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(await mail.TemplatesAsync(ct));
        }).WithName("ListEmailTemplates");
        group.MapGet("/templates/{kind}/versions", VersionsAsync).WithName("MailTemplateVersions")
            .Produces<MailVersionInfo[]>().Produces(404);
        group.MapGet("/templates/{kind}/versions/{number:int}", VersionAsync).WithName("MailTemplateVersion")
            .Produces<MailDraft>().Produces(404);
        group.MapPost("/templates/{kind}/versions/{number:int}/restore", RestoreAsync).WithName("RestoreMailTemplate")
            .Produces<MailTemplateView>().Produces(400).Produces(404).Produces(409)
            .Produces<AdministrativeApprovalProblemDetails>(403, "application/problem+json");
        group.MapPost("/templates/preview", PreviewAsync).WithName("PreviewEmailTemplate").Produces<MailContent>().Produces(400);
        group.MapPut("/templates", PublishAsync).WithName("SaveEmailTemplate").Produces<MailTemplateView>()
            .Produces(400).Produces(409).Produces<AdministrativeApprovalProblemDetails>(403, "application/problem+json");
        group.MapPut("", SaveAsync).WithName("SaveEmailSettings").Produces<MailConfiguration>()
            .Produces(400).Produces(409).Produces<AdministrativeApprovalProblemDetails>(403, "application/problem+json");
        group.MapGet("/deliveries", HistoryAsync).WithName("EmailDeliveryHistory").Produces<MailDeliveryPage>().Produces(400);
        group.MapPost("/deliveries/{id:guid}/retry", RetryAsync).WithName("RetryEmailDelivery")
            .Produces(204).Produces(404).Produces(409).Produces<AdministrativeApprovalProblemDetails>(403, "application/problem+json");
        group.MapPost("/test", TestAsync).WithName("TestEmailSettings").Produces(204)
            .Produces(400).Produces(409).Produces<AdministrativeApprovalProblemDetails>(403, "application/problem+json");
    }

    private static async Task<IResult> PreviewAsync([FromBody] MailDraft draft, [FromServices] IAccessMailSettings mail,
        HttpResponse response, CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        Result<MailContent> preview = await mail.PreviewAsync(draft, ct);
        return preview.IsSuccess ? TypedResults.Ok(preview.Value) : ErrorResultMapper.ToErrorResult(preview.Error);
    }

    private static async Task<IResult> PublishAsync([FromBody] MailDraft draft, [FromServices] IAccessMailSettings mail,
        [FromHeader(Name = AdministrativeActorContext.ApprovalHeader)] string? administrativeApproval,
        [FromServices] IAdministrativeApproval approval, [FromServices] IAdministrativeActorContext actor,
        [FromServices] IAuditLog audit, CancellationToken ct)
    {
        if (draft.Kind is not ("approved" or "denied" or "submitted")) { return TypedResults.BadRequest(); }
        Result allowed = await AuthorizeAsync("EmailTemplate.Save", approval, actor, audit, ct, draft.Kind);
        if (allowed.IsFailure) { return ErrorResultMapper.ToErrorResult(allowed.Error); }
        Result<MailTemplateView> result = await mail.SaveTemplateAsync(draft, actor.AuditActorId, ct);
        await approval.RecordOutcomeAsync(result.IsSuccess, CancellationToken.None);
        if (result.IsFailure) { return ErrorResultMapper.ToErrorResult(result.Error); }
        await audit.LogAsync(actor.AuditActorId, "EmailTemplate.Saved", "EmailTemplate", draft.Kind,
            $"Revision: {result.Value.Draft.Revision}", CancellationToken.None);
        return TypedResults.Ok(result.Value);
    }

    private static async Task<IResult> SaveAsync([FromBody] SaveEmailSettings input, [FromServices] IAccessMailSettings mail,
        [FromHeader(Name = AdministrativeActorContext.ApprovalHeader)] string? administrativeApproval,
        [FromServices] IAdministrativeApproval approval, [FromServices] IAdministrativeActorContext actor,
        [FromServices] IAuditLog audit, CancellationToken ct)
    {
        if (input.Settings is null) { return TypedResults.BadRequest(); }
        Result allowed = await AuthorizeAsync("EmailSettings.Save", approval, actor, audit, ct);
        if (allowed.IsFailure) { return ErrorResultMapper.ToErrorResult(allowed.Error); }
        Result<MailConfiguration> result = await mail.SaveAsync(input.Settings, input.Password, ct);
        await approval.RecordOutcomeAsync(result.IsSuccess, CancellationToken.None);
        if (result.IsFailure) { return ErrorResultMapper.ToErrorResult(result.Error); }
        await audit.LogAsync(actor.AuditActorId, "EmailSettings.Saved", "EmailSettings", "global",
            $"Enabled: {result.Value.Enabled}, recipients: {result.Value.Administrators.Length}", CancellationToken.None);
        return TypedResults.Ok(result.Value);
    }

    private static async Task<IResult> TestAsync([FromBody] TestEmail input, [FromServices] IAccessMailSettings mail,
        [FromHeader(Name = AdministrativeActorContext.ApprovalHeader)] string? administrativeApproval,
        [FromServices] IAdministrativeApproval approval, [FromServices] IAdministrativeActorContext actor,
        [FromServices] IAuditLog audit, CancellationToken ct)
    {
        Result allowed = await AuthorizeAsync("EmailSettings.Test", approval, actor, audit, ct);
        if (allowed.IsFailure) { return ErrorResultMapper.ToErrorResult(allowed.Error); }
        Result result = await mail.SendTestAsync(input.Revision, input.Recipient, ct, input.Template);
        await approval.RecordOutcomeAsync(result.IsSuccess, CancellationToken.None);
        await audit.LogAsync(actor.AuditActorId, result.IsSuccess ? "EmailSettings.TestSent" : "EmailSettings.TestFailed",
            "EmailSettings", "global", cancellationToken: CancellationToken.None);
        return result.IsSuccess ? TypedResults.NoContent() : ErrorResultMapper.ToErrorResult(result.Error);
    }

    private static async Task<IResult> VersionsAsync(string kind, HttpResponse response,
        [FromServices] IAccessMailSettings mail, CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        Result<MailVersionInfo[]> result = await mail.VersionsAsync(kind, ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : ErrorResultMapper.ToErrorResult(result.Error);
    }

    private static async Task<IResult> VersionAsync(string kind, int number, HttpResponse response,
        [FromServices] IAccessMailSettings mail, CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        Result<MailDraft> result = await mail.VersionAsync(kind, number, ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : ErrorResultMapper.ToErrorResult(result.Error);
    }

    private static async Task<IResult> RestoreAsync(string kind, int number, [FromBody] RestoreTemplate input,
        [FromHeader(Name = AdministrativeActorContext.ApprovalHeader)] string? administrativeApproval,
        [FromServices] IAccessMailSettings mail, [FromServices] IAdministrativeApproval approval,
        [FromServices] IAdministrativeActorContext actor, [FromServices] IAuditLog audit, CancellationToken ct)
    {
        if (kind is not ("approved" or "denied" or "submitted") || number < 1) { return TypedResults.NotFound(); }
        Result allowed = await AuthorizeAsync("EmailTemplate.Restore", approval, actor, audit, ct, $"{kind}/v{number}");
        if (allowed.IsFailure) { return ErrorResultMapper.ToErrorResult(allowed.Error); }
        Result<MailTemplateView> result = await mail.RestoreTemplateAsync(kind, number, input.CurrentRevision, actor.AuditActorId, ct);
        await approval.RecordOutcomeAsync(result.IsSuccess, CancellationToken.None);
        if (result.IsFailure) { return ErrorResultMapper.ToErrorResult(result.Error); }
        await audit.LogAsync(actor.AuditActorId, "EmailTemplate.Restored", "EmailTemplate", kind,
            $"Restored version {number}, revision: {result.Value.Draft.Revision}", CancellationToken.None);
        return TypedResults.Ok(result.Value);
    }

    private static async Task<IResult> HistoryAsync(HttpResponse response, [FromServices] IAccessMailSettings mail,
        string? status, int? page, CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        if (page is < 1 or > 1000000 || status is not (null or "" or "sent" or "pending" or "failed" or "skipped"))
        {
            return TypedResults.BadRequest();
        }
        return TypedResults.Ok(await mail.HistoryAsync(status, page ?? 1, ct));
    }

    private static async Task<IResult> RetryAsync(Guid id, [FromBody] RetryDelivery input, [FromServices] IAccessMailSettings mail,
        [FromHeader(Name = AdministrativeActorContext.ApprovalHeader)] string? administrativeApproval,
        [FromServices] IAdministrativeApproval approval, [FromServices] IAdministrativeActorContext actor,
        [FromServices] IAuditLog audit, CancellationToken ct)
    {
        Result allowed = await AuthorizeAsync("EmailDelivery.Retry", approval, actor, audit, ct, id.ToString());
        if (allowed.IsFailure) { return ErrorResultMapper.ToErrorResult(allowed.Error); }
        Result result = await mail.RetryAsync(id, input.Failures, ct);
        await approval.RecordOutcomeAsync(result.IsSuccess, CancellationToken.None);
        await audit.LogAsync(actor.AuditActorId, result.IsSuccess ? "EmailDelivery.RetryQueued" : "EmailDelivery.RetryRejected",
            "EmailDelivery", id.ToString(), cancellationToken: CancellationToken.None);
        return result.IsSuccess ? TypedResults.NoContent() : ErrorResultMapper.ToErrorResult(result.Error);
    }

    private static async Task<Result> AuthorizeAsync(string operation, IAdministrativeApproval approval,
        IAdministrativeActorContext actor, IAuditLog audit, CancellationToken ct, string target = "global")
    {
        await approval.CaptureAuthorityAsync(ct);
        Result result = await approval.RequireAsync(operation, target, cancellationToken: ct);
        if (result.IsFailure)
        {
            await audit.LogAsync(actor.AuditActorId, "EmailSettings.Denied", "EmailSettings", target,
                $"{operation}: {result.Error.Code}", CancellationToken.None);
        }
        return result;
    }
}
