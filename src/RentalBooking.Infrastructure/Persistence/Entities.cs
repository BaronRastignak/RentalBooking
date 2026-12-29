using RentalBooking.Core.Bookings;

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
    /// <summary>Возвращает или задаёт связанную ссылку на компанию.</summary>
    public BusinessEntity Business { get; set; } = null!;
    /// <summary>Возвращает или задаёт записи расписания зала.</summary>
    public ICollection<WorkingHoursEntity> WorkingHours { get; set; } = [];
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
}