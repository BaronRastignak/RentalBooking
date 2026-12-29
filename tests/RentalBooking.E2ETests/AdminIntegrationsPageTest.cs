using Microsoft.Playwright;

namespace RentalBooking.E2ETests;

/// <summary>Проверяет доступ к очереди интеграций из панели администратора компании.</summary>
public sealed class AdminIntegrationsPageTest
{
    /// <summary>Создаёт компанию и открывает доступную только после входа страницу интеграций.</summary>
    [Fact]
    public async Task AdminCanOpenIntegrationQueueForOwnBusiness()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var browserContext = await browser.NewContextAsync();
        var page = await browserContext.NewPageAsync();
        var baseUrl = Environment.GetEnvironmentVariable("RENTAL_BOOKING_E2E_BASE_URL") ?? "http://localhost:8080";
        await page.GotoAsync(baseUrl);

        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Управление арендой залов" }).WaitForAsync();
        await page.GotoAsync($"{baseUrl.TrimEnd('/')}/login");
        await page.GetByLabel("Номер телефона").FillAsync($"+7{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Продолжить" }).ClickAsync();
        await page.GetByLabel("Код подтверждения").WaitForAsync();
        await page.GetByLabel("Код подтверждения").FillAsync("0000");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Подтвердить и войти" }).ClickAsync();

        await page.GetByLabel("Название компании").WaitForAsync();
        await page.GetByLabel("Название компании").FillAsync($"Integration Studio {Guid.NewGuid():N}");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Создать компанию" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Залы и недельное расписание" }).WaitForAsync();

        await page.GotoAsync($"{baseUrl.TrimEnd('/')}/onboarding");
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Интеграции" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Интеграции" }).WaitForAsync();
        await page.GetByText("Для этой компании пока нет событий бронирования.").WaitForAsync();

        await browserContext.CloseAsync();
    }
}