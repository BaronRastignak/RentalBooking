using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalBooking.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace RentalBooking.IntegrationTests;

public sealed class PostgreSqlFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine")
        .Build();
    private ServiceProvider? _services;

    public IDbContextFactory<AppDbContext> ContextFactory =>
        _services?.GetRequiredService<IDbContextFactory<AppDbContext>>()
        ?? throw new InvalidOperationException("The PostgreSQL fixture is not initialized.");

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _services = new ServiceCollection()
            .AddDbContextFactory<AppDbContext>(options => options.UseNpgsql(_container.GetConnectionString()))
            .BuildServiceProvider();

        await using var context = await ContextFactory.CreateDbContextAsync();
        await context.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        await _container.DisposeAsync();
    }
}