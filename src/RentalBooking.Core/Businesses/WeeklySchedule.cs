namespace RentalBooking.Core.Businesses;

public sealed record DailyWorkingHours(DayOfWeek Day, TimeOnly? OpensAt, TimeOnly? ClosesAt)
{
    public bool IsClosed => OpensAt is null && ClosesAt is null;

    public void Validate()
    {
        if ((OpensAt is null) != (ClosesAt is null))
        {
            throw new DomainValidationException("schedule.incomplete");
        }

        if (OpensAt is not null && OpensAt.Value >= ClosesAt!.Value)
        {
            throw new DomainValidationException("schedule.invalidInterval");
        }
    }
}

public sealed class WeeklySchedule
{
    private WeeklySchedule(IReadOnlyList<DailyWorkingHours> days)
    {
        Days = days;
    }

    public IReadOnlyList<DailyWorkingHours> Days { get; }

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

    public static WeeklySchedule Closed { get; } = Create(
        Enum.GetValues<DayOfWeek>().Select(day => new DailyWorkingHours(day, null, null)));
}