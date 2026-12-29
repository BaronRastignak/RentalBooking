using RentalBooking.Core.Bookings;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Identity;
using RentalBooking.Core.Pricing;
using RentalBooking.Infrastructure.Bookings;
using RentalBooking.Infrastructure.Businesses;

namespace RentalBooking.IntegrationTests;

/// <summary>Проверяет конкурентные публичные заявки и совместимость существующих административных броней.</summary>
/// <param name="fixture">Фикстура с мигрированной базой PostgreSQL.</param>
public sealed class PublicBookingConcurrencyTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    /// <summary>Параллельные заявки разных клиентов на один слот дают одну бронь и один конфликт.</summary>
    [Fact]
    public async Task CompetingCustomerBookingsProduceOneWinner()
    {
        var (administrator, business, room, service) = await CreateBusinessAsync();
        var customer = await CreateUserAsync();
        var start = new DateTime(2026, 1, 5, 10, 0, 0, DateTimeKind.Unspecified);
        var end = start.AddHours(1);
        var quote = await service.GetPublicQuoteAsync(new PublicPriceQuoteRequest(business.Slug, room.Id, start, end, null, null));

        async Task<BookingCalendarItem?> TryBookAsync(Guid userId)
        {
            try
            {
                return await service.CreatePublicAsync(userId, new CreatePublicBookingCommand(
                    business.Slug, room.Id, "Клиент", start, end, null, null, Guid.NewGuid().ToString("N"), quote.TariffVersion));
            }
            catch (BookingConflictException exception) when (exception.Code == "booking.overlap")
            {
                return null;
            }
        }

        var results = await Task.WhenAll(TryBookAsync(administrator), TryBookAsync(customer));
        Assert.Single(results, booking => booking is not null);
        Assert.Single(results, booking => booking is null);
        var visible = await service.GetPublicAvailabilityAsync(business.Slug, DateOnly.FromDateTime(start));
        Assert.Single(Assert.Single(visible.Rooms).BusyIntervals);
    }

    /// <summary>Создатель административной брони не становится её клиентом автоматически.</summary>
    [Fact]
    public async Task AdministrativeBookingDoesNotBecomeCreatorsCustomerBooking()
    {
        var (administrator, business, room, service) = await CreateBusinessAsync();
        var start = new DateTime(2026, 1, 5, 10, 0, 0, DateTimeKind.Unspecified);
        var booking = await service.CreateAsync(administrator, new CreateBookingCommand(
            business.Id, room.Id, "Другой клиент", start, start.AddHours(1), null, null, Guid.NewGuid().ToString("N"), 1));

        Assert.Empty(await service.GetCustomerBookingsAsync(administrator));
        await Assert.ThrowsAsync<BusinessAccessDeniedException>(() => service.CancelCustomerAsync(
            administrator, new CancelCustomerBookingCommand(booking.Id, booking.Version)));
        Assert.Single(await service.GetCalendarAsync(administrator, business.Id, new DateOnly(2026, 1, 5), 1));
    }

    /// <summary>Создаёт компанию с залом, открытым расписанием и тарифом в PostgreSQL.</summary>
    /// <returns>Администратор, компания, зал и сервис бронирования.</returns>
    private async Task<(Guid Administrator, BusinessSummary Business, RoomSummary Room, BookingService Service)> CreateBusinessAsync()
    {
        var administrator = await CreateUserAsync();
        var management = new BusinessManagementService(new EfBusinessManagementStore(fixture.ContextFactory));
        var business = await management.CreateBusinessAsync(administrator, $"Studio {Guid.NewGuid():N}", "Europe/Moscow");
        var schedule = WeeklySchedule.Create(Enum.GetValues<DayOfWeek>().Select(day =>
            new DailyWorkingHours(day, new TimeOnly(9, 0), new TimeOnly(18, 0))));
        var room = await management.SaveRoomAsync(administrator, business.Id, null, "Зал", schedule.Days);
        var store = new EfBookingStore(fixture.ContextFactory);
        var category = new TariffCategory(Guid.NewGuid(), "Базовый", 0);
        var rules = Enum.GetValues<DayOfWeek>().Select(day => new TariffRule(category.Id, day, 9 * 60, 18 * 60, 600m)).ToArray();
        await new PricingService(store).SaveTariffPlanAsync(administrator, business.Id, room.Id, 0, [category], rules);
        return (administrator, business, room, new BookingService(store));
    }

    /// <summary>Создаёт изолированную учётную запись.</summary>
    /// <returns>Идентификатор пользователя.</returns>
    private async Task<Guid> CreateUserAsync()
    {
        var accounts = new UserAccountService(new EfBusinessManagementStore(fixture.ContextFactory));
        return await accounts.GetOrCreateAsync($"+1{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}");
    }
}