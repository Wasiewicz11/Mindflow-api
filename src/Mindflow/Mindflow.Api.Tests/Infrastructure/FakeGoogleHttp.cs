using System.Net;
using System.Text;
using Google.Apis.Http;

namespace Mindflow.Api.Tests.Infrastructure;

/// <summary>Google client HTTP factory that answers from a script instead of the network.</summary>
public sealed class FakeGoogleHttp(Func<HttpRequestMessage, (HttpStatusCode Status, string Json)> respond) : HttpClientFactory
{
    private readonly Func<HttpRequestMessage, (HttpStatusCode Status, string Json)> _respond = respond;

    public List<(HttpMethod Method, Uri Uri, string Body)> Requests { get; } = [];

    protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => new Handler(this);

    private sealed class Handler(FakeGoogleHttp owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (owner.Requests) owner.Requests.Add((request.Method, request.RequestUri!, body));
            var (status, json) = owner._respond(request);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}
