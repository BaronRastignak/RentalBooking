using Microsoft.EntityFrameworkCore;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.IntegrationTests;

/// <summary>Проверяет заполнение демонстрационных тарифов без перезаписи пользовательских изменений.</summary>
/// <param name="fixture">Фикстура с мигрированной базой PostgreSQL 17.</param>
public sealed class DemoDataSeederTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    /// <summary>Добавляет непустые тарифы и оставляет изменённую администратором сетку нетронутой.</summary>
    [Fact]
    public async Task DemoSeedCreatesTariffsAndPreservesChangesOnRerun()
    {
        await DemoDataSeeder.SeedAsync(fixture.ContextFactory, true);

        Guid roomId;
        Guid categoryId;
        await using (var context = await fixture.ContextFactory.CreateDbContextAsync())
        {
            var business = await context.Businesses.SingleAsync(item => item.Slug == "demo-studio-one");
            var room = await context.Rooms.SingleAsync(item => item.BusinessId == business.Id && item.Name == "Зал 01");
            var categories = await context.TariffCategories
                .Where(item => item.BusinessId == business.Id && item.RoomId == room.Id)
                .OrderBy(item => item.MinimumDurationMinutes)
                .ToListAsync();
            var firstRule = await context.TariffRules
                .Where(item => item.BusinessId == business.Id && item.RoomId == room.Id)
                .OrderBy(item => item.Day)
                .FirstAsync();
            var ruleCount = await context.TariffRules.CountAsync(
                item => item.BusinessId == business.Id && item.RoomId == room.Id);

            Assert.Equal(2, categories.Count);
            Assert.Equal(14, ruleCount);
            Assert.True(firstRule.HourlyRate > 0m);
            Assert.Equal(1, room.TariffVersion);
            roomId = room.Id;
            categoryId = categories[0].Id;
            categories[0].Name = "Изменено администратором";
            firstRule.HourlyRate = 777m;
            room.TariffVersion = 2;
            await context.SaveChangesAsync();
        }

        await DemoDataSeeder.SeedAsync(fixture.ContextFactory, true);

        await using var verifyContext = await fixture.ContextFactory.CreateDbContextAsync();
        var savedRoom = await verifyContext.Rooms.SingleAsync(item => item.Id == roomId);
        var savedCategory = await verifyContext.TariffCategories.SingleAsync(item => item.Id == categoryId);
        var savedRule = await verifyContext.TariffRules
            .Where(item => item.BusinessId == savedRoom.BusinessId && item.RoomId == roomId)
            .Where(item => item.HourlyRate == 777m)
            .SingleAsync();
        Assert.Equal(2, savedRoom.TariffVersion);
        Assert.Equal("Изменено администратором", savedCategory.Name);
        Assert.Equal(777m, savedRule.HourlyRate);
    }
}