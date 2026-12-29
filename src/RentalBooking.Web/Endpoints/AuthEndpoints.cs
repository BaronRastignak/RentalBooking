using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.WebUtilities;
using RentalBooking.Core;
using RentalBooking.Core.Identity;

namespace RentalBooking.Web.Endpoints;

/// <summary>Регистрирует HTTP-эндпоинты для подтверждения телефона, проверки кода и выхода.</summary>
public static class AuthEndpoints
{
    /// <summary>Регистрирует эндпоинты аутентификации, защищённые проверкой antiforgery.</summary>
    /// <param name="endpoints"><see cref="IEndpointRouteBuilder"/>, в который добавляются эндпоинты.</param>
    /// <returns><see cref="IEndpointRouteBuilder"/> для дальнейшей настройки эндпоинтов.</returns>
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/auth/challenge", async (
            HttpContext context,
            PhoneVerificationService verificationService,
            IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            try
            {
                var challenge = await verificationService.StartAsync(
                    form["phone"].ToString(),
                    context.RequestAborted);
                return Results.Redirect(BuildLoginRedirect(
                    form["returnUrl"].ToString(),
                    challenge.Id.ToString("D")));
            }
            catch (DomainValidationException exception)
            {
                return Results.Redirect(BuildLoginRedirect(form["returnUrl"].ToString(), error: exception.Code));
            }
            catch (InvalidOperationException)
            {
                return Results.Redirect(BuildLoginRedirect(form["returnUrl"].ToString(), error: "login.deliveryUnavailable"));
            }
        }).AllowAnonymous();

        endpoints.MapPost("/auth/verify", async (
            HttpContext context,
            PhoneVerificationService verificationService,
            UserAccountService accountService,
            IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            if (!Guid.TryParse(form["challenge"], out var challengeId))
            {
                return Results.Redirect(BuildLoginRedirect(
                    form["returnUrl"].ToString(),
                    error: "login.codeInvalid"));
            }

            var result = verificationService.Verify(challengeId, form["code"].ToString());
            if (!result.IsVerified || result.NormalizedPhone is null)
            {
                return Results.Redirect(BuildLoginRedirect(
                    form["returnUrl"].ToString(),
                    challengeId.ToString("D"),
                    "login.codeInvalid"));
            }

            var userId = await accountService.GetOrCreateAsync(result.NormalizedPhone, context.RequestAborted);
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString("D")) };
            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var principal = new ClaimsPrincipal(identity);
            await context.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                principal,
                new AuthenticationProperties { IsPersistent = true });

            return Results.Redirect(GetLocalReturnUrl(form["returnUrl"].ToString()));
        }).AllowAnonymous();

        endpoints.MapPost("/auth/logout", async (HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect("/");
        }).RequireAuthorization();

        return endpoints;
    }

    /// <summary>Создаёт адрес открытия модального окна входа с сохранением данных проверочного сеанса.</summary>
    /// <param name="returnUrl">Локальный адрес, на который следует вернуться после входа.</param>
    /// <param name="challengeId">Идентификатор проверочного сеанса, если он создан.</param>
    /// <param name="error">Код ошибки для локализации, если проверка завершилась ошибкой.</param>
    /// <returns>Локальный URL главной страницы с параметрами модального окна входа.</returns>
    private static string BuildLoginRedirect(string? returnUrl, string? challengeId = null, string? error = null)
    {
        var query = new Dictionary<string, string?>
        {
            ["dialog"] = "login",
            ["returnUrl"] = GetLocalReturnUrl(returnUrl)
        };

        if (challengeId is not null)
        {
            query["challenge"] = challengeId;
        }

        if (error is not null)
        {
            query["error"] = error;
        }

        return QueryHelpers.AddQueryString("/", query);
    }

    /// <summary>Оставляет адрес возврата в пределах текущего сайта.</summary>
    /// <param name="returnUrl">Адрес возврата, полученный из формы.</param>
    /// <returns>Локальный адрес или страница настройки компании по умолчанию.</returns>
    private static string GetLocalReturnUrl(string? returnUrl) =>
        !string.IsNullOrWhiteSpace(returnUrl)
        && returnUrl.StartsWith("/", StringComparison.Ordinal)
        && !returnUrl.StartsWith("//", StringComparison.Ordinal)
        && !returnUrl.Contains('\\')
        && !returnUrl.Any(char.IsControl)
            ? returnUrl
            : "/onboarding";
}