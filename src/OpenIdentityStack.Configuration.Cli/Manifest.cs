using System.Text.Json;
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
}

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

    internal static Manifest Parse(string input, bool yaml)
    {
        try
        {
            if (System.Text.Encoding.UTF8.GetByteCount(input) > 4_194_304) { throw new ConfigurationException("Manifest exceeds 4 MiB."); }
            string json = yaml ? ConvertYaml(input) : input;
            Manifest manifest = JsonSerializer.Deserialize<Manifest>(json, options)
                ?? throw new ConfigurationException("$ expected an object.");
            return Validation.Normalize(manifest);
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
