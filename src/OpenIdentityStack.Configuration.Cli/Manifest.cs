using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace OpenIdentityStack.Configuration.Cli;

internal sealed record Manifest(string ApiVersion)
{
    internal const string Version = "openidentitystack.io/v1";
    public Catalog[] Namespaces { get; init; } = [];
    public Resource[] Resources { get; init; } = [];
    public BusinessRole[] Roles { get; init; } = [];
    public Client[] Applications { get; init; } = [];
    public Grant[] Grants { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GroupDefinition[]? Groups { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProviderMetadata[]? Providers { get; init; }
}

internal sealed record GroupDefinition(string Name, string Description);
internal sealed record ProviderMetadata(string Name, string DisplayName);
internal sealed record Catalog(string Id, string DisplayName, string Version, Permission[] Permissions);
internal sealed record Permission(string Key, string DisplayName);
internal sealed record Resource(string Audience, string Scope, string DisplayName, string[] PermissionNamespaces, bool Enabled = true);
internal sealed record BusinessRole(string Name, string DisplayName, string[] Permissions);
internal sealed record Client(string ClientId, string DisplayName, string Profile, string ClientType,
    string[] AllowedGrantTypes, string[] AllowedScopes, string[] RedirectUris, string[] PostLogoutRedirectUris,
    bool RequirePkce, bool RequireConsent);
internal sealed record Grant(string ClientId, string Scope, string[] DelegatedPermissions, string[] ApplicationPermissions, bool Revoke = false);

internal sealed class ConfigurationException(string message) : Exception(message);

internal static class Document
{
    private static readonly JsonSerializerOptions options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true,
        MaxDepth = 20,
        NewLine = "\n"
    };

    internal static string Json<T>(T value) => JsonSerializer.Serialize(value, options);

    internal static bool Yaml(string file) => Path.GetExtension(file).ToLowerInvariant() is ".yaml" or ".yml";

    internal static async Task<Manifest> ReadAsync(string path, string? overlay, CancellationToken token, bool forTests = false)
    {
        string input = await File.ReadAllTextAsync(path, token);
        string? overrides = overlay is null ? null : await File.ReadAllTextAsync(overlay, token);
        return Parse(input, Yaml(path), overrides, overlay is not null && Yaml(overlay), forTests);
    }

    internal static Manifest Parse(string input, bool yaml, string? overlay = null, bool overlayYaml = false, bool forTests = false)
        => Validation.Normalize(ParseDocument<Manifest>(input, yaml, overlay, overlayYaml), forTests);

    internal static T ParseDocument<T>(string input, bool yaml, string? overlay = null, bool overlayYaml = false) where T : class
    {
        try
        {
            string json = ToJson(input, yaml);
            if (overlay is not null)
            {
                JsonObject resolved = ReadObject(json);
                Merge(resolved, ReadObject(ToJson(overlay, overlayYaml)));
                json = resolved.ToJsonString();
            }
            return JsonSerializer.Deserialize<T>(json, options)
                ?? throw new ConfigurationException("$ expected an object.");
        }
        catch (JsonException ex)
        {
            throw new ConfigurationException($"{ex.Path ?? "$"} invalid, missing, duplicate or unsupported field.");
        }
        catch (YamlDotNet.Core.YamlException ex)
        {
            throw new ConfigurationException($"Invalid YAML at line {ex.Start.Line}, column {ex.Start.Column}.");
        }
    }

    private static string ToJson(string input, bool yaml)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(input) > 4_194_304) { throw new ConfigurationException("Manifest exceeds 4 MiB."); }
        return yaml ? ConvertYaml(input) : input;
    }

    private static JsonObject ReadObject(string input)
    {
        JsonObject root = JsonNode.Parse(input,
            documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 20 }) as JsonObject
            ?? throw new ConfigurationException("Expected a manifest object.");
        if (root.Any(entry => entry.Value is null)) { throw new ConfigurationException("Null collections are unsupported."); }
        return root;
    }

    private static void Merge(JsonObject target, JsonObject overlay)
    {
        foreach ((string collection, JsonNode? value) in overlay)
        {
            if (collection == "apiVersion")
            {
                if (!JsonNode.DeepEquals(value, target[collection])) { throw new ConfigurationException("Overlay version mismatch."); }
                continue;
            }
            string key = collection switch
            {
                "namespaces" => "id",
                "resources" => "scope",
                "applications" or "grants" => "clientId",
                "roles" or "groups" or "providers" => "name",
                _ => throw new ConfigurationException("Unsupported overlay collection.")
            };
            static string Field(JsonObject item, string field) =>
                item[field] is JsonValue scalar && scalar.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text)
                    ? text : throw new ConfigurationException($"Missing stable key {field}.");
            (string, string) Key(JsonObject item) => (Field(item, key), collection == "grants" ? Field(item, "scope") : "");
            if (value is not JsonArray changes || (target[collection] is not null and not JsonArray))
            { throw new ConfigurationException($"Expected an array for {collection}."); }
            if (target[collection] is null) { target[collection] = new JsonArray(); }
            JsonArray entries = target[collection]!.AsArray();
            var existing = new Dictionary<(string, string), JsonObject>();
            var seen = new HashSet<(string, string)>();
            foreach (JsonNode? item in entries)
            {
                if (item is not JsonObject row || !existing.TryAdd(Key(row), row))
                { throw new ConfigurationException($"Invalid or duplicate base entry in {collection}."); }
            }
            foreach (JsonNode? item in changes)
            {
                if (item is not JsonObject row || !seen.Add(Key(row)))
                { throw new ConfigurationException($"Invalid or duplicate overlay entry in {collection}."); }
                if (!existing.TryGetValue(Key(row), out JsonObject? original)) { entries.Add(row.DeepClone()); continue; }
                foreach ((string name, JsonNode? field) in row) { original[name] = field?.DeepClone(); }
            }
        }
    }

    private static string ConvertYaml(string input)
    {
        using var buffer = new MemoryStream();
        using var writer = new Utf8JsonWriter(buffer);
        using var reader = new StringReader(input);
        var parser = new Parser(reader);
        parser.Consume<StreamStart>();
        parser.Consume<DocumentStart>();
        WriteNode(parser, writer, "$", 0);
        parser.Consume<DocumentEnd>();
        parser.Consume<StreamEnd>();
        writer.Flush();
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    // Consume events directly so aliases, custom tags and implicit object construction are never resolved.
    private static void WriteNode(Parser parser, Utf8JsonWriter writer, string path, int depth)
    {
        if (depth > 20 || parser.Current is not NodeEvent node || !node.Anchor.IsEmpty || !node.Tag.IsEmpty)
        {
            throw new ConfigurationException($"{path} expected a simple mapping, sequence or scalar.");
        }

        if (parser.TryConsume<MappingStart>(out _))
        {
            writer.WriteStartObject();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            while (!parser.TryConsume<MappingEnd>(out _))
            {
                Scalar key = parser.Consume<Scalar>();
                if (!key.Anchor.IsEmpty || !key.Tag.IsEmpty || !keys.Add(key.Value))
                {
                    throw new ConfigurationException($"{path} duplicate or unsupported key at line {key.Start.Line}.");
                }
                writer.WritePropertyName(key.Value);
                WriteNode(parser, writer, $"{path}.{key.Value}", depth + 1);
            }
            writer.WriteEndObject();
        }
        else if (parser.TryConsume<SequenceStart>(out _))
        {
            writer.WriteStartArray();
            int index = 0;
            while (!parser.TryConsume<SequenceEnd>(out _))
            {
                WriteNode(parser, writer, $"{path}[{index++}]", depth + 1);
            }
            writer.WriteEndArray();
        }
        else
        {
            Scalar value = parser.Consume<Scalar>();
            if (value.Style == ScalarStyle.Plain && value.Value is "true" or "false")
            {
                writer.WriteBooleanValue(value.Value == "true");
            }
            else if (value.Style == ScalarStyle.Plain && (value.Value is "" or "null" or "~"
                || decimal.TryParse(value.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)))
            {
                throw new ConfigurationException($"{path} expected a string or boolean. Quote numeric strings.");
            }
            else { writer.WriteStringValue(value.Value); }
        }
    }
}
