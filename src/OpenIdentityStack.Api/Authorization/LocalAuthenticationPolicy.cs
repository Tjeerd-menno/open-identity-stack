using System.Security.Claims;
using Microsoft.AspNetCore.WebUtilities;

namespace OpenIdentityStack.Api.Authorization;

public enum LocalRequirement { Password, Mfa, Passkey }

/// <summary>Deployment policy, indexed by exact OAuth client ID. Only the issuer supplies authentication evidence.</summary>
public sealed class LocalAuthenticationPolicy
{
    public const string Evidence = "ois_sign_in_method";
    public const string Passkey = "uv-passkey";
    public const string Totp = "password-totp";
    private readonly Dictionary<string, LocalRequirement> applications = new(StringComparer.Ordinal);
    private readonly LocalRequirement baseline;
    private readonly bool allowLegacy;

    internal LocalAuthenticationPolicy(IConfiguration configuration)
    {
        IConfigurationSection section = configuration.GetSection("LocalAuthentication");
        this.allowLegacy = section["Baseline"] is null;
        this.baseline = this.allowLegacy ? LocalRequirement.Password : Parse(section.GetSection("Baseline"));
        foreach (IConfigurationSection client in section.GetSection("Applications").GetChildren())
        {
            LocalRequirement requirement = Parse(client);
            if (string.IsNullOrWhiteSpace(client.Key) || requirement < this.baseline)
            {
                throw new InvalidOperationException($"{client.Path} must identify a client and meet LocalAuthentication:Baseline.");
            }
            this.applications.Add(client.Key, requirement);
        }
    }

    private static LocalRequirement Parse(IConfigurationSection setting) => setting.Value switch
    {
        "Password" => LocalRequirement.Password,
        "Mfa" => LocalRequirement.Mfa,
        "Passkey" => LocalRequirement.Passkey,
        _ => throw new InvalidOperationException($"{setting.Path} must be Password, Mfa or Passkey.")
    };

    public bool RequiresPasskey => this.baseline == LocalRequirement.Passkey || this.applications.ContainsValue(LocalRequirement.Passkey);

    public bool RequiresFactor => this.baseline != LocalRequirement.Password ||
        this.applications.Values.Any(value => value != LocalRequirement.Password);

    public LocalRequirement For(string? clientId) =>
        clientId is not null && this.applications.TryGetValue(clientId, out LocalRequirement requirement) ? requirement : this.baseline;

    // A return URL is only a hint to select the initial prompt. The protocol endpoints recheck the validated request.
    public LocalRequirement ForReturnUrl(string? url) =>
        this.For(url?.IndexOf('?', StringComparison.Ordinal) is >= 0 and var index
            ? QueryHelpers.ParseQuery(url[index..]).GetValueOrDefault("client_id").ToString() : null);

    public bool Allows(ClaimsPrincipal ticket, string? clientId)
    {
        Claim[] methods = ticket.FindAll(Evidence).ToArray();
        LocalRequirement requirement = this.For(clientId);
        if (methods.Length == 0) { return this.allowLegacy && requirement == LocalRequirement.Password; }
        if (methods.Length != 1) { return false; }
        return methods[0].Value switch
        {
            "external" or "emergency" or Passkey => true,
            Totp => requirement <= LocalRequirement.Mfa,
            "password" => requirement == LocalRequirement.Password,
            _ => false
        };
    }
}
