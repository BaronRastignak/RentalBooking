using System.Globalization;
using Microsoft.Playwright;

namespace RentalBooking.E2ETests;

/// <summary>Проверяет восстановление черновика и отображение будущих броней клиента.</summary>
public sealed class CustomerBookingRegressionTests
{
    /// <summary>Сохраняет выбранный гостем диапазон при создании первой учётной записи.</summary>
    [Fact]
    public async Task GuestBookingDraftSurvivesFirstTimeLogin()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var browserContext = await browser.NewContextAsync();
        var page = await browserContext.NewPageAsync();
        var bookingDate = GetNextBusinessMonday(Random.Shared.Next(200, 500)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var expectedStart = $"{bookingDate}T12:15";
        var expectedEnd = $"{bookingDate}T13:40";
        var startWithSeconds = $"{expectedStart}:00";
        var endWithSeconds = $"{expectedEnd}:00";

        await page.GotoAsync(
            $"{GetBaseUrl()}/b/demo-studio-one?culture=ru-RU&date={bookingDate}&start={Uri.EscapeDataString(startWithSeconds)}&end={Uri.EscapeDataString(endWithSeconds)}");
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Демо-студия 1" }).WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        Assert.Equal(expectedStart, await page.Locator("#public-start").InputValueAsync());
        Assert.Equal(expectedEnd, await page.Locator("#public-end").InputValueAsync());

        await SelectFreeRoomAsync(page);
        await page.Locator("#public-client-name").FillAsync("Новый клиент E2E");
        await page.GetByTestId("public-calculate-price").ClickAsync();
        await page.GetByTestId("public-price-quote").WaitForAsync();
        await page.GetByTestId("public-confirm-booking").ClickAsync();

        await SignInNewCustomerAsync(page);
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        await page.GetByTestId("public-price-quote").WaitForAsync();
        Assert.Equal(expectedStart, await page.Locator("#public-start").InputValueAsync());
        Assert.Equal(expectedEnd, await page.Locator("#public-end").InputValueAsync());
        await page.GetByTestId("public-confirm-booking").ClickAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Мои бронирования", Exact = true }).WaitForAsync();
        Assert.Single(await page.GetByTestId("customer-booking").AllAsync());

        await browserContext.CloseAsync();
    }

    /// <summary>Скрывает прошедшую бронь и сортирует будущие по началу, а не по времени создания.</summary>
    [Fact]
    public async Task CustomerPortalShowsOnlyUpcomingBookingsInChronologicalOrder()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var browserContext = await browser.NewContextAsync();
        var page = await browserContext.NewPageAsync();
        var pastDate = GetPreviousBusinessMonday(Random.Shared.Next(1, 100)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var futureDate = GetNextBusinessMonday(Random.Shared.Next(500, 900)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        await CreateBookingAsync(page, pastDate, new TimeOnly(10, 0), new TimeOnly(11, 0), createAccount: true);
        await CreateBookingAsync(page, futureDate, new TimeOnly(14, 0), new TimeOnly(15, 0), createAccount: false);
        await CreateBookingAsync(page, futureDate, new TimeOnly(11, 0), new TimeOnly(12, 0), createAccount: false);

        await page.GotoAsync($"{GetBaseUrl()}/my-bookings");
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Мои бронирования", Exact = true }).WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        var cards = page.GetByTestId("customer-booking");
        Assert.Equal(2, await cards.CountAsync());
        var starts = new List<DateTimeOffset>();
        for (var index = 0; index < await cards.CountAsync(); index++)
        {
            var value = await cards.Nth(index).GetAttributeAsync("data-start-utc");
            Assert.True(DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var start));
            starts.Add(start);
        }

        Assert.Equal(starts.OrderBy(start => start), starts);
        Assert.All(starts, start => Assert.True(start >= DateTimeOffset.UtcNow));

        await browserContext.CloseAsync();
    }

    /// <summary>Выполняет вход нового клиента через демонстрационный код подтверждения.</summary>
    /// <param name="page">Страница с открытым диалогом входа.</param>
    private static async Task SignInNewCustomerAsync(IPage page)
    {
        await page.GetByLabel("Номер телефона").WaitForAsync();
        await page.GetByLabel("Номер телефона").FillAsync($"+7{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Продолжить" }).ClickAsync();
        await page.GetByLabel("Код подтверждения").WaitForAsync();
        await page.GetByLabel("Код подтверждения").FillAsync("0000");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Подтвердить и войти" }).ClickAsync();
    }

    /// <summary>Создаёт бронь через публичную форму и при необходимости регистрирует клиента.</summary>
    /// <param name="page">Страница браузера, используемая для сценария.</param>
    /// <param name="date">Локальная дата бронирования в формате yyyy-MM-dd.</param>
    /// <param name="start">Местное время начала интервала.</param>
    /// <param name="end">Местное время завершения интервала.</param>
    /// <param name="createAccount">Показывает, требуется ли впервые войти в клиентскую учётную запись.</param>
    private static async Task CreateBookingAsync(IPage page, string date, TimeOnly start, TimeOnly end, bool createAccount)
    {
        await page.GotoAsync($"{GetBaseUrl()}/b/demo-studio-one?culture=ru-RU");
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Демо-студия 1" }).WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        await page.Locator("#availability-date").FillAsync(date);
        await SelectFreeRoomAsync(page);
        await page.Locator("#public-client-name").FillAsync($"Клиент E2E {Guid.NewGuid():N}");
        await page.Locator("#public-start").FillAsync($"{date}T{start.ToString("HH:mm", CultureInfo.InvariantCulture)}");
        await page.Locator("#public-end").FillAsync($"{date}T{end.ToString("HH:mm", CultureInfo.InvariantCulture)}");
        await page.GetByTestId("public-calculate-price").ClickAsync();
        await page.GetByTestId("public-price-quote").WaitForAsync();
        await page.GetByTestId("public-confirm-booking").ClickAsync();

        if (createAccount)
        {
            await SignInNewCustomerAsync(page);
            await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
            await page.GetByTestId("public-price-quote").WaitForAsync();
            Assert.Equal($"{date}T{start.ToString("HH:mm", CultureInfo.InvariantCulture)}", await page.Locator("#public-start").InputValueAsync());
            Assert.Equal($"{date}T{end.ToString("HH:mm", CultureInfo.InvariantCulture)}", await page.Locator("#public-end").InputValueAsync());
            await page.GetByTestId("public-confirm-booking").ClickAsync();
        }

        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Мои бронирования", Exact = true }).WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
    }

    /// <summary>Открывает страницу тестового сайта из переменной окружения или Docker Compose.</summary>
    /// <returns>Абсолютный адрес без завершающего разделителя.</returns>
    private static string GetBaseUrl()
    {
        return (Environment.GetEnvironmentVariable("RENTAL_BOOKING_E2E_BASE_URL") ?? "http://localhost:8080").TrimEnd('/');
    }

    /// <summary>Возвращает ближайший будущий понедельник со сдвигом на заданное число недель.</summary>
    /// <param name="weekOffset">Количество недель от ближайшего будущего понедельника.</param>
    /// <returns>Дата в часовом поясе расписания демо-компании.</returns>
    private static DateOnly GetNextBusinessMonday(int weekOffset)
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, timeZone).DateTime);
        var daysUntilMonday = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        var daysUntilNextMonday = daysUntilMonday == 0 ? 7 : daysUntilMonday;
        return today.AddDays(daysUntilNextMonday + weekOffset * 7);
    }

    /// <summary>Возвращает прошедший понедельник в часовом поясе расписания демо-компании.</summary>
    /// <returns>Дата последнего понедельника, строго предшествующего текущей дате компании.</returns>
    /// <param name="weekOffset">Количество недель от последнего завершённого понедельника.</param>
    private static DateOnly GetPreviousBusinessMonday(int weekOffset)
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, timeZone).DateTime);
        var daysSinceMonday = ((int)today.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        return today.AddDays(-(daysSinceMonday == 0 ? 7 : daysSinceMonday) - weekOffset * 7);
    }

    /// <summary>Выбирает первый зал с незанятыми интервалами на выбранную дату.</summary>
    /// <param name="page">Публичная страница компании.</param>
    private static async Task SelectFreeRoomAsync(IPage page)
    {
        var rooms = page.GetByTestId("public-room");
        var roomCount = await rooms.CountAsync();
        for (var index = 0; index < roomCount; index++)
        {
            var room = rooms.Nth(index);
            if (!await room.GetByText("Занятых интервалов нет.", new LocatorGetByTextOptions { Exact = true }).IsVisibleAsync())
            {
                continue;
            }

            var roomName = await room.Locator("h3").InnerTextAsync();
            await page.Locator("#public-room").SelectOptionAsync(new SelectOptionValue { Label = roomName });
            return;
        }

        throw new InvalidOperationException("На выбранную дату не найден зал без занятых интервалов.");
    }
}