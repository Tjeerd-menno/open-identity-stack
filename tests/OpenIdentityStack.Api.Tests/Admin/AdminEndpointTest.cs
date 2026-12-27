using System.Net.Http.Json;
using OpenIdentityStack.Api.Tests.Fixtures;

namespace OpenIdentityStack.Api.Tests.Admin;

public abstract class AdminEndpointTest(AppHostFixture fixture, string? clientPrefix = null) : IAsyncLifetime
{
    private HttpClient client = null!;

    protected AppHostFixture Fixture { get; } = fixture;
    protected Guid ActorId { get; } = Guid.NewGuid();

    public virtual async ValueTask InitializeAsync()
    {
        string clientId = clientPrefix is null ? this.ActorId.ToString() : $"{clientPrefix}-{this.ActorId:N}";
        this.client = await this.Fixture.CreateAuthenticatedClientAsync(clientId, "test-secret-123");
    }

    public ValueTask DisposeAsync()
    {
        this.client?.Dispose();
        return ValueTask.CompletedTask;
    }

    protected async Task<HttpResponseMessage> SendRequestAsync(HttpMethod method, string url, object? content = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (content is not null)
        {
            request.Content = JsonContent.Create(content);
        }

        return await this.client.SendAsync(request);
    }
}
