using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenIdentityStack.Domain.Federation;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Persistence.Groups;
using System.Text.Json;

namespace OpenIdentityStack.Api.Provisioning;

internal sealed partial class ProvisioningApi
{
    private const string snapshotKey = "ois.directory_snapshot";
    internal sealed record LoginEvidence(string Source, Guid Provider, string Issuer, string Claim, string Subject, string[] Groups);

    internal static void CaptureGroups(IConfiguration settings, AuthenticationProperties properties,
        Guid provider, string issuer, string? subject, System.IdentityModel.Tokens.Jwt.JwtPayload payload)
    {
        properties.Items.Remove(snapshotKey);
        DirectorySource? source = DirectorySource.Read(settings)
            .SingleOrDefault(x => x.ProviderId == provider && x.GroupClaim is not null);
        if (source is null || issuer != source.Issuer || string.IsNullOrWhiteSpace(subject)) { return; }

        using var document = JsonDocument.Parse(payload.SerializeToJson());
        JsonElement token = document.RootElement;
        if (token.TryGetProperty("hasgroups", out _) || token.TryGetProperty("_claim_names", out _)
            || token.TryGetProperty("_claim_sources", out _) || token.TryGetProperty("groups_overage", out _)
            || !token.TryGetProperty(source.GroupClaim!, out JsonElement claim) || claim.ValueKind != JsonValueKind.Array
            || claim.GetArrayLength() > 200) { return; }
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (JsonElement value in claim.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 and <= 256 } id
                || string.IsNullOrWhiteSpace(id) || id != id.Trim() || id.Any(char.IsControl)) { return; }
            ids.Add(id);
        }
        properties.SetString(snapshotKey, JsonSerializer.Serialize(new LoginEvidence(source.Id, provider, issuer, source.GroupClaim!, subject, ids.ToArray())));
    }

    internal async Task<(bool Allowed, LoginEvidence? Snapshot)> ValidateLoginAsync(AuthenticationProperties? properties,
        Guid provider, string issuer, string subject)
    {
        DirectorySource? source = DirectorySource.Read(configuration).SingleOrDefault(x => x.ProviderId == provider && x.GroupClaim is not null);
        if (source is null) { return (true, null); }
        string correlation = Guid.NewGuid().ToString("N");
        string actor = "provider:" + provider;
        LoginEvidence? evidence = properties?.GetString(snapshotKey) is { } json ? JsonSerializer.Deserialize<LoginEvidence>(json) : null;
        if (issuer != source.Issuer || evidence is null || evidence.Provider != provider || evidence.Issuer != issuer || evidence.Subject != subject || evidence.Source != source.Id || evidence.Claim != source.GroupClaim)
        {
            Record(source.Id, actor, "OIDC", 403, "Incomplete or untrusted group evidence. Check issuer, subject, group claim and token overage. Memberships preserved.", correlation);
            await db.SaveChangesAsync(CancellationToken.None);
            return (false, null);
        }
        return (true, evidence);
    }

    internal async Task<bool> SynchronizeLoginAsync(LoginEvidence evidence, UserId userId, CancellationToken ct)
    {
        string correlation = Guid.NewGuid().ToString("N");
        string actor = userId.Value.ToString();
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockProvisioningAsync(ct);
        var provider = new UpstreamProviderId(evidence.Provider);
        bool active = await db.Users.AsNoTracking().AnyAsync(user => user.Id == userId && user.Status == UserStatus.Active
            && !user.RequiresPasswordChange && user.UpstreamIdentities.Any(identity => identity.ProviderId == provider
                && identity.SubjectId == evidence.Subject && identity.Issuer == evidence.Issuer), ct);
        if (!active || await db.DirectoryGroups.AnyAsync(g => g.Source == evidence.Source && g.LoginProviderId != evidence.Provider, ct))
        {
            Record(evidence.Source, actor, "OIDC", 403, "Check account status, provider ownership and linked identity.", correlation);
            await db.SaveChangesAsync(CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
            return false;
        }
        string[] ids = evidence.Groups;
        DirectoryGroup[] known = await db.DirectoryGroups.Include(x => x.Members).Include(x => x.Contributions).AsSplitQuery()
            .Where(x => x.Source == evidence.Source && x.FromLogin && (ids.Contains(x.ExternalId) || x.Members.Any(m => m.UserId == userId)))
            .ToArrayAsync(ct);
        HashSet<string> remaining = ids.ToHashSet(StringComparer.Ordinal);
        foreach (DirectoryGroup group in known)
        {
            bool member = remaining.Remove(group.ExternalId);
            if (member == group.Members.Any(m => m.UserId == userId)) { continue; }
            if (member) { group.Members.Add(new() { ExternalGroupId = group.Id, UserId = userId }); }
            else { group.Members.RemoveAll(m => m.UserId == userId); }
            group.Revision++;
            DirectoryAccess.Reconcile(group);
        }
        foreach (string externalId in remaining)
        {
            var group = new DirectoryGroup
            {
                Source = evidence.Source, ExternalId = externalId, DisplayName = externalId, NormalizedName = externalId.ToUpperInvariant(), FromLogin = true, LoginProviderId = evidence.Provider
            };
            group.Members.Add(new() { ExternalGroupId = group.Id, UserId = userId });
            db.DirectoryGroups.Add(group);
        }
        Record(evidence.Source, actor, "OIDC", 200, "Complete snapshot reconciled.", correlation);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
