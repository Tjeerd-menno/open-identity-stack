using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenIdentityStack.Api.Provisioning;

internal sealed class ProvisioningFailure(int status, string reason, string? type = null) : Exception(reason)
{
    internal int Status => status;
    internal string? Type => type;
}

internal static partial class ScimProtocol
{
    internal const string Media = "application/scim+json";
    internal const string Core = "urn:ietf:params:scim:schemas:core:2.0:";
    internal const string Message = "urn:ietf:params:scim:api:messages:2.0:";
    internal const int Limit = 100;
    internal static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static readonly JsonNodeOptions caseInsensitive = new() { PropertyNameCaseInsensitive = true };
    internal static ProvisioningFailure Invalid() => new(400, "Check the supported attributes, operations and value types.", "invalidValue");
    internal static ProvisioningFailure Missing() => new(404, "No matching resource in this source.");
    internal static ProvisioningFailure Conflict() => new(409, "Check existing identifiers and local email ownership before retrying.", "uniqueness");
    internal static ProvisioningFailure Denied() => new(403, "Check the active application, source and required resource grant.");

    internal static object List(object[] rows, int total, int start) => new
    {
        schemas = new[] { Message + "ListResponse" }, totalResults = total, startIndex = start, itemsPerPage = rows.Length, Resources = rows
    };

    internal static object Discovery(string resource)
    {
        static object Resource(string name) => new
        {
            schemas = new[] { Core + "ResourceType" }, id = name, name, endpoint = "/" + name + "s", schema = Core + name
        };
        static object Attribute(string name, bool required = false, string type = "string", bool multiValued = false, object[]? subAttributes = null)
            => new { name, type, multiValued, required, subAttributes, mutability = name == "externalId" ? "immutable" : "readWrite", returned = "default" };
        static object Schema(string name, params object[] attributes) => new { schemas = new[] { Core + "Schema" }, id = Core + name, name, attributes };
        var unsupported = new { supported = false };
        return resource switch
        {
            "ServiceProviderConfig" => new
            {
                schemas = new[] { Core + "ServiceProviderConfig" },
                patch = new { supported = true }, filter = new { supported = true, maxResults = Limit },
                bulk = new { supported = false, maxOperations = 0, maxPayloadSize = 0 }, sort = unsupported,
                changePassword = unsupported, etag = unsupported,
                authenticationSchemes = new[] { new { type = "oauthbearertoken", name = "OAuth bearer", description = "Client credentials", primary = true } }
            },
            "ResourceTypes" => List([Resource("User"), Resource("Group")], 2, 1),
            "Schemas" => List([
                Schema("User", Attribute("externalId", true), Attribute("userName", true), Attribute("displayName"),
                    Attribute("active", type: "boolean"), Attribute("name", type: "complex", subAttributes: [Attribute("givenName"), Attribute("familyName")]),
                    Attribute("emails", type: "complex", multiValued: true, subAttributes: [Attribute("value", true), Attribute("type"), Attribute("primary", type: "boolean")])),
                Schema("Group", Attribute("externalId", true), Attribute("displayName", true),
                    Attribute("members", type: "complex", multiValued: true, subAttributes: [Attribute("value", true), Attribute("type")]))
            ], 2, 1),
            _ => throw Missing()
        };
    }

    [GeneratedRegex(@"^(userName|externalId|displayName|emails\.value)\s+eq\s+""([^""\r\n]{1,256})""$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Equality();

    internal static (string Field, string Value, int Start, int Count) Query(IQueryCollection query)
    {
        int Number(string key, int fallback, int minimum)
        {
            if (!query.TryGetValue(key, out Microsoft.Extensions.Primitives.StringValues raw)) { return fallback; }
            return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value >= minimum ? value : throw Invalid();
        }
        if (query.ContainsKey("sortBy") || query.ContainsKey("sortOrder")) { throw Invalid(); }
        int start = Number("startIndex", 1, 1);
        int count = Math.Min(Limit, Number("count", Limit, 0));
        if (!query.TryGetValue("filter", out Microsoft.Extensions.Primitives.StringValues filter)) { return ("", "", start, count); }
        Match match = filter.ToString().Length <= 512 ? Equality().Match(filter.ToString()) : Match.Empty;
        if (!match.Success) { throw BadFilter(); }
        return (match.Groups[1].Value.ToLowerInvariant(), match.Groups[2].Value, start, count);
    }

    internal static ProvisioningFailure BadFilter() => new(400, "Use a supported single equality filter.", "invalidFilter");

    internal static async Task<JsonObject> BodyAsync(HttpRequest request, string schema, CancellationToken ct)
    {
        if (!request.HasJsonContentType()) { throw new ProvisioningFailure(415, "Use application/scim+json."); }
        const int max = 1024 * 1024;
        if (request.ContentLength > max) { throw new ProvisioningFailure(413, "Reduce the request size."); }
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[16384];
        while (await request.Body.ReadAsync(chunk, ct) is int read && read > 0)
        {
            if (buffer.Length + read > max) { throw new ProvisioningFailure(413, "Reduce the request size."); }
            buffer.Write(chunk, 0, read);
        }
        JsonObject body = JsonNode.Parse(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), caseInsensitive,
            new JsonDocumentOptions { MaxDepth = 12, AllowDuplicateProperties = false }) as JsonObject ?? throw Invalid();
        if (body["schemas"] is not JsonArray { Count: 1 } schemas || Text(schemas[0]) != schema) { throw Invalid(); }
        return body;
    }

    internal static string Text(JsonNode? node)
    {
        if (node is JsonValue scalar && scalar.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text)
            && text.Length <= 256 && !text.Any(char.IsControl)) { return text.Trim(); }
        throw Invalid();
    }

    internal static IEnumerable<(string Action, string Path, JsonNode? Value)> Operations(JsonObject body)
    {
        if (body["Operations"] is not JsonArray { Count: > 0 and <= Limit } operations) { throw Invalid(); }
        foreach (JsonNode? item in operations)
        {
            if (item is not JsonObject op) { throw Invalid(); }
            string action = Text(op["op"]).ToLowerInvariant();
            if (action is not ("add" or "replace" or "remove")) { throw Invalid(); }
            if (op["path"] is not null) { yield return (action, Text(op["path"]).ToLowerInvariant(), op["value"]); }
            else if (action != "remove" && op["value"] is JsonObject { Count: > 0 } attributes)
            {
                foreach (KeyValuePair<string, JsonNode?> attribute in attributes)
                {
                    yield return (action, attribute.Key.ToLowerInvariant(), attribute.Value);
                }
            }
            else { throw Invalid(); }
        }
    }
}
