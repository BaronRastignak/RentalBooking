using Microsoft.EntityFrameworkCore;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Integrations;
using RentalBooking.Infrastructure.Integrations;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.IntegrationTests;

/// <summary>Проверяет выпуск секретов входящих подключений и tenant-изоляцию на PostgreSQL.</summary>
/// <param name="fixture">Фикстура с мигрированной базой PostgreSQL.</param>
public sealed class IntegrationConnectionManagementTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    /// <summary>Создаёт секрет администратора, сохраняет только хеш и отзывает предыдущее значение при ротации.</summary>
    [Fact]
    public async Task AdministratorCanCreateAndRotateSecretWithoutPersistingPlaintext()
    {
        var (businessId, userId) = await CreateBusinessWithMemberAsync("Administrator");
        var store = new EfIncomingIntegrationStore(fixture.ContextFactory);
        var service = new IntegrationService(store);

        var firstSecret = await service.RotateSecretForAdministratorAsync(userId, businessId, CancellationToken.None);
        var firstHash = IntegrationSecretHasher.Compute(firstSecret);
        Guid connectionId;
        await using (var context = await fixture.ContextFactory.CreateDbContextAsync())
        {
            var connection = await context.IntegrationConnections.SingleAsync(item => item.BusinessId == businessId);
            connectionId = connection.Id;
            Assert.Equal(firstHash, connection.SecretHash);
            Assert.NotEqual(firstSecret, connection.SecretHash);
            Assert.Equal("external-demo", connection.Name);
        }

        var secondSecret = await service.RotateSecretForAdministratorAsync(userId, businessId, CancellationToken.None);
        Assert.NotEqual(firstSecret, secondSecret);
        await using (var context = await fixture.ContextFactory.CreateDbContextAsync())
        {
            List<IntegrationConnectionEntity> connections = await context.IntegrationConnections
                .Where(item => item.BusinessId == businessId)
                .ToListAsync();
            var connection = Assert.Single(connections);
            Assert.Equal(connectionId, connection.Id);
            Assert.Equal(IntegrationSecretHasher.Compute(secondSecret), connection.SecretHash);
        }

        await Assert.ThrowsAsync<IntegrationAuthenticationException>(() =>
            store.GetBookingAsync(firstSecret, Guid.NewGuid(), CancellationToken.None));
        Assert.Null(await store.GetBookingAsync(secondSecret, Guid.NewGuid(), CancellationToken.None));
    }

    /// <summary>Запрещает выпуск секрета пользователю без роли администратора именно в целевой компании.</summary>
    [Fact]
    public async Task SecretRotationRequiresAdministratorMembershipInRequestedBusiness()
    {
        var (staffBusinessId, staffUserId) = await CreateBusinessWithMemberAsync("Staff");
        var (otherBusinessId, administratorId) = await CreateBusinessWithMemberAsync("Administrator");
        var service = new IntegrationService(new EfIncomingIntegrationStore(fixture.ContextFactory));

        await Assert.ThrowsAsync<BusinessAccessDeniedException>(() =>
            service.RotateSecretForAdministratorAsync(staffUserId, staffBusinessId, CancellationToken.None));
        await Assert.ThrowsAsync<BusinessAccessDeniedException>(() =>
            service.RotateSecretForAdministratorAsync(administratorId, staffBusinessId, CancellationToken.None));
        await Assert.ThrowsAsync<BusinessAccessDeniedException>(() =>
            service.RotateSecretForAdministratorAsync(Guid.NewGuid(), otherBusinessId, CancellationToken.None));
    }

    /// <summary>Сериализует одновременный выпуск секретов и оставляет действительным только последнее значение.</summary>
    [Fact]
    public async Task ConcurrentSecretRotationsKeepOneConnectionAndOneValidSecret()
    {
        var (businessId, userId) = await CreateBusinessWithMemberAsync("Administrator");
        var store = new EfIncomingIntegrationStore(fixture.ContextFactory);
        var service = new IntegrationService(store);

        var secrets = await Task.WhenAll(
            service.RotateSecretForAdministratorAsync(userId, businessId, CancellationToken.None),
            service.RotateSecretForAdministratorAsync(userId, businessId, CancellationToken.None));

        Assert.NotEqual(secrets[0], secrets[1]);
        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        var connection = Assert.Single(await context.IntegrationConnections.Where(item => item.BusinessId == businessId).ToListAsync());
        var validSecret = Assert.Single(secrets, secret => IntegrationSecretHasher.Compute(secret) == connection.SecretHash);
        var invalidSecret = secrets.Single(secret => secret != validSecret);
        Assert.Null(await store.GetBookingAsync(validSecret, Guid.NewGuid(), CancellationToken.None));
        await Assert.ThrowsAsync<IntegrationAuthenticationException>(() =>
            store.GetBookingAsync(invalidSecret, Guid.NewGuid(), CancellationToken.None));
    }

    /// <summary>Создаёт изолированную компанию, пользователя и связь с заданной ролью.</summary>
    /// <param name="role">Роль члена компании.</param>
    /// <returns>Идентификаторы компании и пользователя.</returns>
    private async Task<(Guid BusinessId, Guid UserId)> CreateBusinessWithMemberAsync(string role)
    {
        var businessId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        context.Businesses.Add(new BusinessEntity
        {
            Id = businessId,
            Name = "Integration secret test",
            Slug = $"secrets-{Guid.NewGuid():N}",
            TimeZoneId = "Europe/Moscow",
            Currency = "RUB",
            CreatedAtUtc = now
        });
        context.Users.Add(new UserEntity
        {
            Id = userId,
            NormalizedPhone = $"+7{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}",
            CreatedAtUtc = now
        });
        context.BusinessMemberships.Add(new BusinessMembershipEntity
        {
            BusinessId = businessId,
            UserId = userId,
            Role = role
        });
        await context.SaveChangesAsync();
        return (businessId, userId);
    }
}