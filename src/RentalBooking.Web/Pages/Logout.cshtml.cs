using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace RentalBooking.Web.Pages;

/// <summary>Предоставляет перенаправление с отдельного адреса выхода к общему модальному окну.</summary>
public sealed class LogoutModel : PageModel
{
    /// <summary>Открывает диалог подтверждения выхода в общем макете приложения.</summary>
    /// <returns>Перенаправление на главную страницу с открытым диалогом выхода.</returns>
    public IActionResult OnGet() => Redirect("/?dialog=logout");
}