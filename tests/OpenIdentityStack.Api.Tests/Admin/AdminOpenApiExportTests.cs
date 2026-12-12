using Microsoft.OpenApi;
using OpenIdentityStack.Api.Tests.Fixtures;

namespace OpenIdentityStack.Api.Tests.Admin;

public sealed class AdminOpenApiExportTests(AppHostFixture fixture)
{
    [Fact]
    public async Task UpdateUser_DescribesTheUpdateReceipt()
    {
        OpenApiDocument document = await fixture.GetAdminOpenApiDocumentAsync();
        OpenApiOperation operation = document.Paths["/api/admin/users/{id}"].Operations![HttpMethod.Put];
        Assert.Equal("UpdateUser", operation.OperationId);

        IOpenApiResponse response = operation.Responses!["200"];
        Assert.NotNull(response.Content);
        OpenApiSchemaReference schema = Assert.IsType<OpenApiSchemaReference>(response.Content["application/json"].Schema);
        Assert.Equal("UpdateUserResponse", schema.Reference.Id);
        Assert.Equal(JsonSchemaType.Object, schema.Type);
        Assert.Contains("userId", schema.Required!);
        Assert.Contains("updatedAt", schema.Required!);
        Assert.Equal(JsonSchemaType.String, schema.Properties!["userId"].Type);
        Assert.Equal("uuid", schema.Properties["userId"].Format);
        Assert.Equal(JsonSchemaType.String, schema.Properties["updatedAt"].Type);
        Assert.Equal("date-time", schema.Properties["updatedAt"].Format);
    }

    [Fact]
    public async Task Document_DescribesOnlyAdminApiOperations()
    {
        OpenApiDocument document = await fixture.GetAdminOpenApiDocumentAsync();

        Assert.Contains("/api/admin/applications", document.Paths.Keys);
        Assert.Contains("/api/admin/users", document.Paths.Keys);
        Assert.All(document.Paths.Keys, path =>
            Assert.True(path == "/api/admin" || path.StartsWith("/api/admin/", StringComparison.Ordinal), path));

        string? outputPath = Environment.GetEnvironmentVariable("OIS_ADMIN_OPENAPI_OUTPUT");
        if (!string.IsNullOrEmpty(outputPath))
        {
            await using FileStream output = File.Create(outputPath);
            await document.SerializeAsJsonAsync(output, OpenApiSpecVersion.OpenApi3_0, TestContext.Current.CancellationToken);
        }
    }
}
