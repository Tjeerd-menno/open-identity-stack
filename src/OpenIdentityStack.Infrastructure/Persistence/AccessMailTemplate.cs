namespace OpenIdentityStack.Infrastructure.Persistence;

internal sealed class AccessMailTemplate
{
    public required string Kind { get; init; }
    public Guid Revision { get; set; }
    public required string Subject { get; set; }
    public required string Body { get; set; }
}

internal sealed class AccessMailTemplateVersion
{
    public required string Kind { get; init; }
    public required int Number { get; init; }
    public required Guid Revision { get; init; }
    public required string Subject { get; init; }
    public required string Body { get; init; }
    public string? PublishedBy { get; init; }
    public DateTimeOffset? PublishedAt { get; init; }
    public int? RestoredFrom { get; init; }
}
