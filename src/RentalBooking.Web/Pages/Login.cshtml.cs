using Microsoft.AspNetCore.Mvc.RazorPages;

namespace RentalBooking.Web.Pages;

/// <summary>Предоставляет данные для формы подтверждения телефона на странице входа.</summary>
/// <param name="configuration">Конфигурация приложения, определяющая доступность деморежима.</param>
public sealed class LoginModel(IConfiguration configuration) : PageModel
{
    /// <summary>Возвращает идентификатор проверяемого сеанса, если он задан.</summary>
    public string? ChallengeId { get; private set; }
    
    /// <summary>Возвращает код ошибки для локализации на странице входа, если он задан.</summary>
    public string? Error { get; private set; }
    
    /// <summary>Показывает, включён ли явно настроенный деморежим.</summary>
    public bool DemoModeEnabled => configuration.GetValue("DemoMode:Enabled", false);

    /// <summary>Загружает сведения о проверочном сеансе и ошибке из строки запроса.</summary>
    public void OnGet()
    {
        ChallengeId = Request.Query["challenge"];
        Error = Request.Query["error"];
    }
}