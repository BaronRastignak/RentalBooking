using Microsoft.Playwright;

namespace RentalBooking.E2ETests;

/// <summary>Проверяет календарный порядок дней в форме и карточках залов.</summary>
public sealed class RoomsWeekdayOrderTest
{
    /// <summary>Сохраняет расписание с разными часами понедельника и воскресенья при создании и изменении зала.</summary>
    [Fact]
    public async Task RoomScheduleUsesMondayFirstOrderWithoutChangingDayBindings()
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
        await page.GetByLabel("Название компании").FillAsync($"Weekday Studio {Guid.NewGuid():N}");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Создать компанию" }).ClickAsync();

        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Залы и недельное расписание" }).WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        await AssertEditorDayOrderAsync(page);
        const string roomName = "Зал порядка дней";
        await page.GetByLabel("Название зала").FillAsync(roomName);
        await SetDayScheduleAsync(page, "Понедельник", "08:15", "17:45");
        await SetDayScheduleAsync(page, "Воскресенье", "10:30", "23:00");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Сохранить" }).ClickAsync();

        var roomCard = page.Locator("article.card").Filter(new LocatorFilterOptions
        {
            Has = page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = roomName })
        });
        await roomCard.WaitForAsync();
        await AssertCardDayOrderAsync(roomCard);
        await AssertCardScheduleAsync(roomCard, "Понедельник", "08:15–17:45");
        await AssertCardScheduleAsync(roomCard, "Воскресенье", "10:30–23:00");

        await roomCard.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Изменить" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Изменить зал" }).WaitForAsync();
        await AssertEditorDayOrderAsync(page);
        await AssertEditorScheduleAsync(page, "Понедельник", "08:15", "17:45");
        await AssertEditorScheduleAsync(page, "Воскресенье", "10:30", "23:00");
        await SetDayScheduleAsync(page, "Понедельник", "07:30", "16:00");
        await SetDayScheduleAsync(page, "Воскресенье", "12:00", "20:00");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Сохранить" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Добавить зал" }).WaitForAsync();

        await AssertCardDayOrderAsync(roomCard);
        await AssertCardScheduleAsync(roomCard, "Понедельник", "07:30–16:00");
        await AssertCardScheduleAsync(roomCard, "Воскресенье", "12:00–20:00");
        await browserContext.CloseAsync();
    }

    /// <summary>Проверяет порядок дней в таблице редактирования от понедельника до воскресенья.</summary>
    /// <param name="page">Страница редактирования залов.</param>
    private static async Task AssertEditorDayOrderAsync(IPage page)
    {
        var rows = page.Locator("section.card table tbody tr");
        var actualDays = await rows.EvaluateAllAsync<string[]>(
            "items => items.map(item => item.querySelector('th')?.textContent?.trim() ?? '')");
        Assert.Equal(["Понедельник", "Вторник", "Среда", "Четверг", "Пятница", "Суббота", "Воскресенье"], actualDays);
    }

    /// <summary>Проверяет порядок дней в карточке активного зала от понедельника до воскресенья.</summary>
    /// <param name="roomCard">Карточка проверяемого зала.</param>
    private static async Task AssertCardDayOrderAsync(ILocator roomCard)
    {
        var actualDays = await roomCard.Locator("ul li").EvaluateAllAsync<string[]>(
            "items => items.map(item => item.querySelector('span')?.textContent?.trim().replace(/:$/, '') ?? '')");
        Assert.Equal(["Понедельник", "Вторник", "Среда", "Четверг", "Пятница", "Суббота", "Воскресенье"], actualDays);
    }

    /// <summary>Включает день и задаёт ему время открытия и закрытия.</summary>
    /// <param name="page">Страница редактирования залов.</param>
    /// <param name="dayName">Локализованное название дня.</param>
    /// <param name="opensAt">Время открытия.</param>
    /// <param name="closesAt">Время закрытия.</param>
    private static async Task SetDayScheduleAsync(IPage page, string dayName, string opensAt, string closesAt)
    {
        var row = page.Locator("section.card table tbody tr").Filter(new LocatorFilterOptions { HasText = dayName });
        await row.GetByRole(AriaRole.Checkbox).CheckAsync();
        await row.Locator("input[type='time']").Nth(0).FillAsync(opensAt);
        await row.Locator("input[type='time']").Nth(1).FillAsync(closesAt);
    }

    /// <summary>Проверяет отображаемые поля расписания дня в редакторе.</summary>
    /// <param name="page">Страница редактирования залов.</param>
    /// <param name="dayName">Локализованное название дня.</param>
    /// <param name="opensAt">Ожидаемое время открытия.</param>
    /// <param name="closesAt">Ожидаемое время закрытия.</param>
    private static async Task AssertEditorScheduleAsync(IPage page, string dayName, string opensAt, string closesAt)
    {
        var row = page.Locator("section.card table tbody tr").Filter(new LocatorFilterOptions { HasText = dayName });
        Assert.Equal(opensAt, await row.Locator("input[type='time']").Nth(0).InputValueAsync());
        Assert.Equal(closesAt, await row.Locator("input[type='time']").Nth(1).InputValueAsync());
    }

    /// <summary>Проверяет сохранённый интервал времени дня в карточке зала.</summary>
    /// <param name="roomCard">Карточка проверяемого зала.</param>
    /// <param name="dayName">Локализованное название дня.</param>
    /// <param name="expectedHours">Ожидаемые часы работы.</param>
    private static async Task AssertCardScheduleAsync(ILocator roomCard, string dayName, string expectedHours)
    {
        var dayText = await roomCard.Locator("ul li")
            .Filter(new LocatorFilterOptions { HasText = dayName })
            .InnerTextAsync();
        Assert.Contains(expectedHours, dayText);
    }
}