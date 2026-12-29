namespace RentalBooking.Core.Pricing;

/// <summary>Описывает категорию тарифа, выбираемую по полной длительности бронирования.</summary>
/// <param name="Id">Идентификатор категории.</param>
/// <param name="Name">Название категории для администратора.</param>
/// <param name="MinimumDurationMinutes">Минимальная длительность в фактически прошедших минутах.</param>
public sealed record TariffCategory(Guid Id, string Name, int MinimumDurationMinutes);

/// <summary>Описывает часовую ставку категории для части конкретного дня недели.</summary>
/// <param name="CategoryId">Идентификатор тарифной категории.</param>
/// <param name="Day">Локальный день недели в часовом поясе компании.</param>
/// <param name="StartMinute">Начало интервала в минутах от локальной полуночи.</param>
/// <param name="EndMinute">Конец интервала от 1 до 1440 минут (24 часа). Не включается в интервал.</param>
/// <param name="HourlyRate">Стоимость часа в валюте компании.</param>
public sealed record TariffRule(Guid CategoryId, DayOfWeek Day, int StartMinute, int EndMinute, decimal HourlyRate);

/// <summary>Содержит версионированные категории и ставки зала.</summary>
/// <param name="Version">Монотонно возрастающая версия тарифов зала.</param>
/// <param name="Currency">Код валюты тарифа.</param>
/// <param name="Categories">Категории по минимальной длительности.</param>
/// <param name="Rules">Часовые ставки по дням и локальным интервалам.</param>
public sealed record TariffPlan(
    long Version,
    string Currency,
    IReadOnlyList<TariffCategory> Categories,
    IReadOnlyList<TariffRule> Rules);

/// <summary>Содержит рассчитанную сумму и локальные сегменты предложения.</summary>
/// <param name="Total">Итоговая сумма, округлённая до копеек один раз.</param>
/// <param name="Currency">Код валюты предложения.</param>
/// <param name="TariffVersion">Версия тарифов, использованная расчётом.</param>
/// <param name="DurationMinutes">Фактически прошедшая длительность в минутах.</param>
/// <param name="Segments">Сегменты ставки до округления общей суммы.</param>
public sealed record PriceQuote(
    decimal Total,
    string Currency,
    long TariffVersion,
    decimal DurationMinutes,
    IReadOnlyList<PriceSegment> Segments);

/// <summary>Хранит тариф и сумму одного непрерывного UTC-сегмента предложения.</summary>
/// <param name="StartUtc">Начало сегмента включительно.</param>
/// <param name="EndUtc">Конец сегмента исключительно.</param>
/// <param name="CategoryId">Выбранная по полной длительности категория.</param>
/// <param name="Day">Локальный день сегмента.</param>
/// <param name="HourlyRate">Часовая ставка для сегмента.</param>
/// <param name="Amount">Неокруглённая стоимость сегмента.</param>
public sealed record PriceSegment(
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    Guid CategoryId,
    DayOfWeek Day,
    decimal HourlyRate,
    decimal Amount);

/// <summary>Представляет ошибку в тарифной сетке или невозможность покрыть ей интервал.</summary>
/// <param name="code">Стабильный код причины для локализации.</param>
public sealed class PricingValidationException(string code) : Exception(code)
{
    /// <summary>Возвращает стабильный код причины ошибки.</summary>
    public string Code { get; } = code;
}

/// <summary>Вычисляет предложение по полной UTC-длительности и локальным тарифам компании.</summary>
public static class PriceCalculator
{
    private const long TicksPerMinute = TimeSpan.TicksPerMinute;

    /// <summary>Рассчитывает детализированную сумму в часовом поясе компании.</summary>
    /// <param name="startUtc">Начало бронирования.</param>
    /// <param name="endUtc">Исключительный конец бронирования.</param>
    /// <param name="timeZone">Часовой пояс компании.</param>
    /// <param name="plan">Актуальный набор тарифов зала.</param>
    /// <returns>Предложение с детализацией каждого интервала ставки.</returns>
    /// <exception cref="PricingValidationException">Интервал некорректен, тарифы неоднозначны или не покрывают время.</exception>
    public static PriceQuote Calculate(
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        TimeZoneInfo timeZone,
        TariffPlan plan)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        ArgumentNullException.ThrowIfNull(plan);
        ValidatePlan(plan);

        var startTicks = startUtc.ToUniversalTime().UtcDateTime.Ticks;
        var endTicks = endUtc.ToUniversalTime().UtcDateTime.Ticks;
        if (endTicks <= startTicks || (endTicks - startTicks) % TicksPerMinute != 0)
        {
            throw new PricingValidationException("pricing.intervalInvalid");
        }

        var durationMinutes = (decimal)(endTicks - startTicks) / TicksPerMinute;
        var category = plan.Categories
            .Where(item => item.MinimumDurationMinutes <= durationMinutes)
            .MaxBy(item => item.MinimumDurationMinutes)
            ?? throw new PricingValidationException("pricing.baseCategoryRequired");

        var start = new DateTimeOffset(startTicks, TimeSpan.Zero);
        var end = new DateTimeOffset(endTicks, TimeSpan.Zero);
        SortedSet<long> boundaries = [startTicks, endTicks];
        AddLocalBoundaries(boundaries, start, end, timeZone, plan.Rules, category.Id);
        AddOffsetTransitions(boundaries, start, end, timeZone);

        var points = boundaries.ToArray();
        List<PriceSegment> segments = [];
        var unroundedTotal = 0m;
        for (var index = 0; index < points.Length - 1; index++)
        {
            var segmentStart = new DateTimeOffset(points[index], TimeSpan.Zero);
            var segmentEnd = new DateTimeOffset(points[index + 1], TimeSpan.Zero);
            var midpoint = new DateTimeOffset(points[index] + (points[index + 1] - points[index]) / 2, TimeSpan.Zero);
            var localMidpoint = TimeZoneInfo.ConvertTime(midpoint, timeZone);
            var localMinuteTicks = localMidpoint.TimeOfDay.Ticks;
            TariffRule[] matchingRules =
            [
                .. plan.Rules.Where(rule =>
                    rule.CategoryId == category.Id &&
                    rule.Day == localMidpoint.DayOfWeek &&
                    localMinuteTicks >= rule.StartMinute * TicksPerMinute &&
                    localMinuteTicks < rule.EndMinute * TicksPerMinute)
            ];

            if (matchingRules.Length != 1)
            {
                throw new PricingValidationException("pricing.coverageMissing");
            }

            var rate = matchingRules[0].HourlyRate;
            var segmentMinutes = (decimal)(points[index + 1] - points[index]) / TicksPerMinute;
            var amount = rate * segmentMinutes / 60m;
            segments.Add(new PriceSegment(
                segmentStart,
                segmentEnd,
                category.Id,
                localMidpoint.DayOfWeek,
                rate,
                amount));
            unroundedTotal += amount;
        }

        return new PriceQuote(
            decimal.Round(unroundedTotal, 2, MidpointRounding.AwayFromZero),
            plan.Currency,
            plan.Version,
            durationMinutes,
            segments);
    }

    /// <summary>Проверяет обязательную базовую категорию и непересечение правил одной категории.</summary>
    /// <param name="plan">План тарифов для проверки.</param>
    /// <exception cref="PricingValidationException">Категории или интервалы некорректны либо пересекаются.</exception>
    public static void ValidatePlan(TariffPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Version < 0 || plan.Currency != "RUB")
        {
            throw new PricingValidationException("pricing.planInvalid");
        }

        if (plan.Categories.Count == 0 || plan.Categories.All(category => category.MinimumDurationMinutes != 0))
        {
            throw new PricingValidationException("pricing.baseCategoryRequired");
        }

        if (plan.Categories.Any(category => category.Id == Guid.Empty ||
                                            string.IsNullOrWhiteSpace(category.Name) ||
                                            category.Name.Length > 80 || category.MinimumDurationMinutes < 0) ||
            plan.Categories.Select(category => category.Id).Distinct().Count() != plan.Categories.Count ||
            plan.Categories.Select(category => category.MinimumDurationMinutes).Distinct().Count() != plan.Categories.Count)
        {
            throw new PricingValidationException("pricing.categoriesInvalid");
        }

        HashSet<Guid> categoryIds = plan.Categories.Select(category => category.Id).ToHashSet();
        if (plan.Rules.Any(rule => !categoryIds.Contains(rule.CategoryId) ||
                                   !Enum.IsDefined(rule.Day) ||
                                   rule.StartMinute is < 0 or >= 1440 ||
                                   rule.EndMinute is <= 0 or > 1440 ||
                                   rule.StartMinute >= rule.EndMinute ||
                                   rule.HourlyRate is < 0m or > 9_999_999_999.99m ||
                                   decimal.Round(rule.HourlyRate, 2, MidpointRounding.AwayFromZero) != rule.HourlyRate))
        {
            throw new PricingValidationException("pricing.rulesInvalid");
        }

        foreach (var group in plan.Rules.GroupBy(rule => new { rule.CategoryId, rule.Day }))
        {
            TariffRule[] ordered = [.. group.OrderBy(rule => rule.StartMinute)];
            var lastEndMinute = ordered[0].EndMinute;
            for (var index = 1; index < ordered.Length; index++)
            {
                if (ordered[index].StartMinute < lastEndMinute)
                {
                    throw new PricingValidationException("pricing.rulesOverlap");
                }

                lastEndMinute = Math.Max(lastEndMinute, ordered[index].EndMinute);
            }
        }
    }

    /// <summary>Добавляет UTC-границы локальных суток и ставок с учётом неоднозначных локальных моментов.</summary>
    /// <param name="boundaries">Упорядоченный набор текущих границ сегментов.</param>
    /// <param name="start">Начало предложения.</param>
    /// <param name="end">Конец предложения.</param>
    /// <param name="timeZone">Часовой пояс компании.</param>
    /// <param name="rules">Ставки тарифного плана.</param>
    /// <param name="categoryId">Категория, выбранная по длительности всего бронирования.</param>
    private static void AddLocalBoundaries(
        SortedSet<long> boundaries,
        DateTimeOffset start,
        DateTimeOffset end,
        TimeZoneInfo timeZone,
        IReadOnlyList<TariffRule> rules,
        Guid categoryId)
    {
        var localStart = TimeZoneInfo.ConvertTime(start, timeZone);
        var localLast = TimeZoneInfo.ConvertTime(end.AddTicks(-1), timeZone);
        var date = DateOnly.FromDateTime(localStart.DateTime);
        var lastDate = DateOnly.FromDateTime(localLast.DateTime);
        while (date <= lastDate)
        {
            AddLocalBoundary(boundaries, date, 0, start, end, timeZone);
            foreach (var rule in rules.Where(rule => rule.CategoryId == categoryId && rule.Day == date.DayOfWeek))
            {
                AddLocalBoundary(boundaries, date, rule.StartMinute, start, end, timeZone);
                AddLocalBoundary(boundaries, date, rule.EndMinute, start, end, timeZone);
            }

            date = date.AddDays(1);
        }
    }

    /// <summary>Добавляет подходящие UTC-моменты одной локальной минутной границы.</summary>
    /// <param name="boundaries">Упорядоченный набор текущих границ сегментов.</param>
    /// <param name="date">Локальная дата границы.</param>
    /// <param name="minute">Количество минут от локальной полуночи.</param>
    /// <param name="start">Начало предложения.</param>
    /// <param name="end">Исключительный конец предложения.</param>
    /// <param name="timeZone">Часовой пояс компании.</param>
    private static void AddLocalBoundary(
        SortedSet<long> boundaries,
        DateOnly date,
        int minute,
        DateTimeOffset start,
        DateTimeOffset end,
        TimeZoneInfo timeZone)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue).AddMinutes(minute), DateTimeKind.Unspecified);
        if (timeZone.IsInvalidTime(local))
        {
            return;
        }

        TimeSpan[] offsets = timeZone.IsAmbiguousTime(local)
            ? timeZone.GetAmbiguousTimeOffsets(local)
            : [timeZone.GetUtcOffset(local)];
        foreach (var offset in offsets)
        {
            var utcTicks = new DateTimeOffset(local, offset).UtcDateTime.Ticks;
            if (utcTicks > start.UtcDateTime.Ticks && utcTicks < end.UtcDateTime.Ticks)
            {
                boundaries.Add(utcTicks);
            }
        }
    }

    /// <summary>Находит смещения UTC, меняющиеся внутри бронирования, с точностью до одного системного tick.</summary>
    /// <param name="boundaries">Упорядоченный набор текущих границ сегментов.</param>
    /// <param name="start">Начало предложения.</param>
    /// <param name="end">Исключительный конец предложения.</param>
    /// <param name="timeZone">Часовой пояс компании.</param>
    private static void AddOffsetTransitions(
        SortedSet<long> boundaries,
        DateTimeOffset start,
        DateTimeOffset end,
        TimeZoneInfo timeZone)
    {
        var left = start.UtcDateTime;
        while (left < end.UtcDateTime)
        {
            var right = left.AddHours(1);
            if (right > end.UtcDateTime)
            {
                right = end.UtcDateTime;
            }

            var leftOffset = timeZone.GetUtcOffset(left);
            if (leftOffset != timeZone.GetUtcOffset(right))
            {
                var lowTicks = left.Ticks;
                var highTicks = right.Ticks;
                while (highTicks - lowTicks > 1)
                {
                    var middleTicks = lowTicks + (highTicks - lowTicks) / 2;
                    var middleUtc = new DateTime(middleTicks, DateTimeKind.Utc);
                    if (timeZone.GetUtcOffset(middleUtc) == leftOffset)
                    {
                        lowTicks = middleTicks;
                    }
                    else
                    {
                        highTicks = middleTicks;
                    }
                }

                if (highTicks > start.UtcDateTime.Ticks && highTicks < end.UtcDateTime.Ticks)
                {
                    boundaries.Add(highTicks);
                }
            }

            left = right;
        }
    }
}