using Microsoft.EntityFrameworkCore;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Identity;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.Infrastructure.Businesses;

public sealed class EfBusinessManagementStore(IDbContextFactory<AppDbContext> contextFactory)
    : IBusinessManagementStore, IUserAccountStore
{
    public async Task<Guid> GetOrCreateUserIdAsync(string normalizedPhone, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        Guid? existingId = await TryGetExistingId(context);

        if (existingId is not null)
        {
            return existingId.Value;
        }

        var user = new UserEntity
        {
            Id = Guid.NewGuid(),
            NormalizedPhone = normalizedPhone,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        context.Users.Add(user);

        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return user.Id;
        }
        catch (DbUpdateException)
        {
            await using var retryContext = await contextFactory.CreateDbContextAsync(cancellationToken);
            Guid? userId = await TryGetExistingId(retryContext);
            if (userId is not null)
            {
                return userId.Value;
            }

            throw;
        }

        async Task<Guid?> TryGetExistingId(AppDbContext appDbContext)
        {
            return await appDbContext.Users
                .Where(u => u.NormalizedPhone == normalizedPhone)
                .Select(u => (Guid?)u.Id)
                .SingleOrDefaultAsync(cancellationToken);
        }
    }

    public async Task<IReadOnlyList<BusinessSummary>> GetBusinessesForAdministratorAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.BusinessMemberships
            .AsNoTracking()
            .Where(membership => membership.UserId == userId && membership.Role == "Administrator")
            .OrderBy(membership => membership.Business.Name)
            .Select(membership => new BusinessSummary(
                membership.Business.Id,
                membership.Business.Name,
                membership.Business.Slug,
                membership.Business.TimeZoneId))
            .ToListAsync(cancellationToken);
    }

    public async Task<BusinessSummary> CreateBusinessAsync(
        Guid userId,
        string name,
        string slug,
        string timeZoneId,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        if (!await context.Users.AnyAsync(user => user.Id == userId, cancellationToken))
        {
            throw new BusinessAccessDeniedException();
        }

        var business = new BusinessEntity
        {
            Id = Guid.NewGuid(),
            Name = name,
            Slug = slug,
            TimeZoneId = timeZoneId,
            Currency = "RUB",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        context.Businesses.Add(business);
        context.BusinessMemberships.Add(new BusinessMembershipEntity
        {
            BusinessId = business.Id,
            UserId = userId,
            Role = "Administrator"
        });
        await context.SaveChangesAsync(cancellationToken);

        return new BusinessSummary(business.Id, business.Name, business.Slug, business.TimeZoneId);
    }

    public async Task<IReadOnlyList<RoomSummary>> GetRoomsForAdministratorAsync(
        Guid userId,
        Guid businessId,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, businessId, cancellationToken);

        var rooms = await context.Rooms
            .AsNoTracking()
            .Where(room => room.BusinessId == businessId && room.IsActive)
            .OrderBy(room => room.Name)
            .Select(room => new
            {
                room.Id,
                room.Name,
                room.IsActive,
                WorkingHours = room.WorkingHours
                    .OrderBy(hours => hours.Day)
                    .Select(hours => new DailyWorkingHours(hours.Day, hours.OpensAt, hours.ClosesAt))
                    .ToList()
            })
            .ToListAsync(cancellationToken);

        return
        [
            .. rooms.Select(room => new RoomSummary(
                room.Id,
                room.Name,
                room.IsActive,
                WeeklySchedule.Create(room.WorkingHours).Days))
        ];
    }

    public async Task<RoomSummary> SaveRoomForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid? roomId,
        string name,
        WeeklySchedule schedule,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, businessId, cancellationToken);

        RoomEntity room;
        if (roomId is null)
        {
            room = new RoomEntity { Id = Guid.NewGuid(), BusinessId = businessId, Name = name };
            context.Rooms.Add(room);
        }
        else
        {
            room = await context.Rooms.SingleOrDefaultAsync(
                candidate => candidate.Id == roomId && candidate.BusinessId == businessId && candidate.IsActive,
                cancellationToken) ?? throw new BusinessAccessDeniedException();
            room.Name = name;
        }

        List<WorkingHoursEntity> savedHours = await context.WorkingHours
            .Where(hours => hours.BusinessId == businessId && hours.RoomId == room.Id)
            .ToListAsync(cancellationToken);
        Dictionary<DayOfWeek, WorkingHoursEntity> savedByDay = savedHours.ToDictionary(hours => hours.Day);
        foreach (var day in schedule.Days)
        {
            if (!savedByDay.TryGetValue(day.Day, out var savedDay))
            {
                savedDay = new WorkingHoursEntity
                {
                    BusinessId = businessId,
                    RoomId = room.Id,
                    Day = day.Day
                };
                context.WorkingHours.Add(savedDay);
            }

            savedDay.OpensAt = day.OpensAt;
            savedDay.ClosesAt = day.ClosesAt;
        }

        await context.SaveChangesAsync(cancellationToken);
        return new RoomSummary(room.Id, room.Name, room.IsActive, schedule.Days);
    }

    public async Task DeactivateRoomForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, businessId, cancellationToken);
        var room = await context.Rooms.SingleOrDefaultAsync(
            candidate => candidate.Id == roomId && candidate.BusinessId == businessId && candidate.IsActive,
            cancellationToken) ?? throw new BusinessAccessDeniedException();
        room.IsActive = false;
        await context.SaveChangesAsync(cancellationToken);
    }

    private static async Task EnsureAdministratorAsync(
        AppDbContext context,
        Guid userId,
        Guid businessId,
        CancellationToken cancellationToken)
    {
        var isAdministrator = await context.BusinessMemberships.AnyAsync(
            membership => membership.BusinessId == businessId &&
                          membership.UserId == userId &&
                          membership.Role == "Administrator",
            cancellationToken);
        if (!isAdministrator)
        {
            throw new BusinessAccessDeniedException();
        }
    }
}