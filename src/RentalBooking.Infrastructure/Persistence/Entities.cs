using RentalBooking.Core.Bookings;
using RentalBooking.Core.Integrations;

namespace RentalBooking.Infrastructure.Persistence;

/// <summary>Представляет сохраняемую учётную запись, определяемую нормализованным номером телефона.</summary>
public sealed class UserEntity
{
    /// <summary>Возвращает или задаёт постоянный идентификатор учётной записи.</summary>
    public Guid Id { get; set; }
    /// <summary>Возвращает или задаёт уникальный номер телефона в формате E.164, используемый для идентификации учётной записи.</summary>
    public required string NormalizedPhone { get; set; }
    /// <summary>Возвращает или задаёт момент создания учётной записи в UTC.</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }
    /// <summary>Возвращает или задаёт связи этой учётной записи с компаниями.</summary>
    public ICollection<BusinessMembershipEntity> Memberships { get; set; } = [];
}

/// <summary>Представляет сохраняемую компанию - владельца залов, связанных пользователей и её залы.</summary>
public sealed class BusinessEntity
{
    /// <summary>Возвращает или задаёт идентификатор компании.</summary>
    public Guid Id { get; set; }
    /// <summary>Возвращает или задаёт отображаемое название.</summary>
    public required string Name { get; set; }
    /// <summary>Возвращает или задаёт уникальный идентификатор для URL.</summary>
    public required string Slug { get; set; }
    /// <summary>Возвращает или задаёт системный идентификатор часового пояса для локальных расписаний.</summary>
    public required string TimeZoneId { get; set; }
    /// <summary>Возвращает или задаёт код валюты ISO; в базовом приложении используется RUB.</summary>
    public string Currency { get; set; } = "RUB";
    /// <summary>Возвращает или задаёт момент создания компании в UTC.</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }
    /// <summary>Возвращает или задаёт пользователей, связанных с этой компанией.</summary>
    public ICollection<BusinessMembershipEntity> Memberships { get; set; } = [];
    /// <summary>Возвращает или задаёт залы, принадлежащие этой компании.</summary>
    public ICollection<RoomEntity> Rooms { get; set; } = [];
}

/// <summary>Представляет сохраняемую роль пользователя в компании - владельце залов.</summary>
public sealed class BusinessMembershipEntity
{
    /// <summary>Возвращает или задаёт идентификатор компании.</summary>
    public Guid BusinessId { get; set; }
    /// <summary>Возвращает или задаёт идентификатор учётной записи пользователя.</summary>
    public Guid UserId { get; set; }
    /// <summary>Возвращает или задаёт роль пользователя в компании.</summary>
    public required string Role { get; set; }
    /// <summary>Возвращает или задаёт связанную ссылку на компанию.</summary>
    public BusinessEntity Business { get; set; } = null!;
    /// <summary>Возвращает или задаёт связанную ссылку на пользователю.</summary>
    public UserEntity User { get; set; } = null!;
}

/// <summary>Представляет сохраняемый зал для бронирования, принадлежащий одной компании.</summary>
public sealed class RoomEntity
{
    /// <summary>Возвращает или задаёт идентификатор зала.</summary>
    public Guid Id { get; set; }
    /// <summary>Возвращает или задаёт идентификатор компании-владельца.</summary>
    public Guid BusinessId { get; set; }
    /// <summary>Возвращает или задаёт отображаемое название зала.</summary>
    public required string Name { get; set; }
    /// <summary>Возвращает или задаёт признак доступности зала для бронирования.</summary>
    public bool IsActive { get; set; } = true;
    /// <summary>Возвращает или задаёт версию тарифной сетки зала.</summary>
    public long TariffVersion { get; set; }
    /// <summary>Возвращает или задаёт связанную ссылку на компанию.</summary>
    public BusinessEntity Business { get; set; } = null!;
    /// <summary>Возвращает или задаёт записи расписания зала.</summary>
    public ICollection<WorkingHoursEntity> WorkingHours { get; set; } = [];
    /// <summary>Возвращает или задаёт категории тарифа зала.</summary>
    public ICollection<TariffCategoryEntity> TariffCategories { get; set; } = [];
}

/// <summary>Представляет сохраняемый локальный интервал работы зала для одного дня недели.</summary>
public sealed class WorkingHoursEntity
{
    /// <summary>Возвращает или задаёт идентификатор компании-владельца.</summary>
    public Guid BusinessId { get; set; }
    /// <summary>Возвращает или задаёт идентификатор связанного зала.</summary>
    public Guid RoomId { get; set; }
    /// <summary>Возвращает или задаёт день недели, описанный этой записью.</summary>
    public DayOfWeek Day { get; set; }
    /// <summary>Возвращает или задаёт местное время открытия либо null, если зал закрыт.</summary>
    public TimeOnly? OpensAt { get; set; }
    /// <summary>Возвращает или задаёт местное время закрытия либо null, если зал закрыт.</summary>
    public TimeOnly? ClosesAt { get; set; }
    /// <summary>Возвращает или задаёт связанную ссылку на зал.</summary>
    public RoomEntity Room { get; set; } = null!;
}

/// <summary>Представляет сохраняемую категорию тарифа конкретного зала.</summary>
public sealed class TariffCategoryEntity
{
    /// <summary>Возвращает или задаёт идентификатор компании-владельца.</summary>
    public Guid BusinessId { get; set; }
    /// <summary>Возвращает или задаёт идентификатор зала.</summary>
    public Guid RoomId { get; set; }
    /// <summary>Возвращает или задаёт идентификатор категории.</summary>
    public Guid Id { get; set; }
    /// <summary>Возвращает или задаёт название категории.</summary>
    public required string Name { get; set; }
    /// <summary>Возвращает или задаёт минимальную длительность в прошедших минутах.</summary>
    public int MinimumDurationMinutes { get; set; }
    /// <summary>Возвращает или задаёт связанные правила почасовой ставки.</summary>
    public ICollection<TariffRuleEntity> Rules { get; set; } = [];
}

/// <summary>Представляет локальную ставку категории для части дня недели.</summary>
public sealed class TariffRuleEntity
{
    /// <summary>Возвращает или задаёт идентификатор компании-владельца.</summary>
    public Guid BusinessId { get; set; }
    /// <summary>Возвращает или задаёт идентификатор зала.</summary>
    public Guid RoomId { get; set; }
    /// <summary>Возвращает или задаёт идентификатор категории.</summary>
    public Guid CategoryId { get; set; }
    /// <summary>Возвращает или задаёт день недели в локальном времени бизнеса.</summary>
    public DayOfWeek Day { get; set; }
    /// <summary>Возвращает или задаёт начало интервала в минутах от локальной полуночи.</summary>
    public int StartMinute { get; set; }
    /// <summary>Возвращает или задаёт конец интервала от 1 до 1440 минут (24 часа). Конец не включается в интервал.</summary>
    public int EndMinute { get; set; }
    /// <summary>Возвращает или задаёт ставку за час.</summary>
    public decimal HourlyRate { get; set; }
    /// <summary>Возвращает или задаёт связанную тарифную категорию.</summary>
    public TariffCategoryEntity Category { get; set; } = null!;
}

/// <summary>Представляет сохраняемую бронь, принадлежащую компании и одному из её залов.</summary>
public sealed class BookingEntity
{
    /// <summary>Возвращает или задаёт идентификатор бронирования.</summary>
    public Guid Id { get; set; }

    /// <summary>Возвращает или задаёт идентификатор компании-владельца.</summary>
    public Guid BusinessId { get; set; }

    /// <summary>Возвращает или задаёт идентификатор занятого зала.</summary>
    public Guid RoomId { get; set; }

    /// <summary>Возвращает или задаёт идентификатор пользователя, создавшего бронь.</summary>
    public Guid CreatedByUserId { get; set; }

    /// <summary>Возвращает или задаёт идентификатор клиента-владельца; старые административные брони не имеют владельца.</summary>
    public Guid? ClientUserId { get; set; }

    /// <summary>Возвращает или задаёт имя клиента, указанное администратором.</summary>
    public required string ClientName { get; set; }

    /// <summary>Возвращает или задаёт начало аренды в UTC.</summary>
    public DateTimeOffset StartUtc { get; set; }

    /// <summary>Возвращает или задаёт конец аренды в UTC (не включая указанный момент).</summary>
    public DateTimeOffset EndUtc { get; set; }

    /// <summary>Возвращает или задаёт статус, определяющий занятость интервала.</summary>
    public BookingStatus Status { get; set; }

    /// <summary>Возвращает или задаёт монотонно увеличиваемую версию записи.</summary>
    public long Version { get; set; }

    /// <summary>Возвращает или задаёт ключ идемпотентности исходного запроса создания.</summary>
    public required string IdempotencyKey { get; set; }

    /// <summary>Возвращает или задаёт момент создания записи в UTC.</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }
    /// <summary>Возвращает или задаёт сумму подтверждённого предложения; <see langword="null"/> только для старых броней.</summary>
    public decimal? TotalPrice { get; set; }
    /// <summary>Возвращает или задаёт валюту подтверждённого предложения.</summary>
    public string? PriceCurrency { get; set; }
    /// <summary>Возвращает или задаёт версию тарифа, использованную для снимка цены.</summary>
    public long? TariffVersion { get; set; }
    /// <summary>Возвращает или задаёт неизменяемые детали расчёта на момент подтверждения.</summary>
    public ICollection<BookingPriceSegmentEntity> PriceSegments { get; set; } = [];
}

/// <summary>Хранит неизменяемую тарифную детализацию одного сегмента бронирования.</summary>
public sealed class BookingPriceSegmentEntity
{
    /// <summary>Возвращает или задаёт идентификатор компании-владельца.</summary>
    public Guid BusinessId { get; set; }
    /// <summary>Возвращает или задаёт идентификатор бронирования.</summary>
    public Guid BookingId { get; set; }
    /// <summary>Возвращает или задаёт порядковый номер сегмента в снимке.</summary>
    public int Sequence { get; set; }
    /// <summary>Возвращает или задаёт начало сегмента в UTC.</summary>
    public DateTimeOffset StartUtc { get; set; }
    /// <summary>Возвращает или задаёт конец сегмента в UTC.</summary>
    public DateTimeOffset EndUtc { get; set; }
    /// <summary>Возвращает или задаёт идентификатор категории на момент подтверждения.</summary>
    public Guid CategoryId { get; set; }
    /// <summary>Возвращает или задаёт название категории на момент подтверждения.</summary>
    public required string CategoryName { get; set; }
    /// <summary>Возвращает или задаёт день недели локального сегмента.</summary>
    public DayOfWeek Day { get; set; }
    /// <summary>Возвращает или задаёт часовую ставку на момент подтверждения.</summary>
    public decimal HourlyRate { get; set; }
    /// <summary>Возвращает или задаёт неокруглённую сумму сегмента.</summary>
    public decimal Amount { get; set; }
    /// <summary>Возвращает или задаёт связанную бронь.</summary>
    public BookingEntity Booking { get; set; } = null!;
}

/// <summary>Хранит неизменяемый снимок исходящего события и его состояние доставки.</summary>
public sealed class OutboxMessageEntity
{
    /// <summary>Возвращает или задаёт стабильный идентификатор события.</summary>
    public Guid EventId { get; set; }
    /// <summary>Возвращает или задаёт идентификатор компании-владельца события.</summary>
    public Guid BusinessId { get; set; }
    /// <summary>Возвращает или задаёт идентификатор брони.</summary>
    public Guid BookingId { get; set; }
    /// <summary>Возвращает или задаёт версию брони в событии.</summary>
    public long BookingVersion { get; set; }
    /// <summary>Возвращает или задаёт тип события.</summary>
    public required string EventType { get; set; }
    /// <summary>Возвращает или задаёт исходный JSON-конверт события.</summary>
    public required string EventJson { get; set; }
    /// <summary>Возвращает или задаёт состояние доставки.</summary>
    public OutboxDeliveryStatus Status { get; set; }
    /// <summary>Возвращает или задаёт число начатых попыток.</summary>
    public int AttemptCount { get; set; }
    /// <summary>Возвращает или задаёт время появления события.</summary>
    public DateTimeOffset OccurredAtUtc { get; set; }
    /// <summary>Возвращает или задаёт время, после которого разрешена доставка.</summary>
    public DateTimeOffset AvailableAtUtc { get; set; }
    /// <summary>Возвращает или задаёт окончание текущей аренды.</summary>
    public DateTimeOffset? LeaseUntilUtc { get; set; }
    /// <summary>Возвращает или задаёт fencing-токен текущей аренды.</summary>
    public Guid? LeaseToken { get; set; }
    /// <summary>Возвращает или задаёт время успешной доставки.</summary>
    public DateTimeOffset? DeliveredAtUtc { get; set; }
    /// <summary>Возвращает или задаёт последнее безопасное диагностическое сообщение.</summary>
    public string? LastError { get; set; }
}

/// <summary>Хранит устойчивый журнал событий, принятых демонстрационным интеграционным получателем.</summary>
public sealed class ExternalDemoEventEntity
{
    /// <summary>Возвращает или задаёт уникальный идентификатор исходного события.</summary>
    public Guid EventId { get; set; }
    /// <summary>Возвращает или задаёт JSON-конверт принятого события.</summary>
    public required string EventJson { get; set; }
    /// <summary>Возвращает или задаёт SHA-256 исходного нормализованного конверта.</summary>
    public required byte[] ContentHash { get; set; }
    /// <summary>Возвращает или задаёт момент первого приёма в UTC.</summary>
    public DateTimeOffset ReceivedAtUtc { get; set; }
}

/// <summary>Хранит tenant-bound интеграционное подключение без открытого секрета.</summary>
public sealed class IntegrationConnectionEntity
{
    /// <summary>Возвращает или задаёт идентификатор подключения.</summary>
    public Guid Id { get; set; }
    /// <summary>Возвращает или задаёт идентификатор компании-владельца подключения.</summary>
    public Guid BusinessId { get; set; }
    /// <summary>Возвращает или задаёт имя подключения.</summary>
    public required string Name { get; set; }
    /// <summary>Возвращает или задаёт SHA-256-хеш случайного секрета в шестнадцатеричном виде.</summary>
    public required string SecretHash { get; set; }
    /// <summary>Возвращает или задаёт признак разрешённой аутентификации подключения.</summary>
    public bool IsEnabled { get; set; } = true;
    /// <summary>Возвращает или задаёт момент создания подключения в UTC.</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>Хранит входное событие, его содержимое и результат атомарной обработки.</summary>
public sealed class IntegrationInboxMessageEntity
{
    /// <summary>Возвращает или задаёт идентификатор подключения-источника.</summary>
    public Guid IntegrationConnectionId { get; set; }
    /// <summary>Возвращает или задаёт идентификатор события в пределах подключения.</summary>
    public Guid EventId { get; set; }
    /// <summary>Возвращает или задаёт идентификатор целевой брони.</summary>
    public Guid BookingId { get; set; }
    /// <summary>Возвращает или задаёт нормализованный исходный JSON события.</summary>
    public required string EventJson { get; set; }
    /// <summary>Возвращает или задаёт SHA-256-хеш нормализованного события.</summary>
    public required string ContentHash { get; set; }
    /// <summary>Возвращает или задаёт сохранённый JSON-результат успешной обработки.</summary>
    public string? ResultJson { get; set; }
    /// <summary>Возвращает или задаёт момент первого приёма события в UTC.</summary>
    public DateTimeOffset ReceivedAtUtc { get; set; }
    /// <summary>Возвращает или задаёт момент атомарного завершения обработки в UTC.</summary>
    public DateTimeOffset? ProcessedAtUtc { get; set; }
}