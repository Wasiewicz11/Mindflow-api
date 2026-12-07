using System.Net;
using Google;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Requests;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Gmail.v1;
using Google.Apis.Gmail.v1.Data;
using Google.Apis.Http;
using Google.Apis.Services;
using MimeKit;
using Mindflow.Api.Services.GoogleCalendar;
using IGoogleHttpClientFactory = Google.Apis.Http.IHttpClientFactory;

namespace Mindflow.Api.Services.Email;

public class GmailClient(IConfiguration configuration, IGoogleHttpClientFactory? httpClientFactory = null) : IGmailClient
{
    private const string FlowUser = "gmail";
    private const string RevokeUrl = "https://oauth2.googleapis.com/revoke";
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(30);

    private string ClientId =>
        configuration["Google:ClientId"]
        ?? throw new InvalidOperationException("Google:ClientId is not configured.");

    private string ClientSecret =>
        configuration["Google:ClientSecret"]
        ?? throw new InvalidOperationException("Google:ClientSecret is not configured.");

    private string RedirectUri =>
        GmailOptions.RedirectUri(configuration)
        ?? throw new InvalidOperationException("Google:Gmail:RedirectUri is not configured.");

    public string BuildConsentUrl(string state)
    {
        var request = new GoogleAuthorizationCodeRequestUrl(new Uri("https://accounts.google.com/o/oauth2/v2/auth"))
        {
            ClientId = ClientId,
            Scope = $"{GmailService.Scope.GmailSend} openid email",
            RedirectUri = RedirectUri,
            AccessType = "offline",
            Prompt = "consent",
            State = state
        };
        return request.Build().ToString();
    }

    public async Task<GmailAuthorization> ExchangeCodeAsync(string code, CancellationToken ct)
    {
        var token = await CreateFlow().ExchangeCodeForTokenAsync(FlowUser, code, RedirectUri, ct);
        var email = GoogleCalendarClient.ExtractEmail(token.IdToken)
            ?? throw new InvalidOperationException("Google did not return an account email.");
        var scopes = (token.Scope ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new GmailAuthorization(email, token.RefreshToken, scopes.Contains(GmailService.Scope.GmailSend));
    }

    public async Task RevokeAsync(string refreshToken, CancellationToken ct)
    {
        using var http = Factory.CreateHttpClient(new CreateHttpClientArgs());
        http.Timeout = TimeSpan.FromSeconds(10);
        using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("token", refreshToken)]);
        using var response = await http.PostAsync(RevokeUrl, content, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Google token revoke failed with {(int)response.StatusCode}.", null, response.StatusCode);
    }

    public async Task SendAsync(string refreshToken, MimeMessage message, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(SendTimeout);
        try
        {
            var flow = CreateFlow();
            var token = await flow.RefreshTokenAsync(FlowUser, refreshToken, timeout.Token);
            var initializer = new BaseClientService.Initializer
            {
                HttpClientInitializer = new UserCredential(flow, FlowUser, token),
                ApplicationName = "Mindflow"
            };
            if (httpClientFactory is not null) initializer.HttpClientFactory = httpClientFactory;
            using var service = new GmailService(initializer);
            var raw = await EncodeAsync(message, timeout.Token);
            await service.Users.Messages.Send(new Message { Raw = raw }, "me").ExecuteAsync(timeout.Token);
        }
        catch (TokenResponseException exception) when (string.Equals(exception.Error?.Error, "invalid_grant", StringComparison.OrdinalIgnoreCase))
        {
            throw new GmailAuthorizationExpiredException();
        }
        catch (GoogleApiException exception) when (exception.HttpStatusCode == HttpStatusCode.Unauthorized)
        {
            throw new GmailAuthorizationExpiredException();
        }
        catch (OperationCanceledException exception) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Gmail send timed out.", exception);
        }
    }

    private static async Task<string> EncodeAsync(MimeMessage message, CancellationToken ct)
    {
        using var stream = new MemoryStream();
        await message.WriteToAsync(stream, ct);
        return Convert.ToBase64String(stream.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private IGoogleHttpClientFactory Factory => httpClientFactory ?? new HttpClientFactory();

    private GoogleAuthorizationCodeFlow CreateFlow()
    {
        var initializer = new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = new ClientSecrets { ClientId = ClientId, ClientSecret = ClientSecret },
            Scopes = [GmailService.Scope.GmailSend]
        };
        if (httpClientFactory is not null) initializer.HttpClientFactory = httpClientFactory;
        return new GoogleAuthorizationCodeFlow(initializer);
    }
}
