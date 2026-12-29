namespace RentalBooking.Core.Integrations;

/// <summary>Задаёт известное состояние исходящего сообщения.</summary>
public enum OutboxDeliveryStatus
{
    /// <summary>Ожидает следующей попытки доставки.</summary>
    Pending,

    /// <summary>Временно арендовано обработчиком.</summary>
    Processing,

    /// <summary>Успешно принято получателем.</summary>
    Delivered,

    /// <summary>Исчерпало автоматические попытки и ожидает ручного повтора.</summary>
    DeadLetter
}

/// <summary>Содержит версионированный конверт события бронирования.</summary>
/// <param name="SchemaVersion">Версия структуры конверта.</param>
/// <param name="EventId">Стабильный идентификатор для дедупликации получателем.</param>
/// <param name="EventType">Стабильное имя события.</param>
/// <param name="OccurredAt">Момент изменения в UTC.</param>
/// <param name="BookingId">Идентификатор брони.</param>
/// <param name="BookingVersion">Версия брони, к которой относится событие.</param>
/// <param name="Payload">Снимок публичных для интеграции полей брони.</param>
public sealed record IntegrationEventEnvelope(
    int SchemaVersion,
    Guid EventId,
    string EventType,
    DateTimeOffset OccurredAt,
    Guid BookingId,
    long BookingVersion,
    System.Text.Json.JsonElement Payload);

/// <summary>Представляет одну запись очереди для административного экрана.</summary>
/// <param name="EventId">Идентификатор события.</param>
/// <param name="BookingId">Идентификатор брони.</param>
/// <param name="BookingVersion">Версия брони.</param>
/// <param name="EventType">Тип события.</param>
/// <param name="Status">Состояние доставки.</param>
/// <param name="Attempts">Число уже начатых попыток.</param>
/// <param name="OccurredAtUtc">Момент создания события.</param>
/// <param name="DeliveredAtUtc">Момент успешной доставки.</param>
/// <param name="LastError">Последняя безопасная диагностическая ошибка без секретов.</param>
public sealed record OutboxDeliverySummary(
    Guid EventId,
    Guid BookingId,
    long BookingVersion,
    string EventType,
    OutboxDeliveryStatus Status,
    int Attempts,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset? DeliveredAtUtc,
    string? LastError);

/// <summary>Содержит сообщение, временно арендованное одним обработчиком.</summary>
/// <param name="EventId">Идентификатор события.</param>
/// <param name="BusinessId">Идентификатор компании-владельца.</param>
/// <param name="BookingId">Идентификатор брони.</param>
/// <param name="BookingVersion">Версия брони.</param>
/// <param name="EventJson">Сериализованный неизменяемый конверт.</param>
/// <param name="LeaseToken">Токен fencing для завершения только своей аренды.</param>
/// <param name="Attempt">Номер текущей попытки.</param>
public sealed record OutboxLease(
    Guid EventId,
    Guid BusinessId,
    Guid BookingId,
    long BookingVersion,
    string EventJson,
    Guid LeaseToken,
    int Attempt);

/// <summary>Описывает безопасные операции чтения и аренды очереди исходящих интеграционных событий.</summary>
public interface IOutboxStore
{
    /// <summary>Возвращает события компании после серверной проверки прав администратора в компании.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста.</param>
    /// <param name="businessId">Компания, чей статус доставки запрашивается.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Последние события только указанной компании.</returns>
    Task<IReadOnlyList<OutboxDeliverySummary>> GetForAdministratorAsync(
        Guid userId,
        Guid businessId,
        CancellationToken cancellationToken);

    /// <summary>Возвращает окончательно неуспешное событие в очередь повторной доставки.</summary>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста.</param>
    /// <param name="businessId">Компания, проверяемая на членство администратора.</param>
    /// <param name="eventId">Идентификатор dead-letter события.</param>
    /// <param name="availableAtUtc">Момент, с которого разрешена новая попытка.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task RetryDeadLetterForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid eventId,
        DateTimeOffset availableAtUtc,
        CancellationToken cancellationToken);

    /// <summary>Арендует готовые события с блокировкой пропуска занятых строк и соблюдением порядка брони.</summary>
    /// <param name="batchSize">Максимальный размер партии.</param>
    /// <param name="nowUtc">Текущее время UTC для проверки повторов и срока аренды.</param>
    /// <param name="leaseDuration">Срок аренды каждой записи.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Записи, закреплённые собственными fencing-токенами.</returns>
    Task<IReadOnlyList<OutboxLease>> LeaseBatchAsync(
        int batchSize,
        DateTimeOffset nowUtc,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken);

    /// <summary>Фиксирует успешную отправку только при совпадении действующего fencing-токена.</summary>
    /// <param name="eventId">Идентификатор события.</param>
    /// <param name="leaseToken">Токен аренды, полученный при выборе записи.</param>
    /// <param name="deliveredAtUtc">Момент подтверждённой доставки.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><see langword="true"/>, если аренда всё ещё принадлежит вызывающему обработчику.</returns>
    Task<bool> MarkDeliveredAsync(
        Guid eventId,
        Guid leaseToken,
        DateTimeOffset deliveredAtUtc,
        CancellationToken cancellationToken);

    /// <summary>Планирует повтор или переводит сообщение в dead-letter для действующей аренды.</summary>
    /// <param name="eventId">Идентификатор события.</param>
    /// <param name="leaseToken">Токен аренды, полученный при выборе записи.</param>
    /// <param name="availableAtUtc">Момент следующей попытки либо завершения аренды.</param>
    /// <param name="deadLetter">Признак исчерпания допустимых автоматических попыток.</param>
    /// <param name="safeError">Ограниченное диагностическое сообщение без URL, секретов и данных клиента.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><see langword="true"/>, если аренда всё ещё принадлежит вызывающему обработчику.</returns>
    Task<bool> MarkFailedAsync(
        Guid eventId,
        Guid leaseToken,
        DateTimeOffset availableAtUtc,
        bool deadLetter,
        string safeError,
        CancellationToken cancellationToken);
}