using Microsoft.Playwright;

namespace RentalBooking.E2ETests;

/// <summary>Проверяет доступность навигации и модальные сценарии входа и выхода в браузере.</summary>
public sealed class AuthenticationModalTests
{
    /// <summary>Проверяет гостевую навигацию, вход, подтверждение выхода и английскую локализацию диалогов.</summary>
    [Fact]
    public async Task GuestAndAuthenticatedUserCanUseAuthenticationDialogs()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var browserContext = await browser.NewContextAsync();
        var page = await browserContext.NewPageAsync();
        var baseUrl = Environment.GetEnvironmentVariable("RENTAL_BOOKING_E2E_BASE_URL") ?? "http://localhost:8080";
        var businessesLink = page.Locator(".nav-scrollable nav")
            .GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Мои компании", Exact = true });

        await page.GotoAsync(baseUrl);
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Управление арендой залов" }).WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        Assert.Equal(0, await businessesLink.CountAsync());

        await page.GotoAsync($"{baseUrl.TrimEnd('/')}/onboarding");
        await page.GetByRole(AriaRole.Dialog).WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        Assert.Equal(1, await page.Locator(".page").CountAsync());
        Assert.Equal(0, await businessesLink.CountAsync());

        var phone = $"+7{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}";
        await page.GetByLabel("Номер телефона").FillAsync(phone);
        var challengeResponseTask = page.WaitForResponseAsync(response =>
            response.Url.Contains("/auth/challenge", StringComparison.Ordinal));
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Продолжить" }).ClickAsync();
        var challengeResponse = await challengeResponseTask;
        Assert.Equal(302, challengeResponse.Status);
        Assert.Contains("challenge=", page.Url, StringComparison.Ordinal);
        await page.GetByLabel("Код подтверждения").WaitForAsync();
        await page.GetByLabel("Код подтверждения").FillAsync("1111");
        var verifyResponseTask = page.WaitForResponseAsync(response =>
            response.Url.Contains("/auth/verify", StringComparison.Ordinal));
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Подтвердить и войти" }).ClickAsync();
        var verifyResponse = await verifyResponseTask;
        Assert.Equal(302, verifyResponse.Status);
        Assert.Contains("error=login.codeInvalid", page.Url, StringComparison.Ordinal);
        await page.GetByText("Код неверный или срок его действия истёк. Запросите новый код.").WaitForAsync();

        await page.GetByLabel("Код подтверждения").FillAsync("0000");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Подтвердить и войти" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Компании", Exact = true }).WaitForAsync();
        await businessesLink.WaitForAsync();

        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Выйти", Exact = true }).ClickAsync();
        await page.WaitForTimeoutAsync(500);
        var logoutDialog = page.GetByRole(AriaRole.Dialog);
        var logoutPrompt = logoutDialog.GetByText("Вы действительно хотите выйти из учётной записи?");
        Assert.True(await logoutPrompt.CountAsync() > 0,
            $"Logout confirmation is missing. URL: {page.Url}; page text: {await page.Locator("body").InnerTextAsync()}");
        await logoutDialog.Locator("a.btn-outline-secondary").ClickAsync();
        await businessesLink.WaitForAsync();

        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Выйти", Exact = true }).ClickAsync();
        logoutDialog = page.GetByRole(AriaRole.Dialog);
        await logoutDialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Выйти" }).ClickAsync();
        await page.Locator(".px-3.py-2")
            .GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Вход по телефону" })
            .WaitForAsync();
        Assert.Equal(0, await businessesLink.CountAsync());

        await page.Locator("#interactive-ready").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "English" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Manage your rental rooms" }).WaitForAsync();
        await page.Locator(".px-3.py-2")
            .GetByRole(AriaRole.Link, new LocatorGetByRoleOptions { Name = "Sign in by phone" })
            .ClickAsync();
        await page.GetByRole(AriaRole.Dialog).WaitForAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Sign in by phone" }).WaitForAsync();

        await browserContext.CloseAsync();
    }
}