using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;

namespace RentalBooking.Web.Pages;

/// <summary>Предоставляет перенаправление с отдельного адреса входа к общему модальному окну.</summary>
public sealed class LoginModel : PageModel
{
    /// <summary>Перенаправляет прямой переход к модальному диалогу входа в основном макете.</summary>
    /// <returns>Перенаправление на главную страницу с параметрами диалога.</returns>
    public IActionResult OnGet()
    {
        var query = new Dictionary<string, string?>
        {
            ["dialog"] = "login",
            ["returnUrl"] = Request.Query["returnUrl"].ToString()
        };

        if (!string.IsNullOrWhiteSpace(Request.Query["challenge"]))
        {
            query["challenge"] = Request.Query["challenge"].ToString();
        }

        if (!string.IsNullOrWhiteSpace(Request.Query["error"]))
        {
            query["error"] = Request.Query["error"].ToString();
        }

        return Redirect(QueryHelpers.AddQueryString("/", query));
    }
}