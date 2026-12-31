namespace OpenIdentityStack.Api.Authentication;

public sealed record ConsentViewModel(
    string ActionUrl,
    string ClientName,
    string ClientId,
    IReadOnlyList<string> Scopes,
    IReadOnlyList<string> Claims,
    IReadOnlyList<KeyValuePair<string, string>> RequestParameters,
    string Ticket,
    string SignedInAs);

public sealed record ConsentDetails(IReadOnlyList<string> Keys, bool Claims = false)
{
    public string? Describe(string key) => this.Claims ? DescribeClaim(key) : DescribeScope(key);

    private static string? DescribeScope(string scope) => scope switch
    {
        "openid" => "Sign you in and identify your account.",
        "profile" => "Read profile details such as your name, picture, language and time zone.",
        "email" => "Read your email address and whether it is verified.",
        "phone" => "Read your phone number and whether it is verified.",
        "address" => "Read your postal address.",
        "roles" => "See your assigned roles.",
        "offline_access" => "Keep accessing the approved data while you are away.",
        "ois.admin" => "Use the management API with your administrative permissions.",
        _ => null
    };

    private static string? DescribeClaim(string claim) => claim switch
    {
        "sub" => "Account identifier",
        "name" => "Full name",
        "given_name" => "First name",
        "middle_name" => "Middle name",
        "family_name" => "Family name",
        "nickname" => "Nickname",
        "preferred_username" => "Username",
        "profile" => "Profile link",
        "picture" => "Profile picture",
        "website" => "Website",
        "gender" => "Gender",
        "birthdate" => "Date of birth",
        "zoneinfo" => "Time zone",
        "locale" => "Language",
        "updated_at" => "When your profile was last changed",
        "email" => "Email address",
        "email_verified" => "Whether your email address is verified",
        "phone_number" => "Phone number",
        "phone_number_verified" => "Whether your phone number is verified",
        "address" => "Postal address",
        "role" or "roles" => "Assigned roles",
        "auth_time" => "When you signed in",
        "amr" => "How you signed in",
        "sid" => "Session identifier",
        _ => null
    };
}
