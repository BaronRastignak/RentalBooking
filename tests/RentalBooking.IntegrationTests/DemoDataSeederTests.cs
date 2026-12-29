using Microsoft.EntityFrameworkCore;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.IntegrationTests;

/// <summary>Проверяет детерминированное повторное создание настроенного демонстрационного набора данных.</summary>
/// <param name="fixture">Фикстура PostgreSQL для этого класса тестов.</param>
public sealed class DemoDataSeederTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    /// <summary>Создаёт демонстрационные компании и залы только один раз при повторных запросах заполнения.</summary>
    [Fact]
    public async Task DemoSeedingIsIdempotent()
    {
        await DemoDataSeeder.SeedAsync(fixture.ContextFactory, demoModeEnabled: true);
        await DemoDataSeeder.SeedAsync(fixture.ContextFactory, demoModeEnabled: true);

        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Equal(2, await context.Businesses.CountAsync(business => business.Slug.StartsWith("demo-studio-")));
        Assert.Equal(30, await context.Rooms.CountAsync(room => room.Business.Slug.StartsWith("demo-studio-")));
    }
}