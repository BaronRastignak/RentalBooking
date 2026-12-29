namespace RentalBooking.Core.Businesses;

/// <summary>Описывает интервал работы зала в один день недели.</summary>
/// <param name="Day">День, к которому относится интервал.</param>
/// <param name="OpensAt">Местное время открытия или <see langword="null"/>, если зал закрыт.</param>
/// <param name="ClosesAt">Местное время закрытия или <see langword="null"/>, если зал закрыт.</param>
public sealed record DailyWorkingHours(DayOfWeek Day, TimeOnly? OpensAt, TimeOnly? ClosesAt)
{
    /// <summary>Показывает закрыт ли зал в этот день.</summary>
    public bool IsClosed => OpensAt is null && ClosesAt is null;

    /// <summary>Проверяет, что интервал либо полностью закрыт, либо имеет строго возрастающие границы.</summary>
    /// <exception cref="DomainValidationException">Указана только одна граница или время открытия не предшествует времени закрытия.</exception>
    public void Validate()
    {
        if ((OpensAt is null) != (ClosesAt is null))
        {
            throw new DomainValidationException("schedule.incomplete");
        }

        var closesAtMidnight = OpensAt is not null && ClosesAt == TimeOnly.MinValue && OpensAt.Value > TimeOnly.MinValue;
        if (OpensAt is not null && OpensAt.Value >= ClosesAt!.Value && !closesAtMidnight)
        {
            throw new DomainValidationException("schedule.invalidInterval");
        }
    }
}

/// <summary>Представляет проверенное расписание с одной упорядоченной записью для каждого дня недели.</summary>
public sealed class WeeklySchedule
{
    /// <summary>Создаёт расписание из уже проверенных записей по дням.</summary>
    /// <param name="days">Проверенные записи, упорядоченные по дням недели.</param>
    private WeeklySchedule(IReadOnlyList<DailyWorkingHours> days)
    {
        Days = days;
    }

    /// <summary>Возвращает семь записей в порядке <see cref="DayOfWeek"/>.</summary>
    public IReadOnlyList<DailyWorkingHours> Days { get; }

    /// <summary>Проверяет и упорядочивает записи для всех семи дней.</summary>
    /// <param name="days">Записи для проверки.</param>
    /// <returns>Расписание с одной записью на каждый день в предсказуемом порядке.</returns>
    /// <exception cref="ArgumentNullException">Последовательность записей равна <see langword="null"/>.</exception>
    /// <exception cref="DomainValidationException">Последовательность не содержит одну и только одну допустимую запись для каждого дня недели.</exception>
    public static WeeklySchedule Create(IEnumerable<DailyWorkingHours> days)
    {
        ArgumentNullException.ThrowIfNull(days);

        DailyWorkingHours[] entries = [.. days];
        if (entries.Length != 7 || entries.Any(day => !Enum.IsDefined(day.Day)) ||
            entries.Select(day => day.Day).Distinct().Count() != 7)
        {
            throw new DomainValidationException("schedule.requiresSevenDays");
        }

        foreach (var entry in entries)
        {
            entry.Validate();
        }

        return new WeeklySchedule([.. entries.OrderBy(day => (int) day.Day)]);
    }

    /// <summary>Возвращает расписание, в котором зал закрыт все семь дней.</summary>
    public static WeeklySchedule Closed { get; } = Create(
        Enum.GetValues<DayOfWeek>().Select(day => new DailyWorkingHours(day, null, null)));
}