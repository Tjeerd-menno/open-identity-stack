using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace OpenIdentityStack.Api.Tests.Admin;

internal static class AdminRequest
{
    internal static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        string? accessToken,
        HttpMethod method,
        string url,
        object? content = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrEmpty(accessToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        if (content is not null)
        {
            request.Content = JsonContent.Create(content);
        }

        return await client.SendAsync(request);
    }
}
