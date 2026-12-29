using Microsoft.Playwright;

namespace RentalBooking.E2ETests;

/// <summary>Проверяет выпуск, перевыпуск и однократное отображение секрета в панели администратора.</summary>
public sealed class AdminIntegrationSecretTest
{
    /// <summary>Показывает новый секрет, заменяет его при ротации и скрывает после повторной загрузки страницы.</summary>
    [Fact]
    public async Task AdministratorCanIssueAndRotateSecretOnlyOnce()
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
        await page.GetByLabel("Название компании").FillAsync($"Integration Secret Studio {Guid.NewGuid():N}");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Создать компанию" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Залы и недельное расписание" }).WaitForAsync();
        await page.GotoAsync($"{baseUrl.TrimEnd('/')}/onboarding");
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Интеграции" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Интеграции", Exact = true }).WaitForAsync();
        await page.GetByText("Для этой компании пока нет событий бронирования.").WaitForAsync();

        var createSecretButton = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Создать или перевыпустить секрет" });
        await page.WaitForFunctionAsync(
            "() => document.querySelector('section[aria-labelledby=\"incoming-integration-title\"] button:not(:disabled)') !== null");
        await createSecretButton.ClickAsync();
        var secretField = page.GetByTestId("integration-secret-value");
        await secretField.WaitForAsync();
        var firstSecret = await secretField.InputValueAsync();
        Assert.Equal(64, firstSecret.Length);

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Создать или перевыпустить секрет" }).ClickAsync();
        await page.WaitForFunctionAsync(
            "previousSecret => { const field = document.querySelector('[data-testid=integration-secret-value]'); return field !== null && field.value !== previousSecret; }",
            firstSecret);
        var secondSecret = await secretField.InputValueAsync();
        Assert.NotEqual(firstSecret, secondSecret);

        await page.ReloadAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Интеграции", Exact = true }).WaitForAsync();
        Assert.Equal(0, await page.GetByTestId("integration-secret-value").CountAsync());
        await browserContext.CloseAsync();
    }
}