using EntityFrameworkCore.Locking;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Integrations;
using RentalBooking.Core.Pricing;
using RentalBooking.Infrastructure.Persistence;
using System.Text.Json;

namespace RentalBooking.Infrastructure.Bookings;

/// <summary>Реализует календарь бронирований с проверкой связи пользователя и компании, блокировками залов и транзакциями PostgreSQL.</summary>
/// <param name="contextFactory">Фабрика короткоживущих контекстов базы данных.</param>
public sealed class EfBookingStore(IDbContextFactory<AppDbContext> contextFactory) : IBookingStore, IPricingStore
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
    public async Task<TariffPlan> GetTariffPlanForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, businessId, cancellationToken);
        var lockedIds = await LockRoomsAsync(context, businessId, [roomId], cancellationToken);
        if (lockedIds.Count != 1)
        {
            throw new BusinessAccessDeniedException();
        }

        var room = await context.Rooms.SingleAsync(
            candidate => candidate.BusinessId == businessId && candidate.Id == roomId,
            cancellationToken);
        var plan = await GetTariffPlanAsync(context, room, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return plan;
    }

    /// <inheritdoc />
    public async Task<TariffPlan> SaveTariffPlanForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        long expectedVersion,
        TariffPlan plan,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, businessId, cancellationToken);
        var lockedIds = await LockRoomsAsync(context, businessId, [roomId], cancellationToken);
        if (lockedIds.Count != 1)
        {
            throw new BusinessAccessDeniedException();
        }

        var room = await context.Rooms.SingleAsync(
            candidate => candidate.BusinessId == businessId && candidate.Id == roomId,
            cancellationToken);
        if (expectedVersion < 0 || expectedVersion == long.MaxValue ||
            room.TariffVersion != expectedVersion || plan.Version != expectedVersion + 1)
        {
            throw new TariffConflictException("pricing.versionConflict");
        }

        var existingRules = await context.TariffRules
            .Where(rule => rule.BusinessId == businessId && rule.RoomId == roomId)
            .ToListAsync(cancellationToken);
        var existingCategories = await context.TariffCategories
            .Where(category => category.BusinessId == businessId && category.RoomId == roomId)
            .ToListAsync(cancellationToken);
        context.TariffRules.RemoveRange(existingRules);
        context.TariffCategories.RemoveRange(existingCategories);
        await context.SaveChangesAsync(cancellationToken);

        context.TariffCategories.AddRange(plan.Categories.Select(category => new TariffCategoryEntity
        {
            BusinessId = businessId,
            RoomId = roomId,
            Id = category.Id,
            Name = category.Name,
            MinimumDurationMinutes = category.MinimumDurationMinutes
        }));
        context.TariffRules.AddRange(plan.Rules.Select(rule => new TariffRuleEntity
        {
            BusinessId = businessId,
            RoomId = roomId,
            CategoryId = rule.CategoryId,
            Day = rule.Day,
            StartMinute = rule.StartMinute,
            EndMinute = rule.EndMinute,
            HourlyRate = rule.HourlyRate
        }));
        room.TariffVersion = plan.Version;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return plan;
    }

    /// <inheritdoc />
    public async Task<PriceQuote> CalculateQuoteForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid roomId,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, businessId, cancellationToken);
        var lockedIds = await LockRoomsAsync(context, businessId, [roomId], cancellationToken);
        if (lockedIds.Count != 1)
        {
            throw new BusinessAccessDeniedException();
        }

        var room = await context.Rooms.SingleAsync(
            candidate => candidate.BusinessId == businessId && candidate.Id == roomId,
            cancellationToken);
        var plan = await GetTariffPlanAsync(context, room, cancellationToken);
        var timeZone = await GetBusinessTimeZoneAsync(context, businessId, cancellationToken);
        PriceQuote quote = PriceCalculator.Calculate(startUtc, endUtc, timeZone, plan);
        await transaction.CommitAsync(cancellationToken);
        return quote;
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
        return await CreateBookingWithinTransactionAsync(context, transaction, userId, null, command, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<BookingCalendarItem> CreateForCustomerAsync(
        Guid userId,
        CreatePublicBookingCommand command,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var businessId = await context.Businesses.AsNoTracking()
            .Where(business => business.Slug == command.BusinessSlug)
            .Select(business => business.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (businessId == Guid.Empty)
        {
            throw new BookingConflictException("public.businessNotFound");
        }

        var bookingCommand = new CreateBookingCommand(
            businessId,
            command.RoomId,
            command.ClientName,
            command.LocalStart,
            command.LocalEnd,
            command.StartUtcOffset,
            command.EndUtcOffset,
            command.IdempotencyKey,
            command.ExpectedTariffVersion);
        return await CreateBookingWithinTransactionAsync(context, transaction, userId, userId, bookingCommand, cancellationToken);
    }

    /// <summary>Проверяет и атомарно создаёт административную или клиентскую бронь.</summary>
    /// <param name="context">Контекст с открытой транзакцией.</param>
    /// <param name="transaction">Транзакция бронирования.</param>
    /// <param name="createdByUserId">Идентификатор пользователя, выполнившего создание.</param>
    /// <param name="clientUserId">Идентификатор владельца-клиента либо <see langword="null"/> для старого административного сценария.</param>
    /// <param name="command">Проверенные данные брони без доверенной идентичности.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Созданная бронь или сохранённый результат идемпотентного повтора.</returns>
    private async Task<BookingCalendarItem> CreateBookingWithinTransactionAsync(
        AppDbContext context,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        Guid createdByUserId,
        Guid? clientUserId,
        CreateBookingCommand command,
        CancellationToken cancellationToken)
    {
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
            EnsureIdempotentOwner(existing, createdByUserId, clientUserId);
            return await ReturnIdempotentResultAsync(context, existing, command, startUtc, endUtc, cancellationToken);
        }

        var lockedIds = await LockRoomsAsync(context, command.BusinessId, [command.RoomId], cancellationToken);
        if (lockedIds.Count != 1)
        {
            throw new BusinessAccessDeniedException();
        }

        existing = await context.Bookings.AsNoTracking().SingleOrDefaultAsync(
            booking => booking.BusinessId == command.BusinessId && booking.IdempotencyKey == command.IdempotencyKey,
            cancellationToken);
        if (existing is not null)
        {
            EnsureIdempotentOwner(existing, createdByUserId, clientUserId);
            return await ReturnIdempotentResultAsync(context, existing, command, startUtc, endUtc, cancellationToken);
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
        var tariffPlan = await GetTariffPlanAsync(context, room, cancellationToken);
        var quote = PriceCalculator.Calculate(startUtc, endUtc, timeZone, tariffPlan);
        EnsureQuoteConfirmed(command.ExpectedTariffVersion, quote);

        var bookingId = Guid.NewGuid();
        var priceSegments = CreatePriceSegments(command.BusinessId, bookingId, quote, tariffPlan);
        var booking = new BookingEntity
        {
            Id = bookingId,
            BusinessId = command.BusinessId,
            RoomId = room.Id,
            CreatedByUserId = createdByUserId,
            ClientUserId = clientUserId,
            ClientName = command.ClientName,
            StartUtc = startUtc,
            EndUtc = endUtc,
            Status = BookingStatus.Confirmed,
            Version = 1,
            IdempotencyKey = command.IdempotencyKey,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            TotalPrice = quote.Total,
            PriceCurrency = quote.Currency,
            TariffVersion = quote.TariffVersion
        };
        context.Bookings.Add(booking);
        context.BookingPriceSegments.AddRange(priceSegments);
        context.OutboxMessages.Add(CreateOutboxMessage(booking, "booking.created"));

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

            EnsureIdempotentOwner(duplicate, createdByUserId, clientUserId);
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
        var tariffPlan = await GetTariffPlanAsync(context, room, cancellationToken);
        var quote = PriceCalculator.Calculate(startUtc, endUtc, timeZone, tariffPlan);
        EnsureQuoteConfirmed(command.ExpectedTariffVersion, quote);
        var priorPriceSegments = await context.BookingPriceSegments
            .Where(segment => segment.BusinessId == command.BusinessId && segment.BookingId == booking.Id)
            .ToListAsync(cancellationToken);
        context.BookingPriceSegments.RemoveRange(priorPriceSegments);
        var priceSegments = CreatePriceSegments(command.BusinessId, booking.Id, quote, tariffPlan);

        booking.RoomId = room.Id;
        booking.StartUtc = startUtc;
        booking.EndUtc = endUtc;
        booking.Version++;
        booking.TotalPrice = quote.Total;
        booking.PriceCurrency = quote.Currency;
        booking.TariffVersion = quote.TariffVersion;
        context.BookingPriceSegments.AddRange(priceSegments);
        context.OutboxMessages.Add(CreateOutboxMessage(booking, "booking.updated"));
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
        context.OutboxMessages.Add(CreateOutboxMessage(booking, "booking.cancelled"));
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

    /// <inheritdoc />
    public async Task<PublicBusinessAvailability> GetPublicAvailabilityAsync(
        string businessSlug,
        DateOnly localDate,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var business = await context.Businesses.AsNoTracking()
            .Where(candidate => candidate.Slug == businessSlug)
            .Select(candidate => new { candidate.Id, candidate.Name, candidate.Slug, candidate.TimeZoneId })
            .SingleOrDefaultAsync(cancellationToken) ?? throw new BookingConflictException("public.businessNotFound");
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(business.TimeZoneId);
        var startUtc = BookingTimeRules.GetDateStartUtc(localDate, timeZone);
        var endUtc = BookingTimeRules.GetDateStartUtc(localDate.AddDays(1), timeZone);
        var rooms = await context.Rooms.AsNoTracking()
            .Where(room => room.BusinessId == business.Id && room.IsActive)
            .OrderBy(room => room.Name)
            .Select(room => new { room.Id, room.Name })
            .ToListAsync(cancellationToken);
        var roomIds = rooms.Select(room => room.Id).ToArray();
        if (roomIds.Length == 0)
        {
            return new PublicBusinessAvailability(business.Name, business.Slug, business.TimeZoneId, localDate, []);
        }

        var schedules = await context.WorkingHours.AsNoTracking()
            .Where(hours => hours.BusinessId == business.Id && roomIds.Contains(hours.RoomId) &&
                            hours.Day == localDate.DayOfWeek)
            .ToListAsync(cancellationToken);
        var occupied = await context.Bookings.AsNoTracking()
            .Where(booking => booking.BusinessId == business.Id && roomIds.Contains(booking.RoomId) &&
                              booking.Status != BookingStatus.Cancelled && booking.StartUtc < endUtc && booking.EndUtc > startUtc)
            .Select(booking => new { booking.RoomId, booking.StartUtc, booking.EndUtc })
            .ToListAsync(cancellationToken);

        return new PublicBusinessAvailability(
            business.Name,
            business.Slug,
            business.TimeZoneId,
            localDate,
            [.. rooms.Select(room =>
            {
                var schedule = schedules.SingleOrDefault(hours => hours.RoomId == room.Id);
                var intervals = occupied
                    .Where(booking => booking.RoomId == room.Id)
                    .Select(booking => new PublicBusyInterval(
                        booking.StartUtc < startUtc ? startUtc : booking.StartUtc,
                        booking.EndUtc > endUtc ? endUtc : booking.EndUtc))
                    .OrderBy(interval => interval.StartUtc)
                    .ToArray();
                return new PublicRoomAvailability(room.Id, room.Name, schedule?.OpensAt, schedule?.ClosesAt, intervals);
            })]);
    }

    /// <inheritdoc />
    public async Task<PriceQuote> CalculatePublicQuoteAsync(
        PublicPriceQuoteRequest request,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var businessId = await context.Businesses.AsNoTracking()
            .Where(business => business.Slug == request.BusinessSlug)
            .Select(business => business.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (businessId == Guid.Empty)
        {
            throw new BookingConflictException("public.businessNotFound");
        }

        var lockedIds = await LockRoomsAsync(context, businessId, [request.RoomId], cancellationToken);
        if (lockedIds.Count != 1)
        {
            throw new BusinessAccessDeniedException();
        }

        var room = await context.Rooms.SingleAsync(
            candidate => candidate.BusinessId == businessId && candidate.Id == request.RoomId,
            cancellationToken);
        if (!room.IsActive)
        {
            throw new BookingConflictException("booking.roomInactive");
        }

        var timeZone = await GetBusinessTimeZoneAsync(context, businessId, cancellationToken);
        var (startUtc, endUtc) = BookingTimeRules.ResolveRange(
            request.LocalStart,
            request.LocalEnd,
            request.StartUtcOffset,
            request.EndUtcOffset,
            timeZone);
        var schedule = await GetScheduleAsync(context, businessId, room.Id, cancellationToken);
        EnsureScheduleCoverage(request.LocalStart, request.LocalEnd, schedule);
        await EnsureNoOverlapAsync(context, businessId, room.Id, startUtc, endUtc, null, cancellationToken);
        var tariffPlan = await GetTariffPlanAsync(context, room, cancellationToken);
        var quote = PriceCalculator.Calculate(startUtc, endUtc, timeZone, tariffPlan);
        await transaction.CommitAsync(cancellationToken);
        return quote;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CustomerBookingSummary>> GetBookingsForCustomerAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await context.Bookings.AsNoTracking()
            .Where(booking => booking.ClientUserId == userId)
            .Join(context.Businesses.AsNoTracking(), booking => booking.BusinessId, business => business.Id,
                (booking, business) => new { booking, business })
            .Join(context.Rooms.AsNoTracking(), pair => new { pair.booking.BusinessId, pair.booking.RoomId },
                room => new { room.BusinessId, RoomId = room.Id }, (pair, room) => new
                {
                    pair.booking.Id,
                    BusinessName = pair.business.Name,
                    BusinessSlug = pair.business.Slug,
                    BusinessTimeZoneId = pair.business.TimeZoneId,
                    RoomName = room.Name,
                    pair.booking.StartUtc,
                    pair.booking.EndUtc,
                    pair.booking.Status,
                    pair.booking.Version,
                    pair.booking.TotalPrice,
                    pair.booking.PriceCurrency
                })
            .OrderByDescending(row => row.StartUtc)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(row => new CustomerBookingSummary(
            row.Id,
            row.BusinessName,
            row.BusinessSlug,
            row.BusinessTimeZoneId,
            row.RoomName,
            row.StartUtc,
            row.EndUtc,
            row.Status,
            row.Version,
            row.TotalPrice,
            row.PriceCurrency))];
    }

    /// <inheritdoc />
    public async Task CancelForCustomerAsync(
        Guid userId,
        CancelCustomerBookingCommand command,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var lockedBooking = await context.Bookings.AsNoTracking()
            .Where(booking => booking.Id == command.BookingId && booking.ClientUserId == userId)
            .ForUpdate()
            .Select(booking => new { booking.Id, booking.BusinessId })
            .SingleOrDefaultAsync(cancellationToken);
        if (lockedBooking is null)
        {
            throw new BusinessAccessDeniedException();
        }

        var booking = await context.Bookings.SingleAsync(
            candidate => candidate.Id == lockedBooking.Id && candidate.ClientUserId == userId,
            cancellationToken);
        var lockedRoomIds = await LockRoomsAsync(context, booking.BusinessId, [booking.RoomId], cancellationToken);
        if (lockedRoomIds.Count != 1)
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
        context.OutboxMessages.Add(CreateOutboxMessage(booking, "booking.cancelled"));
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

    /// <summary>Создаёт неизменяемый снимок интеграционного события для текущей транзакции брони.</summary>
    /// <param name="booking">Актуальное состояние брони после изменения.</param>
    /// <param name="eventType">Стабильный машинный тип события.</param>
    /// <returns>Запись, которая фиксируется вместе с бронированием.</returns>
    private static OutboxMessageEntity CreateOutboxMessage(BookingEntity booking, string eventType)
    {
        var eventId = Guid.NewGuid();
        var occurredAt = DateTimeOffset.UtcNow;
        var payload = JsonSerializer.SerializeToElement(new
        {
            businessId = booking.BusinessId,
            roomId = booking.RoomId,
            startUtc = booking.StartUtc,
            endUtc = booking.EndUtc,
            status = booking.Status.ToString(),
            totalPrice = booking.TotalPrice,
            currency = booking.PriceCurrency
        });
        var envelope = new IntegrationEventEnvelope(
            1,
            eventId,
            eventType,
            occurredAt,
            booking.Id,
            booking.Version,
            payload);

        return new OutboxMessageEntity
        {
            EventId = eventId,
            BusinessId = booking.BusinessId,
            BookingId = booking.Id,
            BookingVersion = booking.Version,
            EventType = eventType,
            EventJson = JsonSerializer.Serialize(envelope, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            Status = OutboxDeliveryStatus.Pending,
            OccurredAtUtc = occurredAt,
            AvailableAtUtc = occurredAt
        };
    }

    /// <summary>Не позволяет повторному ключу раскрыть бронь другого пользователя или владельца.</summary>
    /// <param name="existing">Существующая бронь с таким же ключом.</param>
    /// <param name="createdByUserId">Доверенный идентификатор пользователя исходного запроса.</param>
    /// <param name="clientUserId">Доверенный идентификатор владельца клиентской брони.</param>
    /// <exception cref="BookingConflictException">Ключ принадлежит другому запросу или пользователю.</exception>
    private static void EnsureIdempotentOwner(BookingEntity existing, Guid createdByUserId, Guid? clientUserId)
    {
        if (existing.CreatedByUserId != createdByUserId || existing.ClientUserId != clientUserId)
        {
            throw new BookingConflictException("booking.idempotencyConflict");
        }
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

    /// <summary>Загружает категории и ставки зала в одну версионированную тарифную сетку.</summary>
    /// <param name="context">Контекст базы данных.</param>
    /// <param name="room">Заблокированная строка зала с актуальной версией сетки.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Тарифный план зала.</returns>
    private static async Task<TariffPlan> GetTariffPlanAsync(
        AppDbContext context,
        RoomEntity room,
        CancellationToken cancellationToken)
    {
        var currency = await context.Businesses.AsNoTracking()
            .Where(business => business.Id == room.BusinessId)
            .Select(business => business.Currency)
            .SingleOrDefaultAsync(cancellationToken) ?? throw new BusinessAccessDeniedException();
        List<TariffCategory> categories = await context.TariffCategories.AsNoTracking()
            .Where(category => category.BusinessId == room.BusinessId && category.RoomId == room.Id)
            .OrderBy(category => category.MinimumDurationMinutes)
            .Select(category => new TariffCategory(category.Id, category.Name, category.MinimumDurationMinutes))
            .ToListAsync(cancellationToken);
        List<TariffRule> rules = await context.TariffRules.AsNoTracking()
            .Where(rule => rule.BusinessId == room.BusinessId && rule.RoomId == room.Id)
            .OrderBy(rule => rule.Day)
            .ThenBy(rule => rule.StartMinute)
            .Select(rule => new TariffRule(rule.CategoryId, rule.Day, rule.StartMinute, rule.EndMinute, rule.HourlyRate))
            .ToListAsync(cancellationToken);

        return new TariffPlan(room.TariffVersion, currency, categories, rules);
    }

    /// <summary>Создаёт неизменяемые детали расчёта для снимка бронирования.</summary>
    /// <param name="businessId">Идентификатор компании-владельца снимка.</param>
    /// <param name="bookingId">Идентификатор бронирования-владельца снимка.</param>
    /// <param name="quote">Подтверждённое предложение.</param>
    /// <param name="plan">План, из которого получены названия категорий.</param>
    /// <returns>Снимки сегментов в исходном порядке.</returns>
    private static List<BookingPriceSegmentEntity> CreatePriceSegments(
        Guid businessId,
        Guid bookingId,
        PriceQuote quote,
        TariffPlan plan)
    {
        var categoryNames = plan.Categories.ToDictionary(category => category.Id, category => category.Name);
        return [.. quote.Segments.Select((segment, sequence) => new BookingPriceSegmentEntity
        {
            BusinessId = businessId,
            BookingId = bookingId,
            Sequence = sequence,
            StartUtc = segment.StartUtc,
            EndUtc = segment.EndUtc,
            CategoryId = segment.CategoryId,
            CategoryName = categoryNames[segment.CategoryId],
            Day = segment.Day,
            HourlyRate = segment.HourlyRate,
            Amount = segment.Amount
        })];
    }

    /// <summary>Проверяет, что клиент подтверждает именно текущую версию показанного предложения.</summary>
    /// <param name="expectedTariffVersion">Версия предложения, которую подтвердил пользователь.</param>
    /// <param name="quote">Пересчитанное предложение под блокировкой зала.</param>
    /// <exception cref="PriceConfirmationRequiredException">Нет подтверждённой версии или тарифная сетка изменилась.</exception>
    private static void EnsureQuoteConfirmed(long? expectedTariffVersion, PriceQuote quote)
    {
        if (expectedTariffVersion != quote.TariffVersion)
        {
            throw new PriceConfirmationRequiredException(quote);
        }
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
            booking.Status, booking.Version, booking.TotalPrice, booking.PriceCurrency);
    }

    /// <summary>Извлекает исключение PostgreSQL из ошибки сохранения EF Core.</summary>
    /// <param name="exception">Ошибка сохранения.</param>
    /// <returns>Первое внутреннее исключение PostgreSQL или <see langword="null"/>.</returns>
    private static PostgresException? GetPostgresException(DbUpdateException exception)
    {
        return exception.InnerException as PostgresException;
    }
}