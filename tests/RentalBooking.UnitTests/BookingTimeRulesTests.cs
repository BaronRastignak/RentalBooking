using RentalBooking.Core;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Businesses;

namespace RentalBooking.UnitTests;

/// <summary>Проверяет преобразование локального времени брони и покрытие расписанием.</summary>
public sealed class BookingTimeRulesTests
{
    /// <summary>Преобразует обычный локальный интервал компании в UTC.</summary>
    [Fact]
    public void ResolveRangeConvertsLocalBusinessTimeToUtc()
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");
        var (startUtc, endUtc) = BookingTimeRules.ResolveRange(
            Local(2026, 1, 5, 9, 0),
            Local(2026, 1, 5, 10, 0),
            null,
            null,
            timeZone);

        Assert.Equal(new DateTimeOffset(2026, 1, 5, 6, 0, 0, TimeSpan.Zero), startUtc);
        Assert.Equal(new DateTimeOffset(2026, 1, 5, 7, 0, 0, TimeSpan.Zero), endUtc);
    }

    /// <summary>Отклоняет несуществующее локальное время при весеннем переходе часов.</summary>
    [Fact]
    public void ResolveRangeRejectsNonexistentLocalTime()
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

        var exception = Assert.Throws<DomainValidationException>(() => BookingTimeRules.ResolveRange(
            Local(2026, 3, 8, 2, 30),
            Local(2026, 3, 8, 3, 30),
            null,
            null,
            timeZone));

        Assert.Equal("booking.localTimeInvalid", exception.Code);
    }

    /// <summary>Требует выбрать одно из допустимых смещений при осеннем повторе локального времени.</summary>
    [Fact]
    public void ResolveRangeRequiresExplicitOffsetForAmbiguousLocalTime()
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

        var exception = Assert.Throws<DomainValidationException>(() => BookingTimeRules.ResolveRange(
            Local(2026, 11, 1, 1, 30),
            Local(2026, 11, 1, 2, 30),
            null,
            null,
            timeZone));

        Assert.Equal("booking.timeOffsetRequired", exception.Code);
    }

    /// <summary>Поддерживает интервал внутри повторяющегося часа при явно выбранных смещениях.</summary>
    [Fact]
    public void ResolveRangeUsesSelectedOffsetsAcrossRepeatedHour()
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var (startUtc, endUtc) = BookingTimeRules.ResolveRange(
            Local(2026, 11, 1, 1, 30),
            Local(2026, 11, 1, 1, 30),
            TimeSpan.FromHours(-4),
            TimeSpan.FromHours(-5),
            timeZone);

        Assert.Equal(TimeSpan.FromHours(1), endUtc - startUtc);
    }

    /// <summary>Отклоняет локальные значения с точностью выше одной минуты.</summary>
    [Fact]
    public void ResolveRangeRequiresMinutePrecision()
    {
        var exception = Assert.Throws<DomainValidationException>(() => BookingTimeRules.ResolveRange(
            new DateTime(2026, 1, 5, 9, 0, 1, DateTimeKind.Unspecified),
            Local(2026, 1, 5, 10, 0),
            null,
            null,
            TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow")));

        Assert.Equal("booking.minutePrecisionRequired", exception.Code);
    }

    /// <summary>Требует, чтобы все затронутые дни покрывали интервалы работы, включая переход через полночь.</summary>
    [Fact]
    public void ScheduleCoverageChecksEachDayAcrossMidnight()
    {
        var days = Enum.GetValues<DayOfWeek>().Select(day => new DailyWorkingHours(day, null, null)).ToArray();
        days[(int) DayOfWeek.Monday] = new DailyWorkingHours(
            DayOfWeek.Monday,
            new TimeOnly(22, 0),
            TimeOnly.MinValue);
        days[(int) DayOfWeek.Tuesday] = new DailyWorkingHours(
            DayOfWeek.Tuesday,
            TimeOnly.MinValue,
            new TimeOnly(2, 0));
        var schedule = WeeklySchedule.Create(days);

        Assert.True(BookingTimeRules.IsWithinSchedule(
            Local(2026, 1, 5, 23, 0),
            Local(2026, 1, 6, 1, 0),
            schedule));
        Assert.False(BookingTimeRules.IsWithinSchedule(
            Local(2026, 1, 5, 23, 0),
            Local(2026, 1, 6, 3, 0),
            schedule));
    }

    /// <summary>Создаёт значение локальной даты и времени без часового пояса.</summary>
    /// <param name="year">Год.</param>
    /// <param name="month">Месяц.</param>
    /// <param name="day">День месяца.</param>
    /// <param name="hour">Час суток.</param>
    /// <param name="minute">Минута часа.</param>
    /// <returns>Дата и время с неопределённым <see cref="DateTime.Kind"/>.</returns>
    private static DateTime Local(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
}