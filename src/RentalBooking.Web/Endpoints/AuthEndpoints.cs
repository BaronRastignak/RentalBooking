using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Antiforgery;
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
                return Results.Redirect($"/login?challenge={challenge.Id:D}");
            }
            catch (DomainValidationException exception)
            {
                return Results.Redirect($"/login?error={Uri.EscapeDataString(exception.Code)}");
            }
            catch (InvalidOperationException)
            {
                return Results.Redirect("/login?error=login.deliveryUnavailable");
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
                return Results.Redirect("/login?error=login.codeInvalid");
            }

            var result = verificationService.Verify(challengeId, form["code"].ToString());
            if (!result.IsVerified || result.NormalizedPhone is null)
            {
                return Results.Redirect($"/login?challenge={challengeId:D}&error=login.codeInvalid");
            }

            var userId = await accountService.GetOrCreateAsync(result.NormalizedPhone, context.RequestAborted);
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString("D")) };
            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var principal = new ClaimsPrincipal(identity);
            await context.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                principal,
                new AuthenticationProperties { IsPersistent = true });

            return Results.Redirect("/onboarding");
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
}