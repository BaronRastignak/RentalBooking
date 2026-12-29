using RentalBooking.Core.Businesses;
using RentalBooking.Core.Identity;
using RentalBooking.Infrastructure.Businesses;

namespace RentalBooking.IntegrationTests;

/// <summary>Проверяет, что администраторы имеют доступ только к компаниям и залам своего арендатора.</summary>
/// <param name="fixture">Фикстура PostgreSQL для этого класса тестов.</param>
public sealed class BusinessTenantIsolationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    /// <summary>Ограничивает выборки компаний и залов членствами запрашивающего пользователя.</summary>
    [Fact]
    public async Task BusinessAndRoomDataAreIsolatedByMembership()
    {
        var store = new EfBusinessManagementStore(fixture.ContextFactory);
        var accounts = new UserAccountService(store);
        var management = new BusinessManagementService(store);
        var firstOwner = await accounts.GetOrCreateAsync("+12025550101");
        var secondOwner = await accounts.GetOrCreateAsync("+12025550102");
        var firstBusiness = await management.CreateBusinessAsync(firstOwner, "First studio", "Europe/Moscow");
        var secondBusiness = await management.CreateBusinessAsync(secondOwner, "Second studio", "Europe/Moscow");
        var schedule = WeeklySchedule.Create(Enum.GetValues<DayOfWeek>().Select(day =>
            new DailyWorkingHours(day, new TimeOnly(9, 0), new TimeOnly(18, 0))));

        var room = await management.SaveRoomAsync(
            firstOwner,
            firstBusiness.Id,
            null,
            "Main room",
            schedule.Days);

        IReadOnlyList<RoomSummary> visibleRooms = await management.GetRoomsAsync(firstOwner, firstBusiness.Id);
        IReadOnlyList<BusinessSummary> visibleBusinesses = await management.GetBusinessesAsync(firstOwner);
        Assert.Single(visibleRooms);
        Assert.Equal(room.Id, visibleRooms[0].Id);
        Assert.Equal(firstBusiness.Id, Assert.Single(visibleBusinesses).Id);
        Assert.Equal(secondBusiness.Id, Assert.Single(await management.GetBusinessesAsync(secondOwner)).Id);
        Assert.Empty(await management.GetRoomsAsync(secondOwner, secondBusiness.Id));
        await Assert.ThrowsAsync<BusinessAccessDeniedException>(
            () => management.GetRoomsAsync(secondOwner, firstBusiness.Id));
    }
}