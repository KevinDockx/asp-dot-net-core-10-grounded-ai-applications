using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Morrowfield.Assistant.Authentication;

namespace Morrowfield.Assistant.Pages;

/// <summary>
/// Chooses one of the development users. The form only says which user; the claims come from
/// <see cref="DevelopmentUsers"/>.
/// </summary>
public class SignInModel : PageModel
{
    private readonly ILogger<SignInModel> _logger;

    public SignInModel(ILogger<SignInModel> logger)
    {
        _logger = logger;
    }

    public IReadOnlyList<DevelopmentUser> Users => DevelopmentUsers.All;

    public string? Message { get; private set; }

    public void OnGet()
    {
    }

    public IActionResult OnPost(string? userId)
    {
        DevelopmentUser? user = DevelopmentUsers.Find(userId);
        if (user is null)
        {
            _logger.LogWarning("Development sign-in rejected: unsupported user (unsupported-identity).");
            Message = "Unsupported development user.";
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        Response.Cookies.Append(DevelopmentAuthenticationHandler.CookieName, user.Id, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            IsEssential = true
        });

        return RedirectToPage("/Index");
    }

    public IActionResult OnPostSignOut()
    {
        Response.Cookies.Delete(DevelopmentAuthenticationHandler.CookieName);
        return RedirectToPage();
    }
}
