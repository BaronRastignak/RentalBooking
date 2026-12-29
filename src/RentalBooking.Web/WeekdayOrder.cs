namespace RentalBooking.Web;

/// <summary>Предоставляет общий календарный порядок дней недели с понедельника по воскресенье.</summary>
internal static class WeekdayOrder
{
    /// <summary>Возвращает нулевой ключ понедельника и возрастающие ключи до воскресенья.</summary>
    /// <param name="day">День недели .NET.</param>
    /// <returns>Позиция дня недели от 0 до 6.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Указано значение, не являющееся днём недели.</exception>
    internal static int GetSortKey(DayOfWeek day)
    {
        return day switch
        {
            DayOfWeek.Monday => 0,
            DayOfWeek.Tuesday => 1,
            DayOfWeek.Wednesday => 2,
            DayOfWeek.Thursday => 3,
            DayOfWeek.Friday => 4,
            DayOfWeek.Saturday => 5,
            DayOfWeek.Sunday => 6,
            _ => throw new ArgumentOutOfRangeException(nameof(day), day, "Value must be a day of the week.")
        };
    }
}