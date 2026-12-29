using System.Globalization;
using Microsoft.Playwright;

namespace RentalBooking.E2ETests;

/// <summary>Проверяет публичное бронирование в двух компаниях и клиентский кабинет на русском и английском.</summary>
public sealed class CustomerBookingFlowTest
{
    /// <summary>Входит по телефону, бронирует две компании, видит общий список и отменяет собственные брони.</summary>
    [Fact]
    public async Task CustomerCanBookAcrossBusinessesAndCancelFromPortal()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var browserContext = await browser.NewContextAsync();
        var page = await browserContext.NewPageAsync();
        var baseUrl = Environment.GetEnvironmentVariable("RENTAL_BOOKING_E2E_BASE_URL") ?? "http://localhost:8080";
        var bookingDate = GetNextBusinessMonday();

        await page.GotoAsync($"{baseUrl.TrimEnd('/')}/b/demo-studio-one?culture=ru-RU");
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Демо-студия 1" }).WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        await page.GetByLabel("Дата доступности").FillAsync(bookingDate);
        await SelectFreeRoomAsync(page, "Занятых интервалов нет.");
        await page.GetByLabel("Имя клиента").FillAsync("Клиент E2E");
        await page.GetByTestId("public-calculate-price").ClickAsync();
        try
        {
            await page.GetByTestId("public-price-quote").WaitForAsync(new LocatorWaitForOptions { Timeout = 10_000 });
        }
        catch (TimeoutException exception)
        {
            throw new InvalidOperationException(
                $"The first public quote was not shown. URL: {page.Url}; page: {await page.Locator("body").InnerTextAsync()}",
                exception);
        }
        Assert.False(string.IsNullOrWhiteSpace(await page.GetByTestId("public-quote-total").InnerTextAsync()));
        await page.GetByTestId("public-confirm-booking").ClickAsync();

        await page.GetByLabel("Номер телефона").WaitForAsync();
        await page.GetByLabel("Номер телефона").FillAsync($"+7{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Продолжить" }).ClickAsync();
        await page.GetByLabel("Код подтверждения").WaitForAsync();
        await page.GetByLabel("Код подтверждения").FillAsync("0000");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Подтвердить и войти" }).ClickAsync();
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        await page.GetByTestId("public-price-quote").WaitForAsync();
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Мои бронирования", Exact = true }).WaitForAsync();
        await page.GetByTestId("public-confirm-booking").ClickAsync();
        try
        {
            await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Мои бронирования", Exact = true })
                .WaitForAsync(new LocatorWaitForOptions { Timeout = 10_000 });
        }
        catch (TimeoutException exception)
        {
            throw new InvalidOperationException(
                $"The first customer booking did not reach the portal. URL: {page.Url}; page: {await page.Locator("body").InnerTextAsync()}",
                exception);
        }
        Assert.Single(await page.GetByTestId("customer-booking").AllAsync());

        await page.GotoAsync($"{baseUrl.TrimEnd('/')}/b/demo-studio-two");
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Демо-студия 2" }).WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        await page.GotoAsync($"{baseUrl.TrimEnd('/')}/culture?culture=en-US&returnUrl=%2Fb%2Fdemo-studio-two");
        var cultureCookie = Assert.Single(await browserContext.CookiesAsync(), cookie => cookie.Name == ".AspNetCore.Culture");
        Assert.Contains("en-US", cultureCookie.Value, StringComparison.Ordinal);
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Демо-студия 2" }).WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        var englishPublicPageText = await page.Locator("body").InnerTextAsync();
        Assert.True(
            englishPublicPageText.Contains("Choose a room and time, review the price, and confirm your booking.", StringComparison.Ordinal),
            englishPublicPageText);
        await page.Locator("#availability-date").FillAsync(bookingDate);
        await SelectFreeRoomAsync(page, "No busy intervals.");
        await page.Locator("#public-client-name").FillAsync("Second business customer");
        await page.Locator("#public-start").FillAsync($"{bookingDate}T12:00");
        await page.Locator("#public-end").FillAsync($"{bookingDate}T13:00");
        await page.GetByTestId("public-calculate-price").ClickAsync();
        try
        {
            await page.GetByTestId("public-price-quote").WaitForAsync(new LocatorWaitForOptions { Timeout = 10_000 });
        }
        catch (TimeoutException exception)
        {
            throw new InvalidOperationException(
                $"The second public quote was not shown. URL: {page.Url}; start: {await page.Locator("#public-start").InputValueAsync()}; end: {await page.Locator("#public-end").InputValueAsync()}; page: {await page.Locator("body").InnerTextAsync()}",
                exception);
        }
        await page.GetByTestId("public-confirm-booking").ClickAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "My bookings", Exact = true }).WaitForAsync();

        await page.GotoAsync($"{baseUrl.TrimEnd('/')}/my-bookings");
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "My bookings", Exact = true }).WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        Assert.Equal(2, await page.GetByTestId("customer-booking").CountAsync());
        var firstBusinessBooking = page.GetByTestId("customer-booking").Filter(new LocatorFilterOptions { HasText = "Демо-студия 1" });
        var secondBusinessBooking = page.GetByTestId("customer-booking").Filter(new LocatorFilterOptions { HasText = "Демо-студия 2" });
        await firstBusinessBooking.GetByTestId("customer-cancel").ClickAsync();
        try
        {
            await firstBusinessBooking.GetByText("Cancelled", new LocatorGetByTextOptions { Exact = true })
                .WaitForAsync(new LocatorWaitForOptions { Timeout = 10_000 });
        }
        catch (TimeoutException exception)
        {
            throw new InvalidOperationException(
                $"The first cancellation was not visible. Card: {await firstBusinessBooking.InnerTextAsync()}; page: {await page.Locator("body").InnerTextAsync()}",
                exception);
        }
        await secondBusinessBooking.GetByTestId("customer-cancel").ClickAsync();
        await secondBusinessBooking.GetByText("Cancelled", new LocatorGetByTextOptions { Exact = true }).WaitForAsync();

        await browserContext.CloseAsync();
    }

    /// <summary>Выбирает ближайший будущий понедельник по времени компании.</summary>
    /// <returns>Дата формы в invariant формате yyyy-MM-dd.</returns>
    private static string GetNextBusinessMonday()
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, timeZone).DateTime);
        var daysUntilMonday = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        var daysUntilNextMonday = daysUntilMonday == 0 ? 7 : daysUntilMonday;
        var uniqueWeekOffset = Random.Shared.Next(1, 105) * 7;
        return today.AddDays(daysUntilNextMonday + uniqueWeekOffset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>Выбирает первый зал без занятости на отображаемую дату.</summary>
    /// <param name="page">Страница публичной доступности.</param>
    /// <param name="freeMessage">Локализованное сообщение об отсутствии занятых интервалов.</param>
    private static async Task SelectFreeRoomAsync(IPage page, string freeMessage)
    {
        var rooms = page.GetByTestId("public-room");
        var roomCount = await rooms.CountAsync();
        for (var index = 0; index < roomCount; index++)
        {
            var room = rooms.Nth(index);
            if (!await room.GetByText(freeMessage, new LocatorGetByTextOptions { Exact = true }).IsVisibleAsync())
            {
                continue;
            }

            var roomName = await room.Locator("h3").InnerTextAsync();
            await page.Locator("#public-room").SelectOptionAsync(new SelectOptionValue { Label = roomName });
            return;
        }

        throw new InvalidOperationException("No room with a free interval was found for the selected date.");
    }
}