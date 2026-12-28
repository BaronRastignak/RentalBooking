namespace RentalBooking.Infrastructure.Persistence;

public sealed class UserEntity
{
    public Guid Id { get; set; }
    public required string NormalizedPhone { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public ICollection<BusinessMembershipEntity> Memberships { get; set; } = [];
}

public sealed class BusinessEntity
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string Slug { get; set; }
    public required string TimeZoneId { get; set; }
    public string Currency { get; set; } = "RUB";
    public DateTimeOffset CreatedAtUtc { get; set; }
    public ICollection<BusinessMembershipEntity> Memberships { get; set; } = [];
    public ICollection<RoomEntity> Rooms { get; set; } = [];
}

public sealed class BusinessMembershipEntity
{
    public Guid BusinessId { get; set; }
    public Guid UserId { get; set; }
    public required string Role { get; set; }
    public BusinessEntity Business { get; set; } = null!;
    public UserEntity User { get; set; } = null!;
}

public sealed class RoomEntity
{
    public Guid Id { get; set; }
    public Guid BusinessId { get; set; }
    public required string Name { get; set; }
    public bool IsActive { get; set; } = true;
    public BusinessEntity Business { get; set; } = null!;
    public ICollection<WorkingHoursEntity> WorkingHours { get; set; } = [];
}

public sealed class WorkingHoursEntity
{
    public Guid BusinessId { get; set; }
    public Guid RoomId { get; set; }
    public DayOfWeek Day { get; set; }
    public TimeOnly? OpensAt { get; set; }
    public TimeOnly? ClosesAt { get; set; }
    public RoomEntity Room { get; set; } = null!;
}