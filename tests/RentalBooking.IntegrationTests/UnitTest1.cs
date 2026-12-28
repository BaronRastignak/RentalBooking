using Microsoft.EntityFrameworkCore;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Identity;
using RentalBooking.Infrastructure.Businesses;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.IntegrationTests;

public sealed class UnitTest1(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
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

    [Fact]
    public async Task DemoSeedingIsIdempotentAndPostgresRejectsInvalidScheduleIntervals()
    {
        await DemoDataSeeder.SeedAsync(fixture.ContextFactory, demoModeEnabled: true);
        await DemoDataSeeder.SeedAsync(fixture.ContextFactory, demoModeEnabled: true);

        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Equal(2, await context.Businesses.CountAsync(business => business.Slug.StartsWith("demo-studio-")));
        Assert.Equal(30, await context.Rooms.CountAsync(room => room.Business.Slug.StartsWith("demo-studio-")));

        var user = new UserEntity { Id = Guid.NewGuid(), NormalizedPhone = "+12025550103", CreatedAtUtc = DateTimeOffset.UtcNow };
        context.Users.Add(user);
        var business = new BusinessEntity
        {
            Id = Guid.NewGuid(),
            Name = "Constraint studio",
            Slug = $"constraint-{Guid.NewGuid():N}",
            TimeZoneId = "Europe/Moscow",
            Currency = "RUB",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        context.Businesses.Add(business);
        context.BusinessMemberships.Add(new BusinessMembershipEntity
        {
            BusinessId = business.Id,
            UserId = user.Id,
            Role = "Administrator"
        });
        var room = new RoomEntity { Id = Guid.NewGuid(), BusinessId = business.Id, Name = "Constraint room" };
        context.Rooms.Add(room);
        var invalidHours = new WorkingHoursEntity
        {
            BusinessId = business.Id,
            RoomId = room.Id,
            Day = DayOfWeek.Monday,
            OpensAt = new TimeOnly(18, 0),
            ClosesAt = new TimeOnly(9, 0)
        };
        context.WorkingHours.Add(invalidHours);

        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task DuplicateNormalizedPhoneIsRejectedByUniqueConstraint()
    {
        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        context.Users.Add(new UserEntity
        {
            Id = Guid.NewGuid(),
            NormalizedPhone = "+12025550104",
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await context.SaveChangesAsync();

        await using var duplicateContext = await fixture.ContextFactory.CreateDbContextAsync();
        duplicateContext.Users.Add(new UserEntity
        {
            Id = Guid.NewGuid(),
            NormalizedPhone = "+12025550104",
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => duplicateContext.SaveChangesAsync());
    }
}
