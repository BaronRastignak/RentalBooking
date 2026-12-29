using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalBooking.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace RentalBooking.IntegrationTests;

/// <summary>Запускает временный контейнер PostgreSQL 17 и применяет миграции приложения.</summary>
public sealed class PostgreSqlFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine")
        .Build();
    private ServiceProvider? _services;

    /// <summary>Возвращает строку подключения к временному PostgreSQL этой фикстуры.</summary>
    public string ConnectionString => _container.GetConnectionString();

    /// <summary>Возвращает фабрику контекстов, инициализированную для контейнера PostgreSQL этой фикстуры.</summary>
    /// <exception cref="InvalidOperationException">Фикстура ещё не инициализирована.</exception>
    public IDbContextFactory<AppDbContext> ContextFactory =>
        _services?.GetRequiredService<IDbContextFactory<AppDbContext>>()
        ?? throw new InvalidOperationException("The PostgreSQL fixture is not initialized.");

    /// <summary>Запускает PostgreSQL, настраивает EF Core и применяет текущие миграции.</summary>
    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _services = new ServiceCollection()
            .AddDbContextFactory<AppDbContext>(options => options.UseNpgsql(ConnectionString))
            .BuildServiceProvider();

        await using var context = await ContextFactory.CreateDbContextAsync();
        await context.Database.MigrateAsync();
    }

    /// <summary>Освобождает поставщик сервисов и останавливает контейнер PostgreSQL.</summary>
    public async Task DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        await _container.DisposeAsync();
    }
}