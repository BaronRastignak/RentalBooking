using RentalBooking.Core.Businesses;
using RentalBooking.Core.Pricing;

namespace RentalBooking.Core.Bookings;

/// <summary>Определяет состояние бронирования, влияющее на занятость интервала.</summary>
public enum BookingStatus
{
    /// <summary>Ожидает подтверждения и занимает интервал.</summary>
    Pending,

    /// <summary>Подтверждено и занимает интервал.</summary>
    Confirmed,

    /// <summary>Окончательно отменено и не занимает интервал.</summary>
    Cancelled
}

/// <summary>Содержит данные бронирования для календаря администратора.</summary>
/// <param name="Id">Идентификатор бронирования.</param>
/// <param name="RoomId">Идентификатор зала.</param>
/// <param name="RoomName">Название зала на момент чтения календаря.</param>
/// <param name="ClientName">Имя клиента, указанное администратором.</param>
/// <param name="StartUtc">Начало интервала в UTC.</param>
/// <param name="EndUtc">Исключительная правая граница интервала в UTC.</param>
/// <param name="Status">Текущий статус бронирования.</param>
/// <param name="Version">Версия для оптимистичной защиты изменений.</param>
/// <param name="TotalPrice">
/// Сохранённое значение подтверждённой стоимости или <see langword="null"/> для брони предыдущей версии без цены.
/// </param>
/// <param name="PriceCurrency">Валюта стоимости брони или <see langword="null"/> для брони предыдущей версии.</param>
public sealed record BookingCalendarItem(
    Guid Id,
    Guid RoomId,
    string RoomName,
    string ClientName,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    BookingStatus Status,
    long Version,
    decimal? TotalPrice = null,
    string? PriceCurrency = null);

/// <summary>Описывает команду создания бронирования администратором.</summary>
/// <param name="BusinessId">Идентификатор компании, доступ к которой проверяет сервер.</param>
/// <param name="RoomId">Идентификатор зала.</param>
/// <param name="ClientName">Имя клиента для отображения в календаре.</param>
/// <param name="LocalStart">Локальное начало аренды в часовом поясе компании без заданного <see cref="DateTime.Kind"/>.</param>
/// <param name="LocalEnd">Локальный конец аренды в часовом поясе компании без заданного <see cref="DateTime.Kind"/>.</param>
/// <param name="StartUtcOffset">Выбранное UTC-смещение начала для неоднозначного локального времени.</param>
/// <param name="EndUtcOffset">Выбранное UTC-смещение конца для неоднозначного локального времени.</param>
/// <param name="IdempotencyKey">Ключ повторного запроса создания.</param>
/// <param name="ExpectedTariffVersion">Версия показанного и подтверждённого предложения.</param>
public sealed record CreateBookingCommand(
    Guid BusinessId,
    Guid RoomId,
    string ClientName,
    DateTime LocalStart,
    DateTime LocalEnd,
    TimeSpan? StartUtcOffset,
    TimeSpan? EndUtcOffset,
    string IdempotencyKey,
    long? ExpectedTariffVersion = null);

/// <summary>Описывает команду переноса бронирования администратором.</summary>
/// <param name="BusinessId">Идентификатор компании, доступ к которой проверяет сервер.</param>
/// <param name="BookingId">Идентификатор изменяемого бронирования.</param>
/// <param name="RoomId">Идентификатор целевого зала.</param>
/// <param name="LocalStart">Новое локальное начало аренды в часовом поясе компании.</param>
/// <param name="LocalEnd">Новый локальный конец аренды в часовом поясе компании.</param>
/// <param name="StartUtcOffset">Выбранное UTC-смещение начала для неоднозначного локального времени.</param>
/// <param name="EndUtcOffset">Выбранное UTC-смещение конца для неоднозначного локального времени.</param>
/// <param name="ExpectedVersion">Версия, которую администратор видел перед переносом.</param>
/// <param name="ExpectedTariffVersion">Версия показанного и подтверждённого предложения.</param>
public sealed record MoveBookingCommand(
    Guid BusinessId,
    Guid BookingId,
    Guid RoomId,
    DateTime LocalStart,
    DateTime LocalEnd,
    TimeSpan? StartUtcOffset,
    TimeSpan? EndUtcOffset,
    long ExpectedVersion,
    long? ExpectedTariffVersion = null);

/// <summary>Описывает команду окончательной отмены бронирования.</summary>
/// <param name="BusinessId">Идентификатор компании, доступ к которой проверяет сервер.</param>
/// <param name="BookingId">Идентификатор отменяемого бронирования.</param>
/// <param name="ExpectedVersion">Версия, которую администратор видел перед отменой.</param>
public sealed record CancelBookingCommand(Guid BusinessId, Guid BookingId, long ExpectedVersion);

/// <summary>Содержит операции хранения календаря с обязательной проверкой прав администратора.</summary>
public interface IBookingStore
{
    /// <summary>Возвращает бронирования компании в заданном локальном диапазоне дат.</summary>
    /// <param name="userId">Идентификатор аутентифицированного пользователя из доверенного контекста.</param>
    /// <param name="businessId">Идентификатор компании для серверной проверки членства.</param>
    /// <param name="fromDate">Первая локальная дата диапазона включительно.</param>
    /// <param name="toDateExclusive">Последняя локальная дата диапазона исключительно.</param>
    /// <param name="roomIds">Идентификаторы залов для фильтра или <see langword="null"/> для всех.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Бронирования, пересекающие видимый диапазон календаря.</returns>
    Task<IReadOnlyList<BookingCalendarItem>> GetCalendarForAdministratorAsync(
        Guid userId,
        Guid businessId,
        DateOnly fromDate,
        DateOnly toDateExclusive,
        IReadOnlyCollection<Guid>? roomIds,
        CancellationToken cancellationToken);

    /// <summary>Создаёт бронирование после проверки прав, расписания и конкурентных ограничений.</summary>
    /// <param name="userId">Идентификатор аутентифицированного администратора.</param>
    /// <param name="command">Данные бронирования, не содержащие доверенную идентичность пользователя.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Созданное бронирование или сохранённый результат идемпотентного повтора.</returns>
    Task<BookingCalendarItem> CreateForAdministratorAsync(
        Guid userId,
        CreateBookingCommand command,
        CancellationToken cancellationToken);

    /// <summary>Переносит бронирование атомарно и проверяет его версию.</summary>
    /// <param name="userId">Идентификатор аутентифицированного администратора.</param>
    /// <param name="command">Данные переноса и ожидаемая версия.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Обновлённое бронирование.</returns>
    Task<BookingCalendarItem> MoveForAdministratorAsync(
        Guid userId,
        MoveBookingCommand command,
        CancellationToken cancellationToken);

    /// <summary>Окончательно отменяет бронирование и освобождает его интервал.</summary>
    /// <param name="userId">Идентификатор аутентифицированного администратора.</param>
    /// <param name="command">Данные отмены и ожидаемая версия.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Завершённая операция отмены.</returns>
    Task CancelForAdministratorAsync(
        Guid userId,
        CancelBookingCommand command,
        CancellationToken cancellationToken);
}

/// <summary>Преобразует локальные значения времени компании в интервалы UTC и проверяет расписание.</summary>
public static class BookingTimeRules
{
    /// <summary>Преобразует локальные границы в UTC, требуя смещение для неоднозначных значений.</summary>
    /// <param name="localStart">Локальное начало без часового пояса.</param>
    /// <param name="localEnd">Локальный конец без часового пояса.</param>
    /// <param name="startUtcOffset">Выбранное смещение начала относительно UTC, если оно неоднозначно.</param>
    /// <param name="endUtcOffset">Выбранное смещение конца относительно UTC, если оно неоднозначно.</param>
    /// <param name="timeZone">Часовой пояс компании.</param>
    /// <returns>Интервал UTC с исключительной правой границей.</returns>
    /// <exception cref="DomainValidationException">Время отсутствует, неоднозначно без выбора смещения или задано не с точностью до минуты.</exception>
    public static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) ResolveRange(
        DateTime localStart,
        DateTime localEnd,
        TimeSpan? startUtcOffset,
        TimeSpan? endUtcOffset,
        TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        ValidateLocalMinute(localStart);
        ValidateLocalMinute(localEnd);

        var startUtc = ResolveEndpoint(localStart, startUtcOffset, timeZone);
        var endUtc = ResolveEndpoint(localEnd, endUtcOffset, timeZone);
        if (endUtc <= startUtc)
        {
            throw new DomainValidationException("booking.invalidInterval");
        }

        return (startUtc, endUtc);
    }

    /// <summary>Проверяет, что весь локальный интервал помещается в недельное расписание.</summary>
    /// <param name="localStart">Локальное начало интервала.</param>
    /// <param name="localEnd">Локальный конец интервала.</param>
    /// <param name="schedule">Проверенное недельное расписание зала.</param>
    /// <returns><see langword="true"/>, если все затронутые дни открыты и интервал в них доступен в расписании.</returns>
    public static bool IsWithinSchedule(DateTime localStart, DateTime localEnd, WeeklySchedule schedule)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        if (localStart.Kind != DateTimeKind.Unspecified || localEnd.Kind != DateTimeKind.Unspecified ||
            localEnd.Date < localStart.Date)
        {
            return false;
        }

        var firstDate = DateOnly.FromDateTime(localStart);
        var lastDate = DateOnly.FromDateTime(localEnd);
        for (var date = firstDate;; date = date.AddDays(1))
        {
            var hours = schedule.Days[(int) date.DayOfWeek];
            if (hours.IsClosed)
            {
                return false;
            }

            var opensAt = hours.OpensAt!.Value.ToTimeSpan();
            var closesAt = hours.ClosesAt == TimeOnly.MinValue && hours.OpensAt > TimeOnly.MinValue
                ? TimeSpan.FromDays(1)
                : hours.ClosesAt!.Value.ToTimeSpan();
            var segmentStart = date == firstDate ? localStart.TimeOfDay : TimeSpan.Zero;
            var segmentEnd = date == lastDate ? localEnd.TimeOfDay : TimeSpan.FromDays(1);

            if (segmentStart < opensAt || segmentStart > closesAt || segmentEnd < opensAt || segmentEnd > closesAt)
            {
                return false;
            }

            if (date == lastDate)
            {
                break;
            }
        }

        return true;
    }

    /// <summary>Преобразует начало локального дня в UTC для выборки видимого диапазона календаря.</summary>
    /// <param name="date">Локальная дата компании.</param>
    /// <param name="timeZone">Часовой пояс компании.</param>
    /// <returns>Самое раннее соответствующее UTC-начало локального дня.</returns>
    public static DateTimeOffset GetDateStartUtc(DateOnly date, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        while (timeZone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        var offset = timeZone.IsAmbiguousTime(local)
            ? timeZone.GetAmbiguousTimeOffsets(local).Max()
            : timeZone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    /// <summary>Преобразует локальную конечную точку с явной обработкой переходов часового пояса.</summary>
    /// <param name="local">Локальное время без смещения.</param>
    /// <param name="selectedOffset">Выбранное смещение при неоднозначном времени.</param>
    /// <param name="timeZone">Часовой пояс компании.</param>
    /// <returns>Момент времени в UTC.</returns>
    private static DateTimeOffset ResolveEndpoint(DateTime local, TimeSpan? selectedOffset, TimeZoneInfo timeZone)
    {
        if (timeZone.IsInvalidTime(local))
        {
            throw new DomainValidationException("booking.localTimeInvalid");
        }

        TimeSpan expectedOffset;
        if (timeZone.IsAmbiguousTime(local))
        {
            TimeSpan[] validOffsets = timeZone.GetAmbiguousTimeOffsets(local);
            if (selectedOffset is null)
            {
                throw new DomainValidationException("booking.timeOffsetRequired");
            }

            if (!validOffsets.Contains(selectedOffset.Value))
            {
                throw new DomainValidationException("booking.timeOffsetInvalid");
            }

            expectedOffset = selectedOffset.Value;
        }
        else
        {
            expectedOffset = timeZone.GetUtcOffset(local);
            if (selectedOffset is not null && selectedOffset.Value != expectedOffset)
            {
                throw new DomainValidationException("booking.timeOffsetInvalid");
            }
        }

        return new DateTimeOffset(local, expectedOffset).ToUniversalTime();
    }

    /// <summary>Проверяет неопределённый вид и минутную точность локального значения.</summary>
    /// <param name="local">Проверяемое значение даты и времени.</param>
    /// <exception cref="DomainValidationException">Значение содержит часовой пояс или доли минуты.</exception>
    private static void ValidateLocalMinute(DateTime local)
    {
        if (local.Kind != DateTimeKind.Unspecified || local.Second != 0 || local.Ticks % TimeSpan.TicksPerMinute != 0)
        {
            throw new DomainValidationException("booking.minutePrecisionRequired");
        }
    }
}

/// <summary>Представляет конфликт бронирования или устаревшую версию записи.</summary>
/// <param name="code">Стабильный код ошибки для локализации.</param>
public sealed class BookingConflictException(string code) : Exception(code)
{
    /// <summary>Возвращает стабильный код причины конфликта.</summary>
    public string Code { get; } = code;
}

/// <summary>Проверяет команды календаря и передаёт их в изолированное хранилище бронирований.</summary>
/// <param name="store">Хранилище, которое проверяет права доступа и атомарно изменяет записи.</param>
public sealed class BookingService(IBookingStore store)
{
    /// <summary>Возвращает календарь на один день или неделю в часовом поясе компании.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста аутентификации.</param>
    /// <param name="businessId">Идентификатор компании для серверной проверки связи пользователя с компанией.</param>
    /// <param name="fromDate">Первая локальная дата отображения.</param>
    /// <param name="days">Количество отображаемых дней: один или семь.</param>
    /// <param name="roomIds">Фильтр залов или <see langword="null"/> для всех залов.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Список бронирований видимого календарного диапазона.</returns>
    /// <exception cref="DomainValidationException">Указан диапазон, отличный от одного дня или недели.</exception>
    public Task<IReadOnlyList<BookingCalendarItem>> GetCalendarAsync(
        Guid userId,
        Guid businessId,
        DateOnly fromDate,
        int days,
        IReadOnlyCollection<Guid>? roomIds = null,
        CancellationToken cancellationToken = default)
    {
        if (days is not (1 or 7))
        {
            throw new DomainValidationException("booking.calendarRangeInvalid");
        }

        return store.GetCalendarForAdministratorAsync(
            userId,
            businessId,
            fromDate,
            fromDate.AddDays(days),
            roomIds,
            cancellationToken);
    }

    /// <summary>Создаёт администраторскую бронь после проверки клиентского имени и ключа повтора.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста аутентификации.</param>
    /// <param name="command">Команда создания бронирования.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Созданная бронь или сохранённый результат повтора.</returns>
    public Task<BookingCalendarItem> CreateAsync(
        Guid userId,
        CreateBookingCommand command,
        CancellationToken cancellationToken = default)
    {
        var name = command.ClientName.Trim();
        if (name.Length is < 1 or > 160)
        {
            throw new DomainValidationException("booking.clientNameInvalid");
        }

        if (string.IsNullOrWhiteSpace(command.IdempotencyKey) || command.IdempotencyKey.Length > 100)
        {
            throw new DomainValidationException("booking.idempotencyKeyInvalid");
        }

        return store.CreateForAdministratorAsync(userId, command with { ClientName = name }, cancellationToken);
    }

    /// <summary>Переносит бронь после проверки версии, не допуская восстановления отменённых записей.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста аутентификации.</param>
    /// <param name="command">Команда переноса с ожидаемой версией брони.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Обновлённая бронь.</returns>
    public Task<BookingCalendarItem> MoveAsync(
        Guid userId,
        MoveBookingCommand command,
        CancellationToken cancellationToken = default)
    {
        return store.MoveForAdministratorAsync(userId, command, cancellationToken);
    }

    /// <summary>Окончательно отменяет бронь с проверкой ожидаемой версии.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста аутентификации.</param>
    /// <param name="command">Команда отмены с ожидаемой версией.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Завершённая операция отмены.</returns>
    public Task CancelAsync(
        Guid userId,
        CancelBookingCommand command,
        CancellationToken cancellationToken = default)
    {
        return store.CancelForAdministratorAsync(userId, command, cancellationToken);
    }
}