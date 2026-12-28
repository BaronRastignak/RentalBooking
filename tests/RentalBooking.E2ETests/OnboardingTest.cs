using Microsoft.Playwright;

namespace RentalBooking.E2ETests;

/// <summary>Проверяет в браузере настройку компании в деморежиме, управление залами и переключение языка.</summary>
public sealed class OnboardingTest
{
    /// <summary>Создаёт демонстрационную компанию и зал, затем проверяет доступность английской локализации.</summary>
    [Fact]
    public async Task DemoUserCanOnboardManageRoomAndSwitchLanguage()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var browserContext = await browser.NewContextAsync();
        var page = await browserContext.NewPageAsync();
        var baseUrl = Environment.GetEnvironmentVariable("RENTAL_BOOKING_E2E_BASE_URL") ?? "http://localhost:8080";
        await page.GotoAsync(baseUrl);

        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Управление арендой залов" }).WaitForAsync();
        await page.GotoAsync($"{baseUrl.TrimEnd('/')}/login");
        var phone = $"+7{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}";
        await page.GetByLabel("Номер телефона").FillAsync(phone);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Продолжить" }).ClickAsync();
        await page.GetByLabel("Код подтверждения").WaitForAsync();
        await page.GetByLabel("Код подтверждения").FillAsync("0000");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Подтвердить и войти" }).ClickAsync();

        await page.GetByLabel("Название компании").WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        await page.GetByLabel("Название компании").FillAsync("Playwright Studio");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Создать компанию" }).ClickAsync();
        await page.WaitForTimeoutAsync(500);
        if (await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Залы и недельное расписание" }).CountAsync() == 0)
        {
            var body = await page.Locator("body").InnerTextAsync();
            throw new InvalidOperationException($"Business creation did not open rooms. Page: {body}");
        }

        await page.Locator("#interactive-ready").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        await page.GetByLabel("Название зала").FillAsync("Главный зал");
        var monday = page.GetByRole(AriaRole.Row).Filter(new LocatorFilterOptions { HasText = "Понедельник" });
        await monday.GetByRole(AriaRole.Checkbox).CheckAsync();
        await monday.Locator("input[type='time']").Nth(0).FillAsync("09:00");
        await monday.Locator("input[type='time']").Nth(1).FillAsync("18:00");
        await page.GetByRole(AriaRole.Button, new() { Name = "Сохранить" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new() { Name = "Главный зал" }).WaitForAsync();
        await page.GetByRole(AriaRole.Heading, new() { Name = "Залы и недельное расписание" }).WaitForAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "English" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new() { Name = "Rooms and weekly schedule" }).WaitForAsync();

        await browserContext.CloseAsync();
    }
}
