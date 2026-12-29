using Microsoft.EntityFrameworkCore;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Identity;
using RentalBooking.Core.Pricing;
using RentalBooking.Infrastructure.Bookings;
using RentalBooking.Infrastructure.Businesses;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.IntegrationTests;

/// <summary>Проверяет конкурентные и tenant-safe операции бронирования на настоящем PostgreSQL.</summary>
/// <param name="fixture">Фикстура с мигрированной базой PostgreSQL 17.</param>
public sealed class BookingPersistenceTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    /// <summary>Сериализует конкурирующие пересекающиеся запросы, сохраняя ровно одну бронь.</summary>
    [Fact]
    public async Task ConcurrentOverlappingCreatesLeaveSingleBooking()
    {
        var tenant = await CreateTenantAsync();
        var service = new BookingService(new EfBookingStore(fixture.ContextFactory));
        var firstCommand = CreateCommand(tenant, "First client", new TimeOnly(9, 0), new TimeOnly(10, 0));
        var secondCommand = CreateCommand(tenant, "Second client", new TimeOnly(9, 30), new TimeOnly(10, 30));

        BookingCalendarItem?[] results = await Task.WhenAll(
            TryCreateAsync(service, tenant.UserId, firstCommand),
            TryCreateAsync(service, tenant.UserId, secondCommand));

        Assert.Single(results, result => result is not null);
        Assert.Single(results, result => result is null);
        IReadOnlyList<BookingCalendarItem> calendar = await service.GetCalendarAsync(tenant.UserId, tenant.Business.Id, new DateOnly(2026, 1, 5), 1);
        Assert.Single(calendar);
    }

    /// <summary>Позволяет соседние границы, возвращает идемпотентный результат и отклоняет обход сервиса.</summary>
    [Fact]
    public async Task AdjacentBookingsAreAllowedAndIdempotencyIsStable()
    {
        var tenant = await CreateTenantAsync();
        var service = new BookingService(new EfBookingStore(fixture.ContextFactory));
        var firstCommand = CreateCommand(tenant, "Client", new TimeOnly(9, 0), new TimeOnly(10, 0));
        var first = await service.CreateAsync(tenant.UserId, firstCommand);
        var duplicate = await service.CreateAsync(tenant.UserId, firstCommand);
        var adjacent = await service.CreateAsync(
            tenant.UserId,
            CreateCommand(tenant, "Next client", new TimeOnly(10, 0), new TimeOnly(11, 0)));

        Assert.Equal(first.Id, duplicate.Id);
        Assert.Equal(first.Version, duplicate.Version);
        Assert.NotEqual(first.Id, adjacent.Id);

        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        context.Bookings.AddRange(
            NewEntity(tenant, Guid.NewGuid(), "Direct first", "direct-first", 12, 13),
            NewEntity(tenant, Guid.NewGuid(), "Direct overlap", "direct-overlap", 12, 13));
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    /// <summary>Защищает перенос версией, отменяет бронь и после отмены освобождает исходный интервал.</summary>
    [Fact]
    public async Task MoveUsesVersionAndCancelReleasesTheInterval()
    {
        var tenant = await CreateTenantAsync();
        var service = new BookingService(new EfBookingStore(fixture.ContextFactory));
        var initial = await service.CreateAsync(
            tenant.UserId,
            CreateCommand(tenant, "Client", new TimeOnly(9, 0), new TimeOnly(10, 0)));
        var moved = await service.MoveAsync(tenant.UserId, new MoveBookingCommand(
            tenant.Business.Id,
            initial.Id,
            tenant.Room.Id,
            Local(11, 0),
            Local(12, 0),
            null,
            null,
            initial.Version,
            tenant.TariffVersion));

        Assert.Equal(initial.Version + 1, moved.Version);
        var staleException = await Assert.ThrowsAsync<BookingConflictException>(() => service.MoveAsync(
            tenant.UserId,
            new MoveBookingCommand(
                tenant.Business.Id,
                initial.Id,
                tenant.Room.Id,
                Local(12, 0),
                Local(13, 0),
                null,
                null,
                initial.Version,
                tenant.TariffVersion)));
        Assert.Equal("booking.versionConflict", staleException.Code);

        await service.CancelAsync(
            tenant.UserId,
            new CancelBookingCommand(tenant.Business.Id, initial.Id, moved.Version));
        var replacement = await service.CreateAsync(
            tenant.UserId,
            CreateCommand(tenant, "Replacement", new TimeOnly(9, 0), new TimeOnly(10, 0)));

        Assert.NotEqual(initial.Id, replacement.Id);
        IReadOnlyList<BookingCalendarItem> calendar = await service.GetCalendarAsync(tenant.UserId, tenant.Business.Id, new DateOnly(2026, 1, 5), 1);
        Assert.Equal(BookingStatus.Cancelled, Assert.Single(calendar, item => item.Id == initial.Id).Status);
    }

    /// <summary>Сериализует одновременные переносы одной брони и отклоняет повторно использованную версию.</summary>
    [Fact]
    public async Task ConcurrentMovesOfSameBookingAcceptOnlyOneVersion()
    {
        var tenant = await CreateTenantAsync();
        var service = new BookingService(new EfBookingStore(fixture.ContextFactory));
        var initial = await service.CreateAsync(
            tenant.UserId,
            CreateCommand(tenant, "Client", new TimeOnly(9, 0), new TimeOnly(10, 0)));
        var firstMove = new MoveBookingCommand(
            tenant.Business.Id,
            initial.Id,
            tenant.Room.Id,
            Local(11, 0),
            Local(12, 0),
            null,
            null,
            initial.Version,
            tenant.TariffVersion);
        var secondMove = firstMove with { LocalStart = Local(12, 0), LocalEnd = Local(13, 0) };

        var results = await Task.WhenAll(
            TryMoveAsync(service, tenant.UserId, firstMove),
            TryMoveAsync(service, tenant.UserId, secondMove));

        Assert.Single(results, result => result);
        Assert.Single(results, result => !result);
    }

    /// <summary>Запрещает изменение расписания, которое исключило бы незакрытое бронирование.</summary>
    [Fact]
    public async Task ScheduleCannotBeNarrowedAroundActiveBooking()
    {
        var tenant = await CreateTenantAsync();
        var bookingService = new BookingService(new EfBookingStore(fixture.ContextFactory));
        await bookingService.CreateAsync(
            tenant.UserId,
            CreateCommand(tenant, "Client", new TimeOnly(9, 0), new TimeOnly(10, 0)));
        var businessStore = new EfBusinessManagementStore(fixture.ContextFactory);
        var management = new BusinessManagementService(businessStore);
        DailyWorkingHours[] narrowerHours = CreateOpenSchedule(new TimeOnly(10, 0), new TimeOnly(18, 0));

        var exception = await Assert.ThrowsAsync<BookingConflictException>(() => management.SaveRoomAsync(
            tenant.UserId,
            tenant.Business.Id,
            tenant.Room.Id,
            tenant.Room.Name,
            narrowerHours));

        Assert.Equal("schedule.activeBookings", exception.Code);
        var persistedRoom = Assert.Single(await management.GetRoomsAsync(tenant.UserId, tenant.Business.Id));
        Assert.Equal(new TimeOnly(9, 0), persistedRoom.WorkingHours[(int) DayOfWeek.Monday].OpensAt);
    }

    /// <summary>Ограничивает чтение календаря членством пользователя в компании.</summary>
    [Fact]
    public async Task CalendarCannotBeReadByAnotherTenant()
    {
        var tenant = await CreateTenantAsync();
        var otherTenant = await CreateTenantAsync();
        var service = new BookingService(new EfBookingStore(fixture.ContextFactory));

        await Assert.ThrowsAsync<BusinessAccessDeniedException>(() => service.GetCalendarAsync(
            otherTenant.UserId,
            tenant.Business.Id,
            new DateOnly(2026, 1, 5),
            1));
    }

    /// <summary>Сохраняет подтверждённую сумму и сегменты независимо от последующего изменения тарифов.</summary>
    [Fact]
    public async Task BookingRetainsPriceSnapshotAfterTariffChange()
    {
        var tenant = await CreateTenantAsync();
        var store = new EfBookingStore(fixture.ContextFactory);
        var bookingService = new BookingService(store);
        var pricing = new PricingService(store);
        var booking = await bookingService.CreateAsync(
            tenant.UserId,
            CreateCommand(tenant, "Snapshot client", new TimeOnly(9, 0), new TimeOnly(10, 0)));
        TariffPlan current = await pricing.GetTariffPlanAsync(tenant.UserId, tenant.Business.Id, tenant.Room.Id);

        TariffPlan updated = await pricing.SaveTariffPlanAsync(
            tenant.UserId,
            tenant.Business.Id,
            tenant.Room.Id,
            current.Version,
            current.Categories,
            CreateTariffRules(Assert.Single(current.Categories).Id, 1200m));

        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        var savedBooking = await context.Bookings.SingleAsync(item => item.Id == booking.Id);
        var savedSegment = await context.BookingPriceSegments.SingleAsync(item => item.BookingId == booking.Id);
        Assert.Equal(600m, savedBooking.TotalPrice);
        Assert.Equal(tenant.TariffVersion, savedBooking.TariffVersion);
        Assert.Equal(600m, savedSegment.HourlyRate);
        Assert.Equal(1200m, updated.Rules[0].HourlyRate);
    }

    /// <summary>Сериализует сохранение тарифа и бронирования блокировкой одной и той же строки зала.</summary>
    [Fact]
    public async Task ConcurrentTariffChangeCannotCommitAnUnconfirmedPrice()
    {
        var tenant = await CreateTenantAsync();
        var store = new EfBookingStore(fixture.ContextFactory);
        var bookingService = new BookingService(store);
        var pricing = new PricingService(store);
        var command = CreateCommand(tenant, "Concurrent client", new TimeOnly(9, 0), new TimeOnly(10, 0));
        var createTask = CreateUnlessOfferChangedAsync(bookingService, tenant.UserId, command);
        var current = await pricing.GetTariffPlanAsync(tenant.UserId, tenant.Business.Id, tenant.Room.Id);
        Task<TariffPlan> updateTask = pricing.SaveTariffPlanAsync(
            tenant.UserId,
            tenant.Business.Id,
            tenant.Room.Id,
            current.Version,
            current.Categories,
            CreateTariffRules(Assert.Single(current.Categories).Id, 1200m));

        await Task.WhenAll(createTask, updateTask);
        var created = await createTask;
        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        var persistedBooking = await context.Bookings.SingleOrDefaultAsync(item => item.IdempotencyKey == command.IdempotencyKey);
        if (created is null)
        {
            Assert.Null(persistedBooking);
        }
        else
        {
            Assert.Equal(600m, persistedBooking?.TotalPrice);
            Assert.Equal(tenant.TariffVersion, persistedBooking?.TariffVersion);
        }
    }

    /// <summary>Не раскрывает тарифный план другому арендатору через клиентский идентификатор зала.</summary>
    [Fact]
    public async Task TariffPlanCannotBeReadByAnotherTenant()
    {
        var tenant = await CreateTenantAsync();
        var otherTenant = await CreateTenantAsync();
        var pricing = new PricingService(new EfBookingStore(fixture.ContextFactory));

        await Assert.ThrowsAsync<BusinessAccessDeniedException>(() => pricing.GetTariffPlanAsync(
            otherTenant.UserId,
            tenant.Business.Id,
            tenant.Room.Id));
    }

    /// <summary>Создаёт независимую тестовую компанию с расписанием зала на каждый день недели.</summary>
    /// <returns>Пользователь-владелец, компания и активный зал.</returns>
    private async Task<TestTenant> CreateTenantAsync()
    {
        var phone = $"+1{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}";
        var store = new EfBusinessManagementStore(fixture.ContextFactory);
        var accounts = new UserAccountService(store);
        var management = new BusinessManagementService(store);
        var userId = await accounts.GetOrCreateAsync(phone);
        var business = await management.CreateBusinessAsync(userId, $"Booking {Guid.NewGuid():N}", "Europe/Moscow");
        var schedule = WeeklySchedule.Create(CreateOpenSchedule(new TimeOnly(9, 0), new TimeOnly(18, 0)));
        var room = await management.SaveRoomAsync(userId, business.Id, null, "Main room", schedule.Days);
        var category = new TariffCategory(Guid.NewGuid(), "Часовая", 0);
        var pricing = new PricingService(new EfBookingStore(fixture.ContextFactory));
        await pricing.SaveTariffPlanAsync(userId, business.Id, room.Id, 0, [category], CreateTariffRules(category.Id, 600m));
        return new TestTenant(userId, business, room, 1);
    }

    /// <summary>Создаёт команду бронирования на фиксированный понедельник для повторяемых проверок.</summary>
    /// <param name="tenant">Владелец бронирования.</param>
    /// <param name="clientName">Имя клиента.</param>
    /// <param name="start">Локальное начало.</param>
    /// <param name="end">Локальное окончание.</param>
    /// <returns>Команда с новым уникальным ключом идемпотентности.</returns>
    private static CreateBookingCommand CreateCommand(TestTenant tenant, string clientName, TimeOnly start, TimeOnly end) =>
        new(
            tenant.Business.Id,
            tenant.Room.Id,
            clientName,
            new DateTime(2026, 1, 5, start.Hour, start.Minute, 0, DateTimeKind.Unspecified),
            new DateTime(2026, 1, 5, end.Hour, end.Minute, 0, DateTimeKind.Unspecified),
            null,
            null,
            Guid.NewGuid().ToString("N"),
            tenant.TariffVersion);

    /// <summary>Создаёт одинаковое покрытие рабочих часов на всю неделю по заданной ставке.</summary>
    /// <param name="categoryId">Идентификатор категории тарифа.</param>
    /// <param name="hourlyRate">Ставка в рублях за час.</param>
    /// <returns>Семь непрерывных правил тарифа.</returns>
    private static IReadOnlyList<TariffRule> CreateTariffRules(Guid categoryId, decimal hourlyRate)
    {
        return [.. Enum.GetValues<DayOfWeek>().Select(day => new TariffRule(
            categoryId,
            day,
            9 * 60,
            18 * 60,
            hourlyRate))];
    }

    /// <summary>Создаёт семь одинаковых открытых интервалов для недельного расписания.</summary>
    /// <param name="opensAt">Локальное время открытия.</param>
    /// <param name="closesAt">Локальное время закрытия.</param>
    /// <returns>Массив рабочих часов по дням недели.</returns>
    private static DailyWorkingHours[] CreateOpenSchedule(TimeOnly opensAt, TimeOnly closesAt)
    {
        return [.. Enum.GetValues<DayOfWeek>().Select(day => new DailyWorkingHours(day, opensAt, closesAt))];
    }

    /// <summary>Пытается создать бронь и возвращает <see langword="null"/> только для ожидаемого конфликта интервалов.</summary>
    /// <param name="service">Сценарий бронирования.</param>
    /// <param name="userId">Идентификатор администратора.</param>
    /// <param name="command">Команда создания.</param>
    /// <returns>Созданная бронь либо <see langword="null"/> при занятом интервале.</returns>
    private static async Task<BookingCalendarItem?> TryCreateAsync(
        BookingService service,
        Guid userId,
        CreateBookingCommand command)
    {
        try
        {
            return await service.CreateAsync(userId, command);
        }
        catch (BookingConflictException)
        {
            return null;
        }
    }

    /// <summary>Пытается перенести бронь и возвращает <see langword="false"/> только при ожидаемом конфликте версии.</summary>
    /// <param name="service">Сценарий бронирования.</param>
    /// <param name="userId">Идентификатор администратора.</param>
    /// <param name="command">Команда переноса.</param>
    /// <returns><see langword="true"/> при успешном переносе или <see langword="false"/> при конфликте версии.</returns>
    private static async Task<bool> TryMoveAsync(BookingService service, Guid userId, MoveBookingCommand command)
    {
        try
        {
            await service.MoveAsync(userId, command);
            return true;
        }
        catch (BookingConflictException)
        {
            return false;
        }
    }

    /// <summary>Возвращает null <see langword="null"/> если предложение изменилось до фиксации брони.</summary>
    /// <param name="service">Сценарий бронирования.</param>
    /// <param name="userId">Идентификатор администратора.</param>
    /// <param name="command">Команда с подтверждённой версией тарифа.</param>
    /// <returns>Созданная бронь или <see langword="null"/> при обязательном повторном подтверждении.</returns>
    private static async Task<BookingCalendarItem?> CreateUnlessOfferChangedAsync(
        BookingService service,
        Guid userId,
        CreateBookingCommand command)
    {
        try
        {
            return await service.CreateAsync(userId, command);
        }
        catch (PriceConfirmationRequiredException)
        {
            return null;
        }
    }

    /// <summary>Создаёт прямую запись для проверки ограничения PostgreSQL в обход UI приложения.</summary>
    /// <param name="tenant">Компания и зал-владелец брони.</param>
    /// <param name="id">Идентификатор брони.</param>
    /// <param name="clientName">Имя клиента.</param>
    /// <param name="idempotencyKey">Ключ запроса.</param>
    /// <param name="startHour">Час начала UTC-интервала.</param>
    /// <param name="endHour">Час окончания UTC-интервала.</param>
    /// <returns>Сущность PostgreSQL без вызова прикладного сервиса.</returns>
    private static BookingEntity NewEntity(
        TestTenant tenant,
        Guid id,
        string clientName,
        string idempotencyKey,
        int startHour,
        int endHour)
    {
        return new BookingEntity
        {
            Id = id,
            BusinessId = tenant.Business.Id,
            RoomId = tenant.Room.Id,
            CreatedByUserId = tenant.UserId,
            ClientName = clientName,
            StartUtc = new DateTimeOffset(2026, 1, 5, startHour, 0, 0, TimeSpan.Zero),
            EndUtc = new DateTimeOffset(2026, 1, 5, endHour, 0, 0, TimeSpan.Zero),
            Status = BookingStatus.Confirmed,
            Version = 1,
            IdempotencyKey = idempotencyKey,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
    }

    /// <summary>Создаёт значение локального времени брони в часовом поясе компании.</summary>
    /// <param name="hour">Час суток.</param>
    /// <param name="minute">Минута часа.</param>
    /// <returns>Локальное значение на 5 января 2026 года.</returns>
    private static DateTime Local(int hour, int minute) =>
        new(2026, 1, 5, hour, minute, 0, DateTimeKind.Unspecified);

    /// <summary>Хранит идентичность владельца и сущности компании для теста бронирования.</summary>
    /// <param name="UserId">Идентификатор администратора.</param>
    /// <param name="Business">Созданная компания.</param>
    /// <param name="Room">Активный зал компании.</param>
    /// <param name="TariffVersion">Версия тарифа.</param>
    private sealed record TestTenant(Guid UserId, BusinessSummary Business, RoomSummary Room, long TariffVersion);
}