using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Identity;
using RentalBooking.Infrastructure.Businesses;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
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
        services.AddScoped<BusinessManagementService>();
        services.AddScoped<UserAccountService>();
        return services;
    }
}