using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Morrowfield.Assistant.Authentication;

/// <summary>
/// Signs requests in as one of the two development users, so the assistant gets a real
/// <see cref="ClaimsPrincipal"/> without an identity provider.
/// </summary>
/// <remarks>
/// The cookie holds only which user was chosen. The claims come from <see cref="DevelopmentUsers"/>,
/// and an unsupported value fails authentication. This identity is separate from the developer's
/// Azure credential, which the application uses to call Azure services.
/// </remarks>
public sealed class DevelopmentAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "MorrowfieldDevelopment";

    public const string CookieName = "Morrowfield.DevelopmentUser";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Cookies.TryGetValue(CookieName, out string? userId))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        DevelopmentUser? user = DevelopmentUsers.Find(userId);
        if (user is null)
        {
            // The submitted value isn't logged, because it's untrusted input.
            Logger.LogWarning("Development sign-in rejected: unsupported user (unsupported-identity).");
            return Task.FromResult(AuthenticateResult.Fail("Unsupported development user."));
        }

        var principal = new ClaimsPrincipal(user.ToIdentity(Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Redirect("/SignIn");
        return Task.CompletedTask;
    }
}
