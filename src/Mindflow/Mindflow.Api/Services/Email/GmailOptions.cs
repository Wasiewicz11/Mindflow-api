namespace Mindflow.Api.Services.Email;

/// <summary>Google OAuth settings of the "Połącz z Google" e-mail provider.</summary>
public static class GmailOptions
{
    public static bool IsAvailable(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration["Google:ClientId"])
        && !string.IsNullOrWhiteSpace(configuration["Google:ClientSecret"])
        && !string.IsNullOrWhiteSpace(configuration["Google:Gmail:RedirectUri"]);

    public static string? RedirectUri(IConfiguration configuration) =>
        NonBlank(configuration["Google:Gmail:RedirectUri"]);

    public static string FrontendReturnUrl(IConfiguration configuration) =>
        (NonBlank(configuration["Google:Gmail:FrontendReturnUrl"])
         ?? NonBlank(configuration["Google:Calendar:FrontendReturnUrl"])
         ?? NonBlank(configuration["Cors:FrontendUrl"])
         ?? "http://localhost:5173").TrimEnd('/');

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
