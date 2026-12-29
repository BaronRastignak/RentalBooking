using System.Text.Json;
using RentalBooking.Core.Bookings;

namespace RentalBooking.Core.Integrations;

/// <summary>Проверяет входящие интеграционные команды и передаёт их общему транзакционному сценарию.</summary>
/// <param name="store">Tenant-aware адаптер inbox и бронирований.</param>
public sealed class IntegrationService(IIncomingIntegrationStore store)
{
    /// <summary>Выпускает новый секрет для компании текущего администратора.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста.</param>
    /// <param name="businessId">Идентификатор компании.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Новый секрет интеграции для однократного отображения.</returns>
    public async Task<string> RotateSecretForAdministratorAsync(
        Guid userId,
        Guid businessId,
        CancellationToken cancellationToken)
    {
        return await store.RotateSecretForAdministratorAsync(userId, businessId, cancellationToken);
    }

    /// <summary>Читает бронирование без раскрытия данных клиента.</summary>
    /// <param name="secret">Секрет интеграционного подключения.</param>
    /// <param name="bookingId">Идентификатор брони.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Ограниченные сведения о брони выбранной компании.</returns>
    public Task<IntegrationBookingView?> GetBookingAsync(
        string secret,
        Guid bookingId,
        CancellationToken cancellationToken)
    {
        if (bookingId == Guid.Empty)
        {
            throw new DomainValidationException("integration.bookingIdInvalid");
        }

        return store.GetBookingAsync(secret, bookingId, cancellationToken);
    }

    /// <summary>Проверяет входной конверт и применяет разрешённое изменение брони.</summary>
    /// <param name="secret">Секрет интеграционного подключения.</param>
    /// <param name="incomingEvent">Команда с ожидаемой версией брони.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Результат изменения или сохранённый результат его повтора.</returns>
    public Task<IncomingIntegrationResult> ApplyEventAsync(
        string secret,
        IncomingIntegrationEvent incomingEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incomingEvent);
        if (incomingEvent.EventId == Guid.Empty || incomingEvent.BookingId == Guid.Empty || incomingEvent.ExpectedVersion < 1)
        {
            throw new DomainValidationException("integration.eventInvalid");
        }

        if (incomingEvent.Payload.ValueKind != JsonValueKind.Object)
        {
            throw new DomainValidationException("integration.payloadInvalid");
        }

        if (incomingEvent.Type == "booking.cancelled")
        {
            return store.ApplyEventAsync(secret, incomingEvent, null, true, cancellationToken);
        }

        if (incomingEvent.Type != "booking.status_changed" ||
            !incomingEvent.Payload.TryGetProperty("status", out var statusElement) ||
            statusElement.ValueKind != JsonValueKind.String ||
            !Enum.TryParse<BookingStatus>(statusElement.GetString(), false, out var requestedStatus) ||
            requestedStatus is not (BookingStatus.Pending or BookingStatus.Confirmed))
        {
            throw new DomainValidationException("integration.eventInvalid");
        }

        return store.ApplyEventAsync(secret, incomingEvent, requestedStatus, false, cancellationToken);
    }
}

/// <summary>Централизует допустимые переходы статусов для входящих команд интеграции.</summary>
public static class IncomingBookingStatusRules
{
    /// <summary>Возвращает следующий статус либо отклоняет восстановление и повторное состояние.</summary>
    /// <param name="currentStatus">Сохранённый текущий статус брони.</param>
    /// <param name="requestedStatus">Целевой статус активной брони.</param>
    /// <param name="cancel">Признак окончательной отмены.</param>
    /// <returns>Новый допустимый статус брони.</returns>
    /// <exception cref="BookingConflictException">Бронь уже отменена или запрос не меняет состояние.</exception>
    /// <exception cref="DomainValidationException">Для активной смены не задан целевой статус.</exception>
    public static BookingStatus Resolve(BookingStatus currentStatus, BookingStatus? requestedStatus, bool cancel)
    {
        if (currentStatus == BookingStatus.Cancelled)
        {
            throw new BookingConflictException("integration.bookingCancelled");
        }

        if (cancel)
        {
            return BookingStatus.Cancelled;
        }

        if (requestedStatus is not (BookingStatus.Pending or BookingStatus.Confirmed))
        {
            throw new DomainValidationException("integration.statusInvalid");
        }

        if (requestedStatus == currentStatus)
        {
            throw new BookingConflictException("integration.statusUnchanged");
        }

        return requestedStatus.Value;
    }
}