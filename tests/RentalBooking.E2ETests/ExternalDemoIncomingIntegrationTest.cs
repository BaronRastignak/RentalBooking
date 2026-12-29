using Microsoft.Playwright;

namespace RentalBooking.E2ETests;

/// <summary>Проверяет защищённую браузерную форму входящего integration API.</summary>
public sealed class ExternalDemoIncomingIntegrationTest
{
    /// <summary>Передаёт смену статуса без секрета и показывает безопасный API-ответ после CSRF-проверки.</summary>
    [Fact]
    public async Task IncomingFormRequiresSecretAndDisplaysApiResponse()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var browserContext = await browser.NewContextAsync();
        var page = await browserContext.NewPageAsync();
        var baseUrl = Environment.GetEnvironmentVariable("RENTAL_BOOKING_EXTERNAL_DEMO_URL") ?? "http://localhost:8081";
        await page.GotoAsync(baseUrl);

        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Имитатор webhook бронирований" }).WaitForAsync();
        await page.GetByLabel("Идентификатор брони").FillAsync(Guid.NewGuid().ToString("D"));
        await page.GetByLabel("Операция").SelectOptionAsync("status");
        await page.GetByLabel("Ожидаемая версия брони").FillAsync("1");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Отправить в API бронирований" }).ClickAsync();

        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Ответ входящего API" }).WaitForAsync();
        await page.GetByText("401", new PageGetByTextOptions { Exact = true }).WaitForAsync();
        await page.GetByText("integration.invalidSecret").WaitForAsync();

        await browserContext.CloseAsync();
    }
}