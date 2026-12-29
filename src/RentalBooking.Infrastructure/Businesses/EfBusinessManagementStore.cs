using EntityFrameworkCore.Locking;
using Microsoft.EntityFrameworkCore;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Identity;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.Infrastructure.Businesses;

/// <summary>Реализует хранение компаний и учётных записей с изоляцией по компании средствами EF Core.</summary>
/// <param name="contextFactory">Создаёт новый контекст базы данных для каждой операции.</param>
public sealed class EfBusinessManagementStore(IDbContextFactory<AppDbContext> contextFactory)
    : IBusinessManagementStore, IUserAccountStore
{
    /// <inheritdoc />
    public async Task<Guid> GetOrCreateUserIdAsync(string normalizedPhone, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        Guid? existingId = await TryGetExistingId(context, normalizedPhone, cancellationToken);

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
            Guid? userId = await TryGetExistingId(retryContext, normalizedPhone, cancellationToken);
            if (userId is not null)
            {
                return userId.Value;
            }

            throw;
        }

    }

    /// <summary>Ищет учётную запись по каноническому номеру телефона в указанном контексте.</summary>
    /// <param name="context">Контекст базы данных для поиска.</param>
    /// <param name="normalizedPhone">Канонический номер в формате E.164 для поиска.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Идентификатор найденной учётной записи или <see langword="null"/>, если её нет.</returns>
    private static async Task<Guid?> TryGetExistingId(
        AppDbContext context,
        string normalizedPhone,
        CancellationToken cancellationToken) =>
        await context.Users
            .Where(user => user.NormalizedPhone == normalizedPhone)
            .Select(user => (Guid?)user.Id)
            .SingleOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <inheritdoc />
    public async Task<RoomSummary> SaveRoomForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid? roomId,
        string name,
        WeeklySchedule schedule,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, businessId, cancellationToken);

        RoomEntity room;
        if (roomId is null)
        {
            room = new RoomEntity { Id = Guid.NewGuid(), BusinessId = businessId, Name = name };
            context.Rooms.Add(room);
        }
        else
        {
            var lockedRoomId = await LockRoomAsync(context, businessId, roomId.Value, cancellationToken);
            if (lockedRoomId != roomId.Value)
            {
                throw new BusinessAccessDeniedException();
            }

            room = await context.Rooms.SingleOrDefaultAsync(
                candidate => candidate.Id == roomId && candidate.BusinessId == businessId && candidate.IsActive,
                cancellationToken) ?? throw new BusinessAccessDeniedException();
            room.Name = name;

            var timeZoneId = await context.Businesses
                .Where(business => business.Id == businessId)
                .Select(business => business.TimeZoneId)
                .SingleAsync(cancellationToken);
            var timeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            var activeBookings = await context.Bookings.AsNoTracking()
                .Where(booking => booking.BusinessId == businessId &&
                                  booking.RoomId == room.Id &&
                                  booking.Status != BookingStatus.Cancelled)
                .Select(booking => new { booking.StartUtc, booking.EndUtc })
                .ToListAsync(cancellationToken);
            if (activeBookings.Any(booking => !BookingTimeRules.IsWithinSchedule(
                    TimeZoneInfo.ConvertTime(booking.StartUtc, timeZone).DateTime,
                    TimeZoneInfo.ConvertTime(booking.EndUtc, timeZone).DateTime,
                    schedule)))
            {
                throw new BookingConflictException("schedule.activeBookings");
            }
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
        await transaction.CommitAsync(cancellationToken);
        return new RoomSummary(room.Id, room.Name, room.IsActive, schedule.Days);
    }

    /// <inheritdoc />
    public async Task DeactivateRoomForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, businessId, cancellationToken);
        var lockedRoomId = await LockRoomAsync(context, businessId, roomId, cancellationToken);
        if (lockedRoomId != roomId)
        {
            throw new BusinessAccessDeniedException();
        }

        var room = await context.Rooms.SingleOrDefaultAsync(
            candidate => candidate.Id == roomId && candidate.BusinessId == businessId && candidate.IsActive,
            cancellationToken) ?? throw new BusinessAccessDeniedException();
        room.IsActive = false;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Блокирует строку зала в текущей транзакции, согласуя изменение расписания с бронированием.</summary>
    /// <param name="context">Контекст с открытой транзакцией.</param>
    /// <param name="businessId">Идентификатор компании-владельца.</param>
    /// <param name="roomId">Идентификатор блокируемого зала.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Идентификатор заблокированного зала или <see cref="Guid.Empty"/>, если зал отсутствует.</returns>
    private static Task<Guid> LockRoomAsync(
        AppDbContext context,
        Guid businessId,
        Guid roomId,
        CancellationToken cancellationToken)
    {
        return context.Rooms.AsNoTracking()
            .Where(room => room.BusinessId == businessId && room.Id == roomId)
            .ForUpdate()
            .Select(room => room.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>Проверяет, что пользователь является администратором в запрошенной компании.</summary>
    /// <param name="context">Контекст с записями о связях пользователей и компаний.</param>
    /// <param name="userId">Идентификатор аутентифицированного пользователя.</param>
    /// <param name="businessId">Идентификатор компании, к которой запрашивается доступ.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <exception cref="BusinessAccessDeniedException">Для пользователя и компании не найдена запись с правами администратора.</exception>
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