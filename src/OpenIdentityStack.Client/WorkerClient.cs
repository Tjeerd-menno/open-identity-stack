using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace OpenIdentityStack.Client;

public sealed class ClientCredential(string secret, string version)
{
    internal string Secret { get; } = secret;
    public string Version { get; } = version;
}

public enum AcquisitionFailure { InvalidCredentials, Rejected, Unavailable, InvalidResponse }

public sealed class TokenAcquisitionException(AcquisitionFailure failure)
    : Exception($"Token acquisition failed ({failure}).")
{
    public AcquisitionFailure Failure { get; } = failure;
}

public static class WorkerClient
{
    public const string AuthorityClient = "OpenIdentityStack.Authority";

    public static IHttpClientBuilder AddOpenIdentityStackClient(this IServiceCollection services, string name, Uri destination,
        Uri issuer, string clientId, string resource, IEnumerable<string> scopes,
        Func<CancellationToken, ValueTask<ClientCredential>> credentials, bool sendResourceIndicator = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(credentials);
        string[] requested = scopes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (name == AuthorityClient || !ValidBase(issuer) || !ValidBase(destination)
            || !Uri.TryCreate(resource, UriKind.Absolute, out Uri? audience) || audience.Fragment.Length != 0
            || requested.Length == 0 || requested.Any(static s => string.IsNullOrWhiteSpace(s) || s.Any(char.IsWhiteSpace)))
        {
            throw new ArgumentException("Expected HTTPS base URIs, a resource URI, a unique client name and individual scopes.");
        }

        var key = new RequestKey(issuer.AbsoluteUri, clientId, resource, string.Join(' ', requested), sendResourceIndicator);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<TokenStore>();
        services.AddHttpClient(AuthorityClient, static client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
            client.MaxResponseContentBufferSize = 256 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(NewHandler).RemoveAllLoggers();

        return services.AddHttpClient(name, client => client.BaseAddress = destination)
            .ConfigurePrimaryHttpMessageHandler(NewHandler)
            .AddHttpMessageHandler(provider => new BearerHandler(destination, key, credentials, provider.GetRequiredService<TokenStore>()));
    }

    private static HttpClientHandler NewHandler() => new() { AllowAutoRedirect = false, UseCookies = false };

    private static bool ValidBase(Uri uri) => uri is { IsAbsoluteUri: true, Scheme: "https", UserInfo: "", Fragment: "", Query: "" }
        && uri.AbsoluteUri.EndsWith('/');

    private sealed record RequestKey(string Issuer, string ClientId, string Resource, string Scopes, bool SendResourceIndicator);

    private sealed class BearerHandler(Uri destination, RequestKey key,
        Func<CancellationToken, ValueTask<ClientCredential>> credentials, TokenStore store) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is not { IsAbsoluteUri: true, UserInfo: "" } uri
                || request.Headers.Host is not null || !destination.IsBaseOf(uri)
                || !uri.AbsolutePath.StartsWith(destination.AbsolutePath, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Request is outside the configured API.");
            }

            string token = await store.AcquireAsync(key, credentials, cancellationToken);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            try { return await base.SendAsync(request, cancellationToken); }
            finally { request.Headers.Authorization = null; }
        }
    }

    private sealed class TokenStore(IHttpClientFactory factory, TimeProvider clock) : IDisposable
    {
        private readonly ConcurrentDictionary<RequestKey, Entry> entries = new();

        public async Task<string> AcquireAsync(RequestKey key, Func<CancellationToken, ValueTask<ClientCredential>> credentials,
            CancellationToken cancellationToken)
        {
            Entry entry = entries.GetOrAdd(key, static _ => new Entry());
            await entry.Gate.WaitAsync(cancellationToken);
            try
            {
                ClientCredential credential = await credentials(cancellationToken);
                if (string.IsNullOrWhiteSpace(credential.Secret) || string.IsNullOrWhiteSpace(credential.Version))
                {
                    throw new TokenAcquisitionException(AcquisitionFailure.InvalidCredentials);
                }
                DateTimeOffset now = clock.GetUtcNow();
                if (entry.Token is not null && entry.Version == credential.Version && now < entry.RenewAt) { return entry.Token; }

                entry.Token = null;
                using HttpClient client = factory.CreateClient(AuthorityClient);
                var issuer = new Uri(key.Issuer);
                using HttpResponseMessage discovery = await client.GetAsync(new Uri(issuer, ".well-known/openid-configuration"), cancellationToken);
                if (discovery.StatusCode != HttpStatusCode.OK) { throw new TokenAcquisitionException(AcquisitionFailure.Unavailable); }
                Metadata? metadata = await discovery.Content.ReadFromJsonAsync<Metadata>(cancellationToken);
                if (metadata?.Issuer != key.Issuer || !Uri.TryCreate(metadata.TokenEndpoint, UriKind.Absolute, out Uri? endpoint)
                    || !issuer.IsBaseOf(endpoint) || endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0)
                {
                    throw new TokenAcquisitionException(AcquisitionFailure.InvalidResponse);
                }

                var fields = new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials", ["client_id"] = key.ClientId, ["client_secret"] = credential.Secret,
                    ["scope"] = key.Scopes
                };
                if (key.SendResourceIndicator) { fields["resource"] = key.Resource; }
                using var form = new FormUrlEncodedContent(fields);
                using HttpResponseMessage response = await client.PostAsync(endpoint, form, cancellationToken);
                if ((int)response.StatusCode >= 500 || response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout)
                {
                    throw new TokenAcquisitionException(AcquisitionFailure.Unavailable);
                }
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new TokenAcquisitionException(AcquisitionFailure.InvalidCredentials);
                }
                TokenResponse? result = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);
                if (response.StatusCode != HttpStatusCode.OK || result?.Error is not null)
                {
                    throw new TokenAcquisitionException(result?.Error == "invalid_client"
                        ? AcquisitionFailure.InvalidCredentials : AcquisitionFailure.Rejected);
                }
                if (result is null || string.IsNullOrWhiteSpace(result.Token) || result.Token.Any(static c => char.IsControl(c) || char.IsWhiteSpace(c))
                    || !string.Equals(result.Type, "Bearer", StringComparison.OrdinalIgnoreCase) || result.Seconds <= 0
                    || now.AddSeconds(result.Seconds) <= clock.GetUtcNow())
                {
                    throw new TokenAcquisitionException(AcquisitionFailure.InvalidResponse);
                }
                cancellationToken.ThrowIfCancellationRequested();
                entry.RenewAt = now.AddSeconds(result.Seconds - Math.Min(30, result.Seconds / 10.0));
                entry.Version = credential.Version;
                entry.Token = result.Token;
                return entry.Token;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TokenAcquisitionException(AcquisitionFailure.Unavailable);
            }
            catch (HttpRequestException) { throw new TokenAcquisitionException(AcquisitionFailure.Unavailable); }
            catch (JsonException) { throw new TokenAcquisitionException(AcquisitionFailure.InvalidResponse); }
            finally { entry.Gate.Release(); }
        }

        public void Dispose()
        {
            foreach (Entry entry in entries.Values) { entry.Dispose(); }
        }

        private sealed class Entry : IDisposable
        {
            public SemaphoreSlim Gate { get; } = new(1, 1);
            public string? Token { get; set; }
            public string? Version { get; set; }
            public DateTimeOffset RenewAt { get; set; }
            public void Dispose() => Gate.Dispose();
        }

        private sealed record Metadata(string Issuer, [property: JsonPropertyName("token_endpoint")] string TokenEndpoint);
        private sealed record TokenResponse([property: JsonPropertyName("access_token")] string? Token,
            [property: JsonPropertyName("token_type")] string? Type, [property: JsonPropertyName("expires_in")] int Seconds, string? Error);
    }
}
