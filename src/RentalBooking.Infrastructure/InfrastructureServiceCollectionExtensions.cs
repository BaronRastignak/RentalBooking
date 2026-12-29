using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Identity;
using RentalBooking.Core.Integrations;
using RentalBooking.Core.Pricing;
using RentalBooking.Infrastructure.Bookings;
using RentalBooking.Infrastructure.Businesses;
using RentalBooking.Infrastructure.Integrations;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.Infrastructure;

/// <summary>Регистрирует адаптеры инфраструктуры и сервисы EF Core в контейнере внедрения зависимостей.</summary>
public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>Добавляет адаптер хранения PostgreSQL и прикладные сервисы Core.</summary>
    /// <param name="services">Коллекция сервисов приложения для внедрения зависимостей.</param>
    /// <param name="configuration">Конфигурация с обязательной строкой подключения к базе данных.</param>
    /// <returns>Та же коллекция сервисов для продолжения регистрации.</returns>
    /// <exception cref="InvalidOperationException">Отсутствует строка подключения к базе данных.</exception>
    public static IServiceCollection AddRentalBookingInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Database");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("ConnectionStrings:Database must be configured.");
        }

        services.AddDbContextFactory<AppDbContext>(options => options.UseNpgsql(connectionString));
        services.AddScoped<EfBusinessManagementStore>();
        services.AddScoped<IBusinessManagementStore>(provider => provider.GetRequiredService<EfBusinessManagementStore>());
        services.AddScoped<IUserAccountStore>(provider => provider.GetRequiredService<EfBusinessManagementStore>());
        services.AddScoped<EfBookingStore>();
        services.AddScoped<IBookingStore>(provider => provider.GetRequiredService<EfBookingStore>());
        services.AddScoped<IPricingStore>(provider => provider.GetRequiredService<EfBookingStore>());
        services.AddScoped<IOutboxStore, EfOutboxStore>();
        services.AddScoped<IIncomingIntegrationStore, EfIncomingIntegrationStore>();
        services.AddScoped<BusinessManagementService>();
        services.AddScoped<BookingService>();
        services.AddScoped<IntegrationService>();
        services.AddScoped<PricingService>();
        services.AddScoped<UserAccountService>();
        return services;
    }
}