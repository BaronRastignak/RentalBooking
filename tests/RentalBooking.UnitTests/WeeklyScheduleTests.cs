using System.Globalization;
using RentalBooking.Core;
using RentalBooking.Core.Businesses;

namespace RentalBooking.UnitTests;

/// <summary>Проверяет инварианты, обеспечиваемые при создании недельного расписания зала.</summary>
public sealed class WeeklyScheduleTests
{
    /// <summary>Требует допустимую запись для каждого дня и строго возрастающие интервалы работы.</summary>
    [Fact]
    public void WeeklyScheduleRequiresSevenValidDaysAndStrictIntervals()
    {
        DailyWorkingHours[] weekdays =
        [
            .. Enum.GetValues<DayOfWeek>()
                .Select(day => new DailyWorkingHours(day,
                    TimeOnly.Parse("09:00", CultureInfo.InvariantCulture),
                    TimeOnly.Parse("18:00", CultureInfo.InvariantCulture)))
        ];

        var schedule = WeeklySchedule.Create(weekdays);
        Assert.Equal(7, schedule.Days.Count);
        Assert.Equal(Enum.GetValues<DayOfWeek>(), schedule.Days.Select(day => day.Day));

        Assert.Throws<DomainValidationException>(() => WeeklySchedule.Create(weekdays[..^1]));
        Assert.Throws<DomainValidationException>(() => WeeklySchedule.Create(
            weekdays.Select(day => day with { OpensAt = TimeOnly.Parse("18:00", CultureInfo.InvariantCulture) })));
        Assert.Throws<DomainValidationException>(() => WeeklySchedule.Create(
            weekdays.Select(day => day with { ClosesAt = null })));
    }
}
