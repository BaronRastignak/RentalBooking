using EntityFrameworkCore.Locking;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Businesses;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.Infrastructure.Bookings;

/// <summary>Реализует календарь бронирований с проверкой связи пользователя и компании, блокировками залов и транзакциями PostgreSQL.</summary>
/// <param name="contextFactory">Фабрика короткоживущих контекстов базы данных.</param>
public sealed class EfBookingStore(IDbContextFactory<AppDbContext> contextFactory) : IBookingStore
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<BookingCalendarItem>> GetCalendarForAdministratorAsync(
        Guid userId,
        Guid businessId,
        DateOnly fromDate,
        DateOnly toDateExclusive,
        IReadOnlyCollection<Guid>? roomIds,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, businessId, cancellationToken);
        if (roomIds is { Count: 0 })
        {
            return [];
        }

        var timeZoneId = await GetBusinessTimeZoneIdAsync(context, businessId, cancellationToken);
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var startUtc = BookingTimeRules.GetDateStartUtc(fromDate, timeZone);
        var endUtc = BookingTimeRules.GetDateStartUtc(toDateExclusive, timeZone);
        var query = context.Bookings.AsNoTracking()
            .Join(context.Rooms.AsNoTracking(), booking => new { booking.BusinessId, booking.RoomId },
                room => new { room.BusinessId, RoomId = room.Id }, (booking, room) => new { booking = booking, room })
            .Where(bookingRoomPair => bookingRoomPair.booking.BusinessId == businessId &&
                                      bookingRoomPair.booking.StartUtc < endUtc && 
                                      bookingRoomPair.booking.EndUtc > startUtc)
            .Select(bookingRoomPair => new { Booking = bookingRoomPair.booking, bookingRoomPair.room.Name });

        if (roomIds is not null)
        {
            query = query.Where(item => roomIds.Contains(item.Booking.RoomId));
        }

        var rows = await query.OrderBy(item => item.Booking.StartUtc).ToListAsync(cancellationToken);
        return [.. rows.Select(row => ToCalendarItem(row.Booking, row.Name))];
    }

    /// <inheritdoc />
    public async Task<BookingCalendarItem> CreateForAdministratorAsync(
        Guid userId,
        CreateBookingCommand command,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, command.BusinessId, cancellationToken);
        var timeZone = await GetBusinessTimeZoneAsync(context, command.BusinessId, cancellationToken);
        var (startUtc, endUtc) = BookingTimeRules.ResolveRange(
            command.LocalStart,
            command.LocalEnd,
            command.StartUtcOffset,
            command.EndUtcOffset,
            timeZone);

        var existing = await context.Bookings.AsNoTracking().SingleOrDefaultAsync(
            booking => booking.BusinessId == command.BusinessId && booking.IdempotencyKey == command.IdempotencyKey,
            cancellationToken);
        if (existing is not null)
        {
            return await ReturnIdempotentResultAsync(context, existing, command, startUtc, endUtc, cancellationToken);
        }

        var lockedIds = await LockRoomsAsync(context, command.BusinessId, [command.RoomId], cancellationToken);
        if (lockedIds.Count != 1)
        {
            throw new BusinessAccessDeniedException();
        }

        var room = await context.Rooms.SingleOrDefaultAsync(
            candidate => candidate.BusinessId == command.BusinessId && candidate.Id == command.RoomId,
            cancellationToken) ?? throw new BusinessAccessDeniedException();
        if (!room.IsActive)
        {
            throw new BookingConflictException("booking.roomInactive");
        }

        var schedule = await GetScheduleAsync(context, command.BusinessId, room.Id, cancellationToken);
        EnsureScheduleCoverage(command.LocalStart, command.LocalEnd, schedule);
        await EnsureNoOverlapAsync(context, command.BusinessId, room.Id, startUtc, endUtc, null, cancellationToken);

        var booking = new BookingEntity
        {
            Id = Guid.NewGuid(),
            BusinessId = command.BusinessId,
            RoomId = room.Id,
            CreatedByUserId = userId,
            ClientName = command.ClientName,
            StartUtc = startUtc,
            EndUtc = endUtc,
            Status = BookingStatus.Confirmed,
            Version = 1,
            IdempotencyKey = command.IdempotencyKey,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        context.Bookings.Add(booking);

        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (GetPostgresException(exception)?.SqlState == PostgresErrorCodes.ExclusionViolation)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new BookingConflictException("booking.overlap");
        }
        catch (DbUpdateException exception) when (GetPostgresException(exception)?.ConstraintName == "IX_bookings_BusinessId_IdempotencyKey")
        {
            await transaction.RollbackAsync(cancellationToken);
            await using var retryContext = await contextFactory.CreateDbContextAsync(cancellationToken);
            var duplicate = await retryContext.Bookings.AsNoTracking().SingleOrDefaultAsync(
                candidate => candidate.BusinessId == command.BusinessId && candidate.IdempotencyKey == command.IdempotencyKey,
                cancellationToken);
            if (duplicate is null)
            {
                throw;
            }

            return await ReturnIdempotentResultAsync(retryContext, duplicate, command, startUtc, endUtc, cancellationToken);
        }

        return ToCalendarItem(booking, room.Name);
    }

    /// <inheritdoc />
    public async Task<BookingCalendarItem> MoveForAdministratorAsync(
        Guid userId,
        MoveBookingCommand command,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, command.BusinessId, cancellationToken);
        var lockedBookingId = await LockBookingAsync(context, command.BusinessId, command.BookingId, cancellationToken);
        if (lockedBookingId != command.BookingId)
        {
            throw new BusinessAccessDeniedException();
        }

        var booking = await context.Bookings.SingleOrDefaultAsync(
            candidate => candidate.BusinessId == command.BusinessId && candidate.Id == command.BookingId,
            cancellationToken) ?? throw new BusinessAccessDeniedException();

        HashSet<Guid> lockedIds = await LockRoomsAsync(
            context,
            command.BusinessId,
            [booking.RoomId, command.RoomId],
            cancellationToken);
        if (lockedIds.Count != (booking.RoomId == command.RoomId ? 1 : 2))
        {
            throw new BusinessAccessDeniedException();
        }

        EnsureExpectedVersion(booking, command.ExpectedVersion);
        if (booking.Status == BookingStatus.Cancelled)
        {
            throw new BookingConflictException("booking.cancelled");
        }

        var room = await context.Rooms.SingleOrDefaultAsync(
            candidate => candidate.BusinessId == command.BusinessId && candidate.Id == command.RoomId,
            cancellationToken) ?? throw new BusinessAccessDeniedException();
        if (!room.IsActive)
        {
            throw new BookingConflictException("booking.roomInactive");
        }

        var timeZone = await GetBusinessTimeZoneAsync(context, command.BusinessId, cancellationToken);
        var (startUtc, endUtc) = BookingTimeRules.ResolveRange(
            command.LocalStart,
            command.LocalEnd,
            command.StartUtcOffset,
            command.EndUtcOffset,
            timeZone);
        var schedule = await GetScheduleAsync(context, command.BusinessId, room.Id, cancellationToken);
        EnsureScheduleCoverage(command.LocalStart, command.LocalEnd, schedule);
        await EnsureNoOverlapAsync(context, command.BusinessId, room.Id, startUtc, endUtc, booking.Id, cancellationToken);

        booking.RoomId = room.Id;
        booking.StartUtc = startUtc;
        booking.EndUtc = endUtc;
        booking.Version++;
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new BookingConflictException("booking.versionConflict");
        }
        catch (DbUpdateException exception) when (GetPostgresException(exception)?.SqlState == PostgresErrorCodes.ExclusionViolation)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new BookingConflictException("booking.overlap");
        }

        return ToCalendarItem(booking, room.Name);
    }

    /// <inheritdoc />
    public async Task CancelForAdministratorAsync(
        Guid userId,
        CancelBookingCommand command,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, command.BusinessId, cancellationToken);
        var lockedBookingId = await LockBookingAsync(context, command.BusinessId, command.BookingId, cancellationToken);
        if (lockedBookingId != command.BookingId)
        {
            throw new BusinessAccessDeniedException();
        }

        var booking = await context.Bookings.SingleOrDefaultAsync(
            candidate => candidate.BusinessId == command.BusinessId && candidate.Id == command.BookingId,
            cancellationToken) ?? throw new BusinessAccessDeniedException();
        var roomIds = await LockRoomsAsync(context, command.BusinessId, [booking.RoomId], cancellationToken);
        if (roomIds.Count != 1)
        {
            throw new BusinessAccessDeniedException();
        }

        EnsureExpectedVersion(booking, command.ExpectedVersion);
        if (booking.Status == BookingStatus.Cancelled)
        {
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        booking.Status = BookingStatus.Cancelled;
        booking.Version++;
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new BookingConflictException("booking.versionConflict");
        }
    }

    /// <summary>Находит или возвращает существующую бронь по уникальному ключу повторного запроса.</summary>
    /// <param name="context">Контекст для чтения связанного зала.</param>
    /// <param name="existing">Существующая бронь с таким же ключом.</param>
    /// <param name="command">Повторная команда создания.</param>
    /// <param name="startUtc">Ожидаемое начало в UTC.</param>
    /// <param name="endUtc">Ожидаемый конец в UTC.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Сохранённая бронь либо конфликт при отличающемся содержимом.</returns>
    private static async Task<BookingCalendarItem> ReturnIdempotentResultAsync(
        AppDbContext context,
        BookingEntity existing,
        CreateBookingCommand command,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        CancellationToken cancellationToken)
    {
        if (existing.RoomId != command.RoomId || existing.ClientName != command.ClientName ||
            existing.StartUtc != startUtc || existing.EndUtc != endUtc)
        {
            throw new BookingConflictException("booking.idempotencyConflict");
        }

        var roomName = await context.Rooms
            .Where(room => room.BusinessId == existing.BusinessId && room.Id == existing.RoomId)
            .Select(room => room.Name)
            .SingleAsync(cancellationToken);
        return ToCalendarItem(existing, roomName);
    }

    /// <summary>Блокирует строки залов по возрастанию идентификатора для согласования всех изменений.</summary>
    /// <param name="context">Контекст с активной транзакцией.</param>
    /// <param name="businessId">Идентификатор компании-владельца.</param>
    /// <param name="roomIds">Идентификаторы залов для блокировки.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Идентификаторы фактически заблокированных залов.</returns>
    private static async Task<HashSet<Guid>> LockRoomsAsync(
        AppDbContext context,
        Guid businessId,
        IEnumerable<Guid> roomIds,
        CancellationToken cancellationToken)
    {
        HashSet<Guid> locked = [];
        foreach (var roomId in roomIds.Distinct().Order())
        {
            Guid rowId = await context.Rooms.AsNoTracking()
                .Where(room => room.BusinessId == businessId && room.Id == roomId)
                .ForUpdate()
                .Select(room => room.Id)
                .SingleOrDefaultAsync(cancellationToken);
            if (rowId != Guid.Empty)
            {
                locked.Add(rowId);
            }
        }

        return locked;
    }

    /// <summary>Блокирует бронирование перед чтением его актуального зала и версии.</summary>
    /// <param name="context">Контекст с открытой транзакцией.</param>
    /// <param name="businessId">Идентификатор компании-владельца.</param>
    /// <param name="bookingId">Идентификатор блокируемой брони.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Идентификатор заблокированной брони или <see cref="Guid.Empty"/>, если она отсутствует.</returns>
    private static Task<Guid> LockBookingAsync(
        AppDbContext context,
        Guid businessId,
        Guid bookingId,
        CancellationToken cancellationToken)
    {
        return context.Bookings.AsNoTracking()
            .Where(booking => booking.BusinessId == businessId && booking.Id == bookingId)
            .ForUpdate()
            .Select(booking => booking.Id)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>Загружает семидневное расписание зала из текущей транзакции.</summary>
    /// <param name="context">Контекст базы данных.</param>
    /// <param name="businessId">Идентификатор компании-владельца.</param>
    /// <param name="roomId">Идентификатор зала.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Проверенное недельное расписание.</returns>
    private static async Task<WeeklySchedule> GetScheduleAsync(
        AppDbContext context,
        Guid businessId,
        Guid roomId,
        CancellationToken cancellationToken)
    {
        List<DailyWorkingHours> hours = await context.WorkingHours.AsNoTracking()
            .Where(item => item.BusinessId == businessId && item.RoomId == roomId)
            .OrderBy(item => item.Day)
            .Select(item => new DailyWorkingHours(item.Day, item.OpensAt, item.ClosesAt))
            .ToListAsync(cancellationToken);
        return WeeklySchedule.Create(hours);
    }

    /// <summary>Проверяет, что интервал полностью покрыт текущим расписанием зала.</summary>
    /// <param name="localStart">Локальное начало бронирования.</param>
    /// <param name="localEnd">Локальный конец бронирования.</param>
    /// <param name="schedule">Расписание зала.</param>
    /// <exception cref="BookingConflictException">Интервал выходит за рабочие часы.</exception>
    private static void EnsureScheduleCoverage(DateTime localStart, DateTime localEnd, WeeklySchedule schedule)
    {
        if (!BookingTimeRules.IsWithinSchedule(localStart, localEnd, schedule))
        {
            throw new BookingConflictException("booking.outsideWorkingHours");
        }
    }

    /// <summary>Проверяет пересечение с любым бронированием, занимающим время.</summary>
    /// <param name="context">Контекст базы данных.</param>
    /// <param name="businessId">Идентификатор компании-владельца.</param>
    /// <param name="roomId">Идентификатор зала.</param>
    /// <param name="startUtc">Начало проверяемого интервала.</param>
    /// <param name="endUtc">Исключительный конец проверяемого интервала.</param>
    /// <param name="exceptBookingId">Идентификатор брони, не участвующей в проверке переноса.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <exception cref="BookingConflictException">Найдено пересечение активных бронирований.</exception>
    private static async Task EnsureNoOverlapAsync(
        AppDbContext context,
        Guid businessId,
        Guid roomId,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        Guid? exceptBookingId,
        CancellationToken cancellationToken)
    {
        var overlaps = await context.Bookings.AnyAsync(
            booking => booking.BusinessId == businessId &&
                       booking.RoomId == roomId &&
                       booking.Status != BookingStatus.Cancelled &&
                       booking.StartUtc < endUtc && booking.EndUtc > startUtc &&
                       (exceptBookingId == null || booking.Id != exceptBookingId),
            cancellationToken);
        if (overlaps)
        {
            throw new BookingConflictException("booking.overlap");
        }
    }

    /// <summary>Получает часовой пояс компании или сообщает об отказе в доступе.</summary>
    /// <param name="context">Контекст базы данных.</param>
    /// <param name="businessId">Идентификатор компании.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Системный идентификатор часового пояса.</returns>
    private static async Task<TimeZoneInfo> GetBusinessTimeZoneAsync(
        AppDbContext context,
        Guid businessId,
        CancellationToken cancellationToken)
    {
        var timeZoneId = await GetBusinessTimeZoneIdAsync(context, businessId, cancellationToken);
        return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
    }

    /// <summary>Получает сохранённый идентификатор часового пояса компании.</summary>
    /// <param name="context">Контекст базы данных.</param>
    /// <param name="businessId">Идентификатор компании.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Идентификатор часового пояса.</returns>
    private static async Task<string> GetBusinessTimeZoneIdAsync(
        AppDbContext context,
        Guid businessId,
        CancellationToken cancellationToken) =>
        await context.Businesses
            .Where(business => business.Id == businessId)
            .Select(business => business.TimeZoneId)
            .SingleOrDefaultAsync(cancellationToken) ?? throw new BusinessAccessDeniedException();

    /// <summary>Проверяет членство пользователя с ролью администратора в компании.</summary>
    /// <param name="context">Контекст базы данных.</param>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста.</param>
    /// <param name="businessId">Идентификатор запрошенной компании.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <exception cref="BusinessAccessDeniedException">У пользователя нет административного членства.</exception>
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

    /// <summary>Проверяет ожидаемую версию загруженного бронирования.</summary>
    /// <param name="booking">Актуальная запись из базы данных.</param>
    /// <param name="expectedVersion">Версия, присланная вызывающей стороной.</param>
    /// <exception cref="BookingConflictException">Версия устарела.</exception>
    private static void EnsureExpectedVersion(BookingEntity booking, long expectedVersion)
    {
        if (booking.Version != expectedVersion)
        {
            throw new BookingConflictException("booking.versionConflict");
        }
    }

    /// <summary>Преобразует сущность и имя зала в календарную модель.</summary>
    /// <param name="booking">Сохранённое бронирование.</param>
    /// <param name="roomName">Отображаемое название зала.</param>
    /// <returns>Модель календаря.</returns>
    private static BookingCalendarItem ToCalendarItem(BookingEntity booking, string roomName)
    {
        return new BookingCalendarItem(booking.Id, booking.RoomId, roomName, booking.ClientName, booking.StartUtc, booking.EndUtc,
            booking.Status, booking.Version);
    }

    /// <summary>Извлекает исключение PostgreSQL из ошибки сохранения EF Core.</summary>
    /// <param name="exception">Ошибка сохранения.</param>
    /// <returns>Первое внутреннее исключение PostgreSQL или <see langword="null"/>.</returns>
    private static PostgresException? GetPostgresException(DbUpdateException exception)
    {
        return exception.InnerException as PostgresException;
    }
}