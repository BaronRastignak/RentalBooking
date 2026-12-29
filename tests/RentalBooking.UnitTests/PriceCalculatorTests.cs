using RentalBooking.Core.Pricing;

namespace RentalBooking.UnitTests;

/// <summary>Проверяет выбор тарифной категории и расчёт цены по локальным сегментам времени.</summary>
public sealed class PriceCalculatorTests
{
    /// <summary>Применяет категорию общей длительности ко всем ставкам внутри бронирования.</summary>
    [Fact]
    public void UsesCategorySelectedByFullDurationAcrossRateIntervals()
    {
        var baseCategory = new TariffCategory(Guid.NewGuid(), "База", 0);
        var plan = CreatePlan(
            [baseCategory],
            [new TariffRule(baseCategory.Id, DayOfWeek.Monday, 9 * 60, 10 * 60, 600m),
             new TariffRule(baseCategory.Id, DayOfWeek.Monday, 10 * 60, 11 * 60, 900m)]);

        var quote = PriceCalculator.Calculate(
            Utc(2026, 1, 5, 6, 0),
            Utc(2026, 1, 5, 8, 0),
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"),
            plan);

        Assert.Equal(1500m, quote.Total);
        Assert.Equal(2, quote.Segments.Count);
    }

    /// <summary>Переключает категорию ровно на пороге полной длительности.</summary>
    [Theory]
    [InlineData(119, 1190)]
    [InlineData(120, 1800)]
    public void SelectsCategoryAtExactDurationThreshold(int durationMinutes, decimal expectedTotal)
    {
        var first = new TariffCategory(Guid.NewGuid(), "База", 0);
        var second = new TariffCategory(Guid.NewGuid(), "Два часа", 120);
        var plan = new TariffPlan(4, "RUB", [first, second],
        [
            new TariffRule(first.Id, DayOfWeek.Monday, 9 * 60, 12 * 60, 600m),
            new TariffRule(second.Id, DayOfWeek.Monday, 9 * 60, 12 * 60, 900m)
        ]);

        var quote = PriceCalculator.Calculate(
            Utc(2026, 1, 5, 6, 0),
            Utc(2026, 1, 5, 6, 0).AddMinutes(durationMinutes),
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"),
            plan);

        Assert.Equal(expectedTotal, quote.Total);
    }

    /// <summary>Применяет правила разных дней после разбиения интервала по локальной полуночи.</summary>
    [Fact]
    public void SplitsAtLocalMidnightAndUsesEachDaysRate()
    {
        var category = new TariffCategory(Guid.NewGuid(), "База", 0);
        var plan = new TariffPlan(1, "RUB", [category],
        [
            new TariffRule(category.Id, DayOfWeek.Monday, 0, 1440, 600m),
            new TariffRule(category.Id, DayOfWeek.Tuesday, 0, 1440, 1200m)
        ]);

        var quote = PriceCalculator.Calculate(
            Utc(2026, 1, 5, 20, 0),
            Utc(2026, 1, 5, 22, 0),
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"),
            plan);

        Assert.Equal(1800m, quote.Total);
        Assert.Equal(2, quote.Segments.Count);
    }

    /// <summary>Считает повторяющийся час при осеннем переходе по фактически прошедшим UTC-минутах.</summary>
    [Fact]
    public void CountsRepeatedDaylightSavingHourByElapsedUtcTime()
    {
        var category = new TariffCategory(Guid.NewGuid(), "База", 0);
        var plan = new TariffPlan(2, "RUB", [category],
        [new TariffRule(category.Id, DayOfWeek.Sunday, 0, 180, 1200m)]);
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var startUtc = new DateTimeOffset(2026, 11, 1, 0, 30, 0, TimeSpan.FromHours(-4)).ToUniversalTime();
        var endUtc = new DateTimeOffset(2026, 11, 1, 2, 30, 0, TimeSpan.FromHours(-5)).ToUniversalTime();

        var quote = PriceCalculator.Calculate(startUtc, endUtc, timeZone, plan);

        Assert.Equal(180m, quote.DurationMinutes);
        Assert.Equal(3600m, quote.Total);
    }

    /// <summary>Отклоняет покрытый не полностью тарифом интервал вместо бесплатного расчёта.</summary>
    [Fact]
    public void RejectsUncoveredTariffTime()
    {
        var category = new TariffCategory(Guid.NewGuid(), "База", 0);
        var plan = new TariffPlan(1, "RUB", [category],
        [new TariffRule(category.Id, DayOfWeek.Monday, 9 * 60, 10 * 60, 600m)]);

        var exception = Assert.Throws<PricingValidationException>(() => PriceCalculator.Calculate(
            Utc(2026, 1, 5, 6, 0),
            Utc(2026, 1, 5, 8, 0),
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"),
            plan));

        Assert.Equal("pricing.coverageMissing", exception.Code);
    }

    /// <summary>Отклоняет пересекающиеся временные правила одной категории и дня недели.</summary>
    [Fact]
    public void RejectsOverlappingRulesInCategoryAndDay()
    {
        var category = new TariffCategory(Guid.NewGuid(), "База", 0);
        var plan = new TariffPlan(1, "RUB", [category],
        [
            new TariffRule(category.Id, DayOfWeek.Monday, 9 * 60, 11 * 60, 600m),
            new TariffRule(category.Id, DayOfWeek.Monday, 10 * 60, 12 * 60, 900m)
        ]);

        var exception = Assert.Throws<PricingValidationException>(() => PriceCalculator.Calculate(
            Utc(2026, 1, 5, 6, 0),
            Utc(2026, 1, 5, 8, 0),
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"),
            plan));

        Assert.Equal("pricing.rulesOverlap", exception.Code);
    }

    /// <summary>Отклоняет ставки с точностью, которую не может сохранить поле RUB decimal(12,2).</summary>
    [Fact]
    public void RejectsHourlyRateWithMoreThanTwoFractionalDigits()
    {
        var category = new TariffCategory(Guid.NewGuid(), "База", 0);
        var plan = new TariffPlan(1, "RUB", [category],
        [new TariffRule(category.Id, DayOfWeek.Monday, 9 * 60, 10 * 60, 600.001m)]);

        var exception = Assert.Throws<PricingValidationException>(() => PriceCalculator.Calculate(
            Utc(2026, 1, 5, 6, 0),
            Utc(2026, 1, 5, 7, 0),
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"),
            plan));

        Assert.Equal("pricing.rulesInvalid", exception.Code);
    }

    /// <summary>Округляет только итоговую сумму до копеек по правилу AwayFromZero.</summary>
    [Fact]
    public void RoundsFinalTotalAwayFromZeroOnce()
    {
        var category = new TariffCategory(Guid.NewGuid(), "База", 0);
        var plan = new TariffPlan(1, "RUB", [category],
        [new TariffRule(category.Id, DayOfWeek.Monday, 9 * 60, 10 * 60, 0.30m)]);

        var quote = PriceCalculator.Calculate(
            Utc(2026, 1, 5, 6, 0),
            Utc(2026, 1, 5, 6, 1),
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"),
            plan);

        Assert.Equal(0.01m, quote.Total);
    }

    /// <summary>Создаёт тарифную сетку для кратких сценариев расчёта.</summary>
    /// <param name="categories">Категории длительности.</param>
    /// <param name="rules">Ставки по интервалам.</param>
    /// <returns>Сетка с версией 1 и валютой RUB.</returns>
    private static TariffPlan CreatePlan(IReadOnlyList<TariffCategory> categories, IReadOnlyList<TariffRule> rules)
    {
        return new TariffPlan(1, "RUB", categories, rules);
    }

    /// <summary>Создаёт UTC-момент с указанными числовыми компонентами.</summary>
    /// <param name="year">Год.</param>
    /// <param name="month">Месяц.</param>
    /// <param name="day">День месяца.</param>
    /// <param name="hour">Час суток.</param>
    /// <param name="minute">Минута часа.</param>
    /// <returns>Момент времени с нулевым смещением.</returns>
    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute)
    {
        return new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero);
    }
}