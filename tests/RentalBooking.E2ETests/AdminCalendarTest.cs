using Microsoft.Playwright;

namespace RentalBooking.E2ETests;

/// <summary>Проверяет браузерный сценарий создания, переноса и отмены брони администратором.</summary>
public sealed class AdminCalendarTest
{
    /// <summary>Управляет бронью из локализованного календаря компании.</summary>
    [Fact]
    public async Task AdminCanCreateMoveAndCancelBooking()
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
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        await page.GetByLabel("Название компании").FillAsync($"Calendar Studio {Guid.NewGuid():N}");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Создать компанию" }).ClickAsync();

        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Залы и недельное расписание" }).WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        await page.GetByLabel("Название зала").FillAsync("Календарный зал");
        var monday = page.GetByRole(AriaRole.Row).Filter(new LocatorFilterOptions { HasText = "Понедельник" });
        await monday.GetByRole(AriaRole.Checkbox).CheckAsync();
        await monday.Locator("input[type='time']").Nth(0).FillAsync("09:00");
        await monday.Locator("input[type='time']").Nth(1).FillAsync("18:00");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Сохранить" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Календарный зал" }).WaitForAsync();
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Управление тарифами" }).ClickAsync();
        await page.GetByLabel("Название категории").FillAsync("Почасовая");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Добавить интервал ставки" }).ClickAsync();
        await page.Locator("#rule-day-0").SelectOptionAsync("Monday");
        await page.Locator("#rule-start-0").FillAsync("09:00");
        await page.Locator("#rule-end-0").FillAsync("18:00");
        await page.Locator("#rule-rate-0").FillAsync("1200");
        await page.GetByTestId("save-tariffs").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.querySelector('[data-testid=tariff-version]')?.textContent?.includes('1') ?? false",
            options: new PageWaitForFunctionOptions { Timeout = 10_000 });
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Залы и недельное расписание" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Календарь бронирований" }).ClickAsync();
        await page.GetByTestId("booking-calendar").WaitForAsync();

        var mondayCell = page.GetByTestId("booking-calendar").Locator("tbody tr").First.Locator("td").First;
        await mondayCell.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Новая бронь" }).ClickAsync();
        await page.GetByLabel("Имя клиента").FillAsync("Клиент календаря");
        await page.GetByTestId("calculate-price").ClickAsync();
        await page.GetByTestId("price-quote").WaitForAsync();
        Assert.False(string.IsNullOrWhiteSpace(await page.GetByTestId("quote-total").InnerTextAsync()));
        await page.GetByTestId("confirm-booking").ClickAsync();
        var booking = page.GetByTestId("booking-item").Filter(new LocatorFilterOptions { HasText = "Клиент календаря" });
        await booking.WaitForAsync();
        await booking.GetByTestId("booking-price").WaitForAsync();

        await booking.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Перенести" }).ClickAsync();
        var startValue = await page.GetByLabel("Начало").InputValueAsync();
        var dateText = startValue[..10];
        await page.GetByLabel("Начало").FillAsync($"{dateText}T10:00");
        await page.GetByLabel("Окончание").FillAsync($"{dateText}T11:00");
        Assert.Equal($"{dateText}T10:00", await page.GetByLabel("Начало").InputValueAsync());
        Assert.Equal($"{dateText}T11:00", await page.GetByLabel("Окончание").InputValueAsync());
        await page.GetByTestId("calculate-price").ClickAsync();
        await page.GetByTestId("price-quote").WaitForAsync();
        await page.GetByTestId("confirm-booking").ClickAsync();

        booking = page.GetByTestId("booking-item").Filter(new LocatorFilterOptions { HasText = "Клиент календаря" });
        await page.WaitForTimeoutAsync(500);
        if (await booking.GetByText("10:00–11:00").CountAsync() == 0)
        {
            var pageText = await page.Locator("body").InnerTextAsync();
            var startAfterSubmit = await page.GetByLabel("Начало").InputValueAsync();
            var endAfterSubmit = await page.GetByLabel("Окончание").InputValueAsync();
            throw new InvalidOperationException(
                $"The booking move was not saved or rendered. Values: {startAfterSubmit}, {endAfterSubmit}. Page: {pageText}");
        }
        await booking.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Отменить бронь" }).ClickAsync();
        await booking.GetByText("Отменена").WaitForAsync();

        await browserContext.CloseAsync();
    }
}