using Microsoft.Playwright;

namespace RentalBooking.E2ETests;

/// <summary>Проверяет локализованную форму переключателя временных ошибок webhook.</summary>
public sealed class ExternalDemoFailureSwitchTest
{
    /// <summary>Устанавливает счётчик временных ошибок через защищённую antiforgery форму.</summary>
    [Fact]
    public async Task OperatorCanSetTemporaryWebhookFailures()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var browserContext = await browser.NewContextAsync();
        var page = await browserContext.NewPageAsync();
        var baseUrl = Environment.GetEnvironmentVariable("RENTAL_BOOKING_EXTERNAL_DEMO_URL") ?? "http://localhost:8081";
        await page.GotoAsync(baseUrl);

        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Имитатор webhook бронирований" }).WaitForAsync();
        await page.GetByLabel("Отклонить следующие N webhook-запросов").FillAsync("2");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Задать ошибки" }).ClickAsync();
        await page.GetByText("Осталось временных ошибок: 2", new PageGetByTextOptions { Exact = true }).WaitForAsync();

        await browserContext.CloseAsync();
    }
}