using Microsoft.EntityFrameworkCore;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Identity;
using RentalBooking.Core.Pricing;
using RentalBooking.Infrastructure.Bookings;
using RentalBooking.Infrastructure.Businesses;

namespace RentalBooking.IntegrationTests;

/// <summary>Проверяет публичную доступность и клиентские бронирования на настоящем PostgreSQL.</summary>
/// <param name="fixture">Фикстура с мигрированной базой PostgreSQL 17.</param>
public sealed class PublicBookingPersistenceTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    /// <summary>Ограничивает публичную доступность компанией и не возвращает идентификаторы клиентских броней.</summary>
    [Fact]
    public async Task PublicAvailabilityIsIsolatedAndContainsOnlyBusyIntervals()
    {
        var firstTenant = await CreateTenantAsync();
        var secondTenant = await CreateTenantAsync();
        var service = new BookingService(new EfBookingStore(fixture.ContextFactory));
        var firstBooking = await service.CreateAsync(firstTenant.UserId, CreateAdministratorCommand(
            firstTenant, "Private customer one", 9, 10));
        await service.CreateAsync(secondTenant.UserId, CreateAdministratorCommand(
            secondTenant, "Private customer two", 9, 10));

        var availability = await service.GetPublicAvailabilityAsync(firstTenant.Business.Slug, new DateOnly(2026, 1, 5));

        Assert.Equal(firstTenant.Business.Name, availability.BusinessName);
        var room = Assert.Single(availability.Rooms);
        Assert.Equal(firstTenant.Room.Id, room.RoomId);
        var busyInterval = Assert.Single(room.BusyIntervals);
        Assert.True(busyInterval.StartUtc < busyInterval.EndUtc);
        Assert.Null(typeof(PublicBusyInterval).GetProperty("BookingId"));
        Assert.Null(typeof(PublicBusyInterval).GetProperty("ClientName"));
        Assert.NotEqual(Guid.Empty, firstBooking.Id);
    }

    /// <summary>Собирает брони клиента из двух компаний, исключает чужие записи и освобождает отменённый слот.</summary>
    [Fact]
    public async Task CustomerCanBookAcrossBusinessesAndCancelOnlyOwnedBookings()
    {
        var firstTenant = await CreateTenantAsync();
        var secondTenant = await CreateTenantAsync();
        var customerId = await CreateUserAsync();
        var otherCustomerId = await CreateUserAsync();
        var service = new BookingService(new EfBookingStore(fixture.ContextFactory));
        var firstCommand = CreatePublicCommand(firstTenant, "Customer one", 9, 10, Guid.NewGuid().ToString("N"));
        var firstAttemptResults = await Task.WhenAll(
            service.CreatePublicAsync(customerId, firstCommand),
            service.CreatePublicAsync(customerId, firstCommand));
        var firstBooking = firstAttemptResults[0];
        var duplicate = firstAttemptResults[1];
        var secondBooking = await service.CreatePublicAsync(customerId,
            CreatePublicCommand(secondTenant, "Customer two", 10, 11, Guid.NewGuid().ToString("N")));
        var otherBooking = await service.CreatePublicAsync(otherCustomerId,
            CreatePublicCommand(firstTenant, "Other customer", 11, 12, Guid.NewGuid().ToString("N")));

        Assert.Equal(firstBooking.Id, duplicate.Id);
        var customerBookings = await service.GetCustomerBookingsAsync(customerId);
        Assert.Equal(2, customerBookings.Count);
        Assert.Contains(customerBookings, booking => booking.Id == firstBooking.Id && booking.BusinessSlug == firstTenant.Business.Slug);
        Assert.Contains(customerBookings, booking => booking.Id == secondBooking.Id && booking.BusinessSlug == secondTenant.Business.Slug);
        Assert.DoesNotContain(customerBookings, booking => booking.Id == otherBooking.Id);

        var idempotencyConflict = await Assert.ThrowsAsync<BookingConflictException>(() => service.CreatePublicAsync(
            otherCustomerId,
            firstCommand with { ClientName = "Different owner" }));
        Assert.Equal("booking.idempotencyConflict", idempotencyConflict.Code);
        await Assert.ThrowsAsync<BusinessAccessDeniedException>(() => service.CancelCustomerAsync(
            customerId,
            new CancelCustomerBookingCommand(otherBooking.Id, otherBooking.Version)));

        var staleVersion = await Assert.ThrowsAsync<BookingConflictException>(() => service.CancelCustomerAsync(
            customerId,
            new CancelCustomerBookingCommand(firstBooking.Id, firstBooking.Version + 1)));
        Assert.Equal("booking.versionConflict", staleVersion.Code);
        await service.CancelCustomerAsync(customerId, new CancelCustomerBookingCommand(firstBooking.Id, firstBooking.Version));

        var availabilityAfterCancel = await service.GetPublicAvailabilityAsync(firstTenant.Business.Slug, new DateOnly(2026, 1, 5));
        Assert.Single(Assert.Single(availabilityAfterCancel.Rooms).BusyIntervals);
        var releasedSlotQuote = await service.GetPublicQuoteAsync(CreateQuoteRequest(firstTenant, 9, 10));
        var replacement = await service.CreatePublicAsync(customerId,
            CreatePublicCommand(firstTenant, "Replacement customer", 9, 10, Guid.NewGuid().ToString("N")) with
            {
                ExpectedTariffVersion = releasedSlotQuote.TariffVersion
            });
        Assert.NotEqual(firstBooking.Id, replacement.Id);
        Assert.Equal(3, (await service.GetCustomerBookingsAsync(customerId)).Count);
    }

    /// <summary>Требует повторного подтверждения обновлённого тарифа и позволяет повторно занять отменённый слот.</summary>
    [Fact]
    public async Task PublicBookingRequiresCurrentTariffAndCancellationReleasesSlot()
    {
        var tenant = await CreateTenantAsync();
        var customerId = await CreateUserAsync();
        var store = new EfBookingStore(fixture.ContextFactory);
        var service = new BookingService(store);
        var pricing = new PricingService(store);
        var initialQuote = await service.GetPublicQuoteAsync(CreateQuoteRequest(tenant, 9, 10));
        Assert.Equal(1, initialQuote.TariffVersion);
        Assert.Equal(600m, initialQuote.Total);

        var currentPlan = await pricing.GetTariffPlanAsync(tenant.UserId, tenant.Business.Id, tenant.Room.Id);
        await pricing.SaveTariffPlanAsync(
            tenant.UserId,
            tenant.Business.Id,
            tenant.Room.Id,
            currentPlan.Version,
            currentPlan.Categories,
            CreateTariffRules(Assert.Single(currentPlan.Categories).Id, 1200m));

        var staleCommand = CreatePublicCommand(tenant, "Tariff customer", 9, 10, Guid.NewGuid().ToString("N"));
        var changedPrice = await Assert.ThrowsAsync<PriceConfirmationRequiredException>(() =>
            service.CreatePublicAsync(customerId, staleCommand));
        Assert.Equal(2, changedPrice.Quote.TariffVersion);
        Assert.Equal(1200m, changedPrice.Quote.Total);

        var confirmedBooking = await service.CreatePublicAsync(customerId,
            staleCommand with { ExpectedTariffVersion = changedPrice.Quote.TariffVersion });
        Assert.Equal(1200m, confirmedBooking.TotalPrice);
        await service.CancelCustomerAsync(customerId,
            new CancelCustomerBookingCommand(confirmedBooking.Id, confirmedBooking.Version));

        var newQuote = await service.GetPublicQuoteAsync(CreateQuoteRequest(tenant, 9, 10));
        var replacement = await service.CreatePublicAsync(customerId,
            CreatePublicCommand(tenant, "Replacement after cancellation", 9, 10, Guid.NewGuid().ToString("N")) with
            {
                ExpectedTariffVersion = newQuote.TariffVersion
            });

        Assert.NotEqual(confirmedBooking.Id, replacement.Id);
        Assert.Equal(BookingStatus.Cancelled, Assert.Single(await service.GetCustomerBookingsAsync(customerId),
            booking => booking.Id == confirmedBooking.Id).Status);
    }

    /// <summary>Создаёт независимую компанию с открытым недельным расписанием и тарифом в рублях.</summary>
    /// <returns>Администратор, компания, зал и актуальная версия тарифа.</returns>
    private async Task<TestTenant> CreateTenantAsync()
    {
        var store = new EfBusinessManagementStore(fixture.ContextFactory);
        var accounts = new UserAccountService(store);
        var management = new BusinessManagementService(store);
        var userId = await accounts.GetOrCreateAsync($"+1{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}");
        var business = await management.CreateBusinessAsync(userId, $"Public studio {Guid.NewGuid():N}", "Europe/Moscow");
        var schedule = WeeklySchedule.Create(Enum.GetValues<DayOfWeek>().Select(day =>
            new DailyWorkingHours(day, new TimeOnly(9, 0), new TimeOnly(18, 0))));
        var room = await management.SaveRoomAsync(userId, business.Id, null, "Main room", schedule.Days);
        var category = new TariffCategory(Guid.NewGuid(), "Hourly", 0);
        var pricing = new PricingService(new EfBookingStore(fixture.ContextFactory));
        await pricing.SaveTariffPlanAsync(userId, business.Id, room.Id, 0, [category], CreateTariffRules(category.Id, 600m));
        return new TestTenant(userId, business, room);
    }

    /// <summary>Создаёт пользователя, не являющегося администратором проверяемых компаний.</summary>
    /// <returns>Идентификатор пользовательской учётной записи.</returns>
    private async Task<Guid> CreateUserAsync()
    {
        var store = new EfBusinessManagementStore(fixture.ContextFactory);
        return await new UserAccountService(store).GetOrCreateAsync($"+1{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}");
    }

    /// <summary>Создаёт административную бронь для проверки публичного чтения занятости.</summary>
    /// <param name="tenant">Компания и зал.</param>
    /// <param name="clientName">Имя, которое публичная выборка не должна раскрывать.</param>
    /// <param name="startHour">Местное время начала.</param>
    /// <param name="endHour">Местное время окончания.</param>
    /// <returns>Команда административного создания.</returns>
    private static CreateBookingCommand CreateAdministratorCommand(TestTenant tenant, string clientName, int startHour, int endHour)
    {
        return new CreateBookingCommand(
            tenant.Business.Id,
            tenant.Room.Id,
            clientName,
            Local(startHour),
            Local(endHour),
            null,
            null,
            Guid.NewGuid().ToString("N"),
            1);
    }

    /// <summary>Создаёт команду публичного бронирования без идентификатора владельца.</summary>
    /// <param name="tenant">Публичная компания и зал.</param>
    /// <param name="clientName">Имя для отображения бизнесу.</param>
    /// <param name="startHour">Местное время начала.</param>
    /// <param name="endHour">Местное время окончания.</param>
    /// <param name="idempotencyKey">Ключ повторной отправки.</param>
    /// <returns>Команда для аутентифицированного клиента.</returns>
    private static CreatePublicBookingCommand CreatePublicCommand(
        TestTenant tenant,
        string clientName,
        int startHour,
        int endHour,
        string idempotencyKey)
    {
        return new CreatePublicBookingCommand(
            tenant.Business.Slug,
            tenant.Room.Id,
            clientName,
            Local(startHour),
            Local(endHour),
            null,
            null,
            idempotencyKey,
            1);
    }

    /// <summary>Создаёт публичный запрос цены без клиентской идентичности.</summary>
    /// <param name="tenant">Публичная компания и зал.</param>
    /// <param name="startHour">Местное время начала.</param>
    /// <param name="endHour">Местное время окончания.</param>
    /// <returns>Запрос расчёта текущей цены.</returns>
    private static PublicPriceQuoteRequest CreateQuoteRequest(TestTenant tenant, int startHour, int endHour)
    {
        return new PublicPriceQuoteRequest(tenant.Business.Slug, tenant.Room.Id, Local(startHour), Local(endHour), null, null);
    }

    /// <summary>Создаёт местное время на фиксированный понедельник тестовой недели.</summary>
    /// <param name="hour">Час суток.</param>
    /// <returns>Значение DateTime без часового пояса.</returns>
    private static DateTime Local(int hour)
    {
        return new DateTime(2026, 1, 5, hour, 0, 0, DateTimeKind.Unspecified);
    }

    /// <summary>Создаёт тарифное покрытие для всех дней недели на одном часовом интервале.</summary>
    /// <param name="categoryId">Идентификатор тарифной категории.</param>
    /// <param name="hourlyRate">Ставка в рублях за час.</param>
    /// <returns>Правила тарифа с непрерывным покрытием.</returns>
    private static IReadOnlyList<TariffRule> CreateTariffRules(Guid categoryId, decimal hourlyRate)
    {
        return [.. Enum.GetValues<DayOfWeek>().Select(day => new TariffRule(categoryId, day, 9 * 60, 18 * 60, hourlyRate))];
    }

    /// <summary>Хранит созданные данные компании для изолированных PostgreSQL-сценариев.</summary>
    /// <param name="UserId">Идентификатор администратора.</param>
    /// <param name="Business">Созданная компания.</param>
    /// <param name="Room">Активный зал.</param>
    private sealed record TestTenant(Guid UserId, BusinessSummary Business, RoomSummary Room);
}