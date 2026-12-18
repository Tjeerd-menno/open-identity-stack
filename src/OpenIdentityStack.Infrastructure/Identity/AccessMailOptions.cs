using System.ComponentModel.DataAnnotations.Schema;
using System.Net;
using System.Net.Mail;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace OpenIdentityStack.Infrastructure.Identity;

internal sealed class AccessMailOptions
{
    public int Id { get; set; } = 1;
    public Guid Revision { get; set; }
    public bool Enabled { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string? Username { get; set; }
    [NotMapped]
    public string? Password { get; set; }
    public string? ProtectedPassword { get; set; }
    public string From { get; set; } = "";
    public string[] Administrators { get; set; } = [];
    public string ReviewUrl { get; set; } = "";
    public string AccountUrl { get; set; } = "";

    public bool IsValid() =>
        Uri.CheckHostName(this.Host) != UriHostNameType.Unknown && this.Port is > 0 and <= 65535 &&
        (string.IsNullOrWhiteSpace(this.Username) == (string.IsNullOrWhiteSpace(this.Password) && this.ProtectedPassword is null)) &&
        ValidAddress(this.From) && this.Administrators.Length > 0 && this.Administrators.All(ValidAddress) &&
        ValidPage(this.ReviewUrl) && ValidPage(this.AccountUrl);

    internal bool SameAccount(AccessMailOptions other) =>
        string.Equals(this.Host, other.Host, StringComparison.OrdinalIgnoreCase) && this.Port == other.Port && this.Username == other.Username;

    internal IDataProtector Protector(IDataProtectionProvider provider) =>
        provider.CreateProtector("OpenIdentityStack.AccessMail.v1", this.Host.ToLowerInvariant(), this.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), this.Username!);

    private static bool ValidAddress(string address) =>
        MailAddress.TryCreate(address, out MailAddress? parsed) && parsed.Address == address;

    private static bool ValidPage(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 && !url.Any(char.IsWhiteSpace);
}

internal interface IAccessMailSender
{
    Task SendAsync(AccessMailOptions options, string recipient, string subject, string body, CancellationToken ct);
}

internal sealed class SmtpAccessMailSender(IOptions<AccessMailOptions> settings, IDataProtectionProvider protection) : IAccessMailSender
{
    public async Task SendAsync(AccessMailOptions options, string recipient, string subject, string body, CancellationToken ct)
    {
        using var client = new SmtpClient(options.Host, options.Port) { EnableSsl = true, UseDefaultCredentials = false };
        if (!string.IsNullOrWhiteSpace(options.Username))
        {
            string? password = options.ProtectedPassword is { } secret
                ? options.Protector(protection).Unprotect(secret)
                : options.SameAccount(settings.Value) ? settings.Value.Password : null;
            if (string.IsNullOrWhiteSpace(password)) { throw new InvalidOperationException("SMTP credentials unavailable."); }
            client.Credentials = new NetworkCredential(options.Username, password);
        }

        using var message = new MailMessage(new MailAddress(options.From), new MailAddress(recipient))
        {
            Subject = subject, Body = body, IsBodyHtml = false
        };
        await client.SendMailAsync(message, ct);
    }
}
