using System.IO.Compression;
using System.Net;
using System.Text;
using Google.Apis.Http;

namespace Mindflow.Api.Tests.Infrastructure;

/// <summary>Google client HTTP factory that answers from a script instead of the network.</summary>
public sealed class FakeGoogleHttp(Func<HttpRequestMessage, (HttpStatusCode Status, string Json)> respond) : HttpClientFactory
{
    private readonly Func<HttpRequestMessage, (HttpStatusCode Status, string Json)> _respond = respond;

    public List<(HttpMethod Method, Uri Uri, string Body)> Requests { get; } = [];
    public List<string?> Authorizations { get; } = [];

    protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => new Handler(this);

    private sealed class Handler(FakeGoogleHttp owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await ReadBodyAsync(request.Content, cancellationToken);
            lock (owner.Requests)
            {
                owner.Requests.Add((request.Method, request.RequestUri!, body));
                owner.Authorizations.Add(request.Headers.Authorization?.ToString());
            }
            var (status, json) = owner._respond(request);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }

        private static async Task<string> ReadBodyAsync(HttpContent? content, CancellationToken ct)
        {
            if (content is null) return "";
            if (!content.Headers.ContentEncoding.Contains("gzip")) return await content.ReadAsStringAsync(ct);
            await using var gzip = new GZipStream(await content.ReadAsStreamAsync(ct), CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            return await reader.ReadToEndAsync(ct);
        }
    }
}
