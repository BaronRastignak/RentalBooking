using System.Text.Json;
using RentalBooking.Core.Bookings;

namespace RentalBooking.Core.Integrations;

/// <summary>Описывает безопасно читаемые сведения о брони для интеграционного подключения.</summary>
/// <param name="Id">Идентификатор брони.</param>
/// <param name="RoomName">Название зала без данных клиента.</param>
/// <param name="StartUtc">Начало интервала в UTC.</param>
/// <param name="EndUtc">Исключительный конец интервала в UTC.</param>
/// <param name="Status">Текущий статус брони.</param>
/// <param name="Version">Текущая версия брони.</param>
/// <param name="TotalPrice">Снимок подтверждённой стоимости, если он имеется.</param>
/// <param name="PriceCurrency">Валюта снимка стоимости.</param>
public sealed record IntegrationBookingView(
    Guid Id,
    string RoomName,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    BookingStatus Status,
    long Version,
    decimal? TotalPrice,
    string? PriceCurrency);

/// <summary>Содержит версионируемую команду изменения брони из внешней интеграции.</summary>
/// <param name="EventId">Стабильный идентификатор события для inbox-дедупликации.</param>
/// <param name="BookingId">Идентификатор изменяемой брони.</param>
/// <param name="ExpectedVersion">Версия брони, которую видел отправитель.</param>
/// <param name="Type">Тип команды: смена статуса или окончательная отмена.</param>
/// <param name="Payload">Данные типа события.</param>
public sealed record IncomingIntegrationEvent(
    Guid EventId,
    Guid BookingId,
    long ExpectedVersion,
    string Type,
    JsonElement Payload);

/// <summary>Содержит результат входящего изменения и признак повторно доставленного события.</summary>
/// <param name="EventId">Идентификатор обработанного события.</param>
/// <param name="BookingId">Идентификатор изменённой брони.</param>
/// <param name="BookingVersion">Версия брони после обработки.</param>
/// <param name="Status">Статус брони после обработки.</param>
/// <param name="Duplicate">Признак возврата сохранённого результата повторной доставки.</param>
public sealed record IncomingIntegrationResult(
    Guid EventId,
    Guid BookingId,
    long BookingVersion,
    BookingStatus Status,
    bool Duplicate);

/// <summary>Определяет транзакционные операции интеграции, tenant которых устанавливается по секрету.</summary>
public interface IIncomingIntegrationStore
{
    /// <summary>Создаёт или перевыпускает секрет подключения после проверки роли администратора компании.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста.</param>
    /// <param name="businessId">Идентификатор компании, для которой выпускается секрет.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Случайный секрет, который вызывающая сторона может показать только один раз.</returns>
    Task<string> RotateSecretForAdministratorAsync(
        Guid userId,
        Guid businessId,
        CancellationToken cancellationToken);

    /// <summary>Возвращает ограниченные сведения о брони, принадлежащей подключению секрета.</summary>
    /// <param name="secret">Секрет из заголовка подключения; открытое значение не сохраняется.</param>
    /// <param name="bookingId">Идентификатор брони.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Бронь текущей компании или <see langword="null"/>.</returns>
    Task<IntegrationBookingView?> GetBookingAsync(
        string secret,
        Guid bookingId,
        CancellationToken cancellationToken);

    /// <summary>Атомарно применяет изменение брони и сохраняет результат inbox-дедупликации.</summary>
    /// <param name="secret">Секрет из заголовка подключения.</param>
    /// <param name="incomingEvent">Неизменяемый конверт входящего события.</param>
    /// <param name="requestedStatus">Целевой активный статус либо <see langword="null"/> для отмены.</param>
    /// <param name="cancel">Признак окончательной отмены.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Сохранённый результат операции или точного повтора.</returns>
    Task<IncomingIntegrationResult> ApplyEventAsync(
        string secret,
        IncomingIntegrationEvent incomingEvent,
        BookingStatus? requestedStatus,
        bool cancel,
        CancellationToken cancellationToken);
}

/// <summary>Представляет отказ аутентификации входящего интеграционного подключения.</summary>
public sealed class IntegrationAuthenticationException() : Exception("integration.invalidSecret")
{
}

/// <summary>Представляет отсутствие брони в компании аутентифицированного подключения.</summary>
public sealed class IntegrationBookingNotFoundException() : Exception("integration.bookingNotFound")
{
}