using System.Globalization;
using Microsoft.Playwright;

namespace RentalBooking.E2ETests;

/// <summary>Проверяет сортировку, редактирование и сохранение интервалов тарифной таблицы.</summary>
public sealed class PricingTableTest
{
    /// <summary>Сортирует интервалы, редактирует их после сортировки и проверяет сохранённый черновик.</summary>
    [Fact]
    public async Task AdminCanSortAndEditTariffIntervals()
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
        await page.GetByLabel("Название компании").FillAsync($"Pricing Studio {Guid.NewGuid():N}");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Создать компанию" }).ClickAsync();

        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Залы и недельное расписание" }).WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        await page.GetByLabel("Название зала").FillAsync("Тестовый зал тарифов");
        var monday = page.GetByRole(AriaRole.Row).Filter(new LocatorFilterOptions { HasText = "Понедельник" });
        await monday.GetByRole(AriaRole.Checkbox).CheckAsync();
        await monday.Locator("input[type='time']").Nth(0).FillAsync("09:00");
        await monday.Locator("input[type='time']").Nth(1).FillAsync("18:00");
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Сохранить" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new PageGetByRoleOptions { Name = "Тестовый зал тарифов" }).WaitForAsync();
        await page.GetByRole(AriaRole.Link, new PageGetByRoleOptions { Name = "Управление тарифами" }).ClickAsync();

        await page.GetByLabel("Название категории").FillAsync("Почасовая");
        var addRule = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Добавить интервал ставки" });
        foreach (var (index, day, rate) in new[]
                 {
                     (0, "Monday", "3000"),
                     (1, "Sunday", "1000"),
                     (2, "Wednesday", "2000")
                 })
        {
            await addRule.ClickAsync();
            await page.Locator($"#rule-day-{index}").SelectOptionAsync(day);
            await page.Locator($"#rule-start-{index}").FillAsync("09:00");
            await page.Locator($"#rule-end-{index}").FillAsync("10:00");
            await page.Locator($"#rule-rate-{index}").FillAsync(rate);
        }

        var table = page.GetByTestId("tariff-rules-table");
        var sortByWeekday = page.GetByRole(
            AriaRole.Button,
            new PageGetByRoleOptions { Name = "Сортировать по: День недели" });
        await sortByWeekday.ClickAsync();
        await AssertDaysAsync(page, table, ["Monday", "Wednesday", "Sunday"]);
        Assert.Equal("ascending", await table.Locator("thead th").Nth(1).GetAttributeAsync("aria-sort"));
        await sortByWeekday.ClickAsync();
        await AssertDaysAsync(page, table, ["Sunday", "Wednesday", "Monday"]);
        Assert.Equal("descending", await table.Locator("thead th").Nth(1).GetAttributeAsync("aria-sort"));

        var sortByRate = page.GetByRole(
            AriaRole.Button,
            new PageGetByRoleOptions { Name = "Сортировать по: Ставка в час (RUB)" });
        await sortByRate.ClickAsync();
        await AssertDaysAsync(page, table, ["Sunday", "Wednesday", "Monday"]);
        await sortByRate.ClickAsync();
        await AssertDaysAsync(page, table, ["Monday", "Wednesday", "Sunday"]);

        await table.Locator("tbody tr").Nth(2).Locator("input[type='number']").FillAsync("1500");
        await addRule.ClickAsync();
        await page.Locator("#rule-day-3").SelectOptionAsync("Tuesday");
        await page.Locator("#rule-start-3").FillAsync("09:00");
        await page.Locator("#rule-end-3").FillAsync("10:00");
        await page.Locator("#rule-rate-3").FillAsync("4000");
        await sortByWeekday.ClickAsync();
        await AssertDaysAsync(page, table, ["Monday", "Tuesday", "Wednesday", "Sunday"]);

        var wednesdayRow = table.Locator("tbody tr[data-rule-day='Wednesday']");
        await wednesdayRow
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Удалить интервал ставки" })
            .ClickAsync();
        await wednesdayRow.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
        Assert.Equal(3, await table.Locator("tbody tr").CountAsync());

        await page.GetByTestId("save-tariffs").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.querySelector('[data-testid=tariff-version]')?.textContent?.includes('1') ?? false",
            options: new PageWaitForFunctionOptions { Timeout = 10_000 });
        await page.ReloadAsync();
        await table.WaitForAsync();
        await page.Locator("#interactive-ready").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });

        Assert.Equal(3, await table.Locator("tbody tr").CountAsync());
        var savedSundayRate = await table.Locator("tbody tr[data-rule-day='Sunday'] input[type='number']").InputValueAsync();
        var savedTuesdayRate = await table.Locator("tbody tr[data-rule-day='Tuesday'] input[type='number']").InputValueAsync();
        Assert.Equal(1500m, decimal.Parse(savedSundayRate, CultureInfo.InvariantCulture));
        Assert.Equal(4000m, decimal.Parse(savedTuesdayRate, CultureInfo.InvariantCulture));

        await browserContext.CloseAsync();
    }

    /// <summary>Проверяет порядок дней, отображаемый текущей сортировкой тарифной таблицы.</summary>
    /// <param name="page">Страница браузера, на которой ожидается обновление Interactive Server.</param>
    /// <param name="table">Таблица интервальных ставок.</param>
    /// <param name="expectedDays">Ожидаемый порядок дней недели.</param>
    private static async Task AssertDaysAsync(IPage page, ILocator table, string[] expectedDays)
    {
        await page.WaitForFunctionAsync(
            "expectedDays => { const rows = document.querySelector('[data-testid=tariff-rules-table]').querySelectorAll('tbody tr'); " +
            "return JSON.stringify(Array.from(rows, row => row.getAttribute('data-rule-day'))) === JSON.stringify(expectedDays); }",
            expectedDays,
            new PageWaitForFunctionOptions { Timeout = 10_000 });
        var actualDays = await table.Locator("tbody tr").EvaluateAllAsync<string[]>(
            "rows => rows.map(row => row.getAttribute('data-rule-day'))");
        Assert.Equal(expectedDays, actualDays);
    }
}