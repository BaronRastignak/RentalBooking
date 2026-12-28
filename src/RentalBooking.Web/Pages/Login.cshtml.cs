using Microsoft.AspNetCore.Mvc.RazorPages;

namespace RentalBooking.Web.Pages;

public sealed class LoginModel(IConfiguration configuration) : PageModel
{
    public string? ChallengeId { get; private set; }
    public string? Error { get; private set; }
    public bool DemoModeEnabled => configuration.GetValue("DemoMode:Enabled", false);

    public void OnGet()
    {
        ChallengeId = Request.Query["challenge"];
        Error = Request.Query["error"];
    }
}