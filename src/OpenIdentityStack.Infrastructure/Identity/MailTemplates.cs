using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Infrastructure.Identity;

public sealed record MailDraft(string Kind, Guid Revision, string Subject, string Body);
public sealed record MailContent(string Subject, string Body);
public sealed record MailTemplateView(MailDraft Draft, MailContent Defaults, string[] Fields);
public sealed record MailVersionInfo(int Number, Guid Revision, DateTimeOffset? PublishedAt, string? PublishedBy, int? RestoredFrom);

internal sealed class MailTemplateRenderException : Exception;

internal static partial class MailTemplates
{
    internal static MailContent Health(HealthFinding finding, string notice, string reviewUrl)
    {
        var link = new Uri(new Uri(reviewUrl), "/identity-health");
        string state = notice == "recovered" ? "recovered" : $"{finding.Severity} ({notice})";
        return new($"Identity health · {finding.Category} {state}",
            $"Review this finding in Identity Health Center at {link}\n\nReference {finding.Id}");
    }

    private const string summary = "Submitted: {{submitted_at}}\nRequested duration: {{duration_minutes}} minutes";
    private const string footer = "\n\nView your requests: {{account_url}}\n\nReference: {{request_id}}";
    internal static readonly Dictionary<string, MailContent> Defaults = new(StringComparer.Ordinal)
    {
        ["submitted"] = new("New temporary access request",
            "A temporary role request was submitted.\n" + summary + "\n\nReview pending requests: {{review_url}}\n\nReference: {{request_id}}"),
        ["approved"] = new("Temporary access request approved",
            "Your temporary role request was approved.\n" + summary +
            "\nScheduled expiry: {{expires_at}}. Sign in again to pick up new permissions." + footer),
        ["denied"] = new("Temporary access request denied",
            "Your temporary role request was denied.\n" + summary + "\nNo access was granted by this request." + footer)
    };

    internal static MailTemplateView View(string kind, AccessMailTemplate? saved)
    {
        MailContent original = Defaults[kind];
        var draft = new MailDraft(kind, saved?.Revision ?? Guid.Empty, saved?.Subject ?? original.Subject, saved?.Body ?? original.Body);
        return new MailTemplateView(draft, original, Values(kind, Guid.Empty, DateTimeOffset.UnixEpoch, 0, null, "", "").Keys.ToArray());
    }

    private static Dictionary<string, string> Values(string kind, Guid id, DateTimeOffset submitted, int minutes,
        DateTimeOffset? expires, string reviewUrl, string accountUrl)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["request_id"] = id.ToString(),
            ["submitted_at"] = submitted.ToString("u", CultureInfo.InvariantCulture),
            ["duration_minutes"] = minutes.ToString(CultureInfo.InvariantCulture)
        };
        if (kind == "approved") { values["expires_at"] = expires?.ToString("u", CultureInfo.InvariantCulture) ?? ""; }
        if (kind == "submitted") { values["review_url"] = reviewUrl; }
        else { values["account_url"] = accountUrl; }
        return values;
    }

    [GeneratedRegex(@"\{\{([a-z_]+)\}\}|[{}]", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    internal static Result<MailContent> Render(MailDraft draft, Guid id, DateTimeOffset submitted, int minutes,
        DateTimeOffset? expires, string reviewUrl, string accountUrl)
    {
        if (draft.Kind is null || !Defaults.ContainsKey(draft.Kind) || string.IsNullOrWhiteSpace(draft.Subject) ||
            draft.Subject.Length > 200 || draft.Subject.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(draft.Body) || draft.Body.Length > 8000 ||
            draft.Body.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t')))
        {
            return DomainError.Validation("InvalidTemplate", "Choose a template, a single-line subject of up to 200 characters and a body of up to 8,000 characters.");
        }

        Dictionary<string, string> values = Values(draft.Kind, id, submitted, minutes, expires, reviewUrl, accountUrl);
        bool invalid = false;
        string Expand(Match match)
        {
            if (values.TryGetValue(match.Groups[1].Value, out string? value)) { return value; }
            invalid = true;
            return "";
        }

        string subject = Placeholder().Replace(draft.Subject, Expand);
        string body = Placeholder().Replace(draft.Body, Expand);
        if (invalid) { return DomainError.Validation("InvalidField", "Use only the available fields in double braces."); }
        if (subject.Any(char.IsControl) || subject.Length > 250 || body.Length > 32000 ||
            string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(body))
        {
            return DomainError.Validation("InvalidMessage", "Check the expanded subject and body lengths and required fields.");
        }

        return new MailContent(subject, body);
    }

    internal static Result<MailContent> Sample(MailDraft draft, AccessMailOptions options)
    {
        var submitted = new DateTimeOffset(2026, 8, 12, 9, 0, 0, TimeSpan.Zero);
        var id = new Guid("12345678-1234-4321-8123-123456789abc");
        string review = string.IsNullOrWhiteSpace(options.ReviewUrl) ? "https://admin.example.org/access-requests" : options.ReviewUrl;
        string account = string.IsNullOrWhiteSpace(options.AccountUrl) ? "https://identity.example.org/Account/AccessRequests" : options.AccountUrl;
        // IDs and UTC timestamps have fixed widths. Check the longest valid duration before showing the sample.
        Result<MailContent> longest = Render(draft, id, submitted, 1440, submitted.AddDays(1), review, account);
        if (longest.IsFailure) { return longest.Error; }
        return Render(draft, id, submitted, 60, submitted.AddMinutes(65), review, account);
    }
}

internal sealed partial class AccessMailSettings
{
    public async Task<MailTemplateView[]> TemplatesAsync(CancellationToken ct)
    {
        Dictionary<string, AccessMailTemplate> saved = await db.AccessMailTemplates.AsNoTracking().ToDictionaryAsync(row => row.Kind, ct);
        return MailTemplates.Defaults.Keys.Select(kind => MailTemplates.View(kind, saved.GetValueOrDefault(kind))).ToArray();
    }

    public async Task<Result<MailContent>> PreviewAsync(MailDraft draft, CancellationToken ct) =>
        MailTemplates.Sample(draft, await db.AccessMailSettings.AsNoTracking().SingleOrDefaultAsync(ct) ?? defaults.Value);

    public async Task<Result<MailVersionInfo[]>> VersionsAsync(string kind, CancellationToken ct)
    {
        if (!MailTemplates.Defaults.ContainsKey(kind)) { return UnknownVersion(); }
        MailVersionInfo[] versions = await db.AccessMailTemplateVersions.AsNoTracking()
            .Where(item => item.Kind == kind).OrderByDescending(item => item.Number)
            .Select(item => new MailVersionInfo(item.Number, item.Revision, item.PublishedAt, item.PublishedBy, item.RestoredFrom))
            .ToArrayAsync(ct);
        return versions.Length > 0 ? versions : new[] { new MailVersionInfo(1, Guid.Empty, null, null, null) };
    }

    public async Task<Result<MailDraft>> VersionAsync(string kind, int number, CancellationToken ct)
    {
        if (!MailTemplates.Defaults.ContainsKey(kind)) { return UnknownVersion(); }
        AccessMailTemplateVersion? row = await db.AccessMailTemplateVersions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Kind == kind && item.Number == number, ct);
        if (row is not null) { return new MailDraft(kind, row.Revision, row.Subject, row.Body); }
        if (number == 1) { return MailTemplates.View(kind, null).Draft; }
        return UnknownVersion();
    }

    private static DomainError UnknownVersion() =>
        DomainError.NotFound("MailTemplateVersion", "Template version not found.");

    public async Task<Result<MailTemplateView>> RestoreTemplateAsync(string kind, int number, Guid currentRevision,
        string actor, CancellationToken ct)
    {
        Result<MailDraft> source = await this.VersionAsync(kind, number, ct);
        if (source.IsFailure) { return source.Error; }
        if (source.Value.Revision == currentRevision)
        {
            return DomainError.Conflict("AlreadyCurrent", "This version is already published.");
        }

        return await this.PublishAsync(source.Value with { Revision = currentRevision }, actor, number, ct);
    }

    public Task<Result<MailTemplateView>> SaveTemplateAsync(MailDraft draft, string actor, CancellationToken ct) =>
        this.PublishAsync(draft, actor, null, ct);

    private async Task<Result<MailTemplateView>> PublishAsync(MailDraft draft, string actor, int? restoredFrom, CancellationToken ct)
    {
        Result<MailContent> preview = await this.PreviewAsync(draft, ct);
        if (preview.IsFailure) { return preview.Error; }

        AccessMailTemplate? saved = await db.AccessMailTemplates.SingleOrDefaultAsync(row => row.Kind == draft.Kind, ct);
        var conflict = DomainError.Conflict("TemplateChanged", "This template has changed. Reload before saving.");
        if ((saved?.Revision ?? Guid.Empty) != draft.Revision) { return conflict; }
        bool create = saved is null;
        int last = await db.AccessMailTemplateVersions.Where(item => item.Kind == draft.Kind)
            .MaxAsync(item => (int?)item.Number, ct) ?? 0;
        if (last == 0)
        {
            // Freeze the original wording before the first edit, even for built-in templates.
            MailDraft original = MailTemplates.View(draft.Kind, saved).Draft;
            db.AccessMailTemplateVersions.Add(new AccessMailTemplateVersion
            {
                Kind = draft.Kind, Number = 1, Revision = original.Revision,
                Subject = original.Subject, Body = original.Body
            });
            last = 1;
        }
        saved ??= new AccessMailTemplate { Kind = draft.Kind, Subject = draft.Subject, Body = draft.Body };
        saved.Subject = draft.Subject;
        saved.Body = draft.Body;
        saved.Revision = Guid.NewGuid();
        if (create) { db.AccessMailTemplates.Add(saved); }
        db.AccessMailTemplateVersions.Add(new AccessMailTemplateVersion
        {
            Kind = draft.Kind, Number = last + 1, Revision = saved.Revision,
            Subject = draft.Subject, Body = draft.Body, PublishedAt = DateTimeOffset.UtcNow,
            PublishedBy = actor, RestoredFrom = restoredFrom
        });
        // The live template and immutable snapshot commit together. Concurrent writers can
        // hit either the revision fence or the unique version number first.
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return conflict; }
        catch (DbUpdateException)
        {
            if (!await db.AccessMailTemplates.AsNoTracking().AnyAsync(row =>
                row.Kind == draft.Kind && row.Revision != draft.Revision, ct)) { throw; }
            return conflict;
        }
        return MailTemplates.View(draft.Kind, saved);
    }
}
