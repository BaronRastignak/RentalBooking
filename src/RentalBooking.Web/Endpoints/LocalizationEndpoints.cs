using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Antiforgery;

namespace RentalBooking.Web.Endpoints;

public static class LocalizationEndpoints
{
    private static readonly HashSet<string> SupportedCultures = ["ru-RU", "en-US"];

    public static IEndpointRouteBuilder MapLocalizationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/culture", (
            HttpContext context,
            string? culture,
            string? returnUrl,
            IConfiguration configuration) =>
        {
            if (culture is not null && SupportedCultures.Contains(culture))
            {
                context.Response.Cookies.Append(
                    CookieRequestCultureProvider.DefaultCookieName,
                    CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
                    new CookieOptions
                    {
                        Expires = DateTimeOffset.UtcNow.AddYears(1),
                        IsEssential = true,
                        SameSite = SameSiteMode.Lax,
                        Secure = configuration.GetValue("Authentication:SecureCookies", true) || context.Request.IsHttps,
                        HttpOnly = true
                    });
            }

            var safeReturnUrl = IsLocalPath(returnUrl ?? string.Empty)
                ? returnUrl!
                : GetSameOriginRefererPath(context) ?? "/";
            return Results.LocalRedirect(safeReturnUrl);
        }).AllowAnonymous();

        endpoints.MapPost("/culture", async (
            HttpContext context,
            IAntiforgery antiforgery,
            IConfiguration configuration) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            var culture = form["culture"].ToString();
            if (SupportedCultures.Contains(culture))
            {
                context.Response.Cookies.Append(
                    CookieRequestCultureProvider.DefaultCookieName,
                    CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
                    new CookieOptions
                    {
                        Expires = DateTimeOffset.UtcNow.AddYears(1),
                        IsEssential = true,
                        SameSite = SameSiteMode.Lax,
                        Secure = configuration.GetValue("Authentication:SecureCookies", true) || context.Request.IsHttps,
                        HttpOnly = true
                    });
            }

            var returnUrl = form["returnUrl"].ToString();
            return Results.LocalRedirect(IsLocalPath(returnUrl) ? returnUrl : "/");
        }).AllowAnonymous();

        return endpoints;
    }

    private static bool IsLocalPath(string value) =>
        value.StartsWith('/') &&
        !value.StartsWith("//", StringComparison.Ordinal) &&
        !value.StartsWith("/\\", StringComparison.Ordinal) &&
        !value.Contains('\\', StringComparison.Ordinal) &&
        Uri.IsWellFormedUriString(value, UriKind.Relative);

    private static string? GetSameOriginRefererPath(HttpContext context)
    {
        var referer = context.Request.Headers.Referer.ToString();
        if (!Uri.TryCreate(referer, UriKind.Absolute, out var refererUri) ||
            !string.Equals(refererUri.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var path = $"{refererUri.PathAndQuery}{refererUri.Fragment}";
        return IsLocalPath(path) ? path : null;
    }
}