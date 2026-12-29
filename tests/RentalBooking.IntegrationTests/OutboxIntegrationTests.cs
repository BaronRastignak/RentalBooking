using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Identity;
using RentalBooking.Core.Integrations;
using RentalBooking.Core.Pricing;
using RentalBooking.ExternalDemo;
using RentalBooking.Infrastructure.Bookings;
using RentalBooking.Infrastructure.Businesses;
using RentalBooking.Infrastructure.Integrations;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.IntegrationTests;

/// <summary>Проверяет транзакционную доставку outbox и HTTP-дедупликацию получателя на PostgreSQL 17.</summary>
/// <param name="fixture">Фикстура с мигрированной базой PostgreSQL.</param>
public sealed class OutboxIntegrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    /// <summary>Пишет одно версионированное событие на каждое изменение и не дублирует повтор создания.</summary>
    [Fact]
    public async Task AdminAndCustomerBookingChangesProduceVersionedEventsExactlyOnce()
    {
        var tenant = await CreateTenantAsync();
        var store = new EfBookingStore(fixture.ContextFactory);
        var service = new BookingService(store);
        var command = CreateAdminCommand(tenant, "Administrator booking", 9, 10);
        var created = await service.CreateAsync(tenant.UserId, command);
        var duplicate = await service.CreateAsync(tenant.UserId, command);
        var moved = await service.MoveAsync(tenant.UserId, new MoveBookingCommand(
            tenant.Business.Id,
            created.Id,
            tenant.Room.Id,
            Local(10),
            Local(11),
            null,
            null,
            created.Version,
            tenant.TariffVersion));
        await service.CancelAsync(tenant.UserId, new CancelBookingCommand(tenant.Business.Id, moved.Id, moved.Version));

        var customerId = await CreateUserAsync();
        var customerBooking = await service.CreatePublicAsync(
            customerId,
            CreatePublicCommand(tenant, "Customer booking", 11, 12, Guid.NewGuid().ToString("N")));
        await service.CancelCustomerAsync(customerId, new CancelCustomerBookingCommand(customerBooking.Id, customerBooking.Version));

        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        List<OutboxMessageEntity> adminEvents = await context.OutboxMessages.AsNoTracking()
            .Where(item => item.BookingId == created.Id)
            .OrderBy(item => item.BookingVersion)
            .ToListAsync();
        Assert.Equal(created.Id, duplicate.Id);
        Assert.Equal(["booking.created", "booking.updated", "booking.cancelled"], adminEvents.Select(item => item.EventType));
        Assert.Equal([1, 2, 3], adminEvents.Select(item => item.BookingVersion));
        Assert.All(adminEvents, item =>
        {
            using var envelope = JsonDocument.Parse(item.EventJson);
            Assert.Equal(item.EventId, envelope.RootElement.GetProperty("eventId").GetGuid());
            Assert.Equal(item.BookingVersion, envelope.RootElement.GetProperty("bookingVersion").GetInt64());
        });

        var customerEvents = await context.OutboxMessages.AsNoTracking()
            .Where(item => item.BookingId == customerBooking.Id)
            .OrderBy(item => item.BookingVersion)
            .Select(item => new { item.EventType, item.BookingVersion })
            .ToListAsync();
        Assert.Equal(["booking.created", "booking.cancelled"], customerEvents.Select(item => item.EventType));
        Assert.Equal([1, 2], customerEvents.Select(item => item.BookingVersion));
    }

    /// <summary>Откатывает бронь, если запись её outbox-события не может сохраниться в той же транзакции.</summary>
    [Fact]
    public async Task BookingInsertRollsBackWhenOutboxInsertFails()
    {
        var tenant = await CreateTenantAsync();
        await using (var context = await fixture.ContextFactory.CreateDbContextAsync())
        {
            await context.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION reject_outbox_insert() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'test outbox insert failure' USING ERRCODE = 'P0001';
                END;
                $$;
                CREATE TRIGGER reject_outbox_insert BEFORE INSERT ON outbox_messages
                FOR EACH ROW EXECUTE FUNCTION reject_outbox_insert();
                """);
        }

        try
        {
            var service = new BookingService(new EfBookingStore(fixture.ContextFactory));
            await Assert.ThrowsAsync<DbUpdateException>(() => service.CreateAsync(
                tenant.UserId,
                CreateAdminCommand(tenant, "Rollback booking", 9, 10)));
        }
        finally
        {
            await using var context = await fixture.ContextFactory.CreateDbContextAsync();
            await context.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER reject_outbox_insert ON outbox_messages;
                DROP FUNCTION reject_outbox_insert();
                """);
        }

        await using var verify = await fixture.ContextFactory.CreateDbContextAsync();
        Assert.Empty(await verify.Bookings.Where(item => item.BusinessId == tenant.Business.Id).ToListAsync());
        Assert.Empty(await verify.OutboxMessages.Where(item => item.BusinessId == tenant.Business.Id).ToListAsync());
    }

    /// <summary>Сериализует конкурирующие арендаторы, освобождает следующую версию только после доставки и применяет fencing token.</summary>
    [Fact]
    public async Task CompetingLeasesPreserveVersionOrderAndRecoverExpiredLease()
    {
        var tenant = await CreateTenantAsync();
        var service = new BookingService(new EfBookingStore(fixture.ContextFactory));
        var created = await service.CreateAsync(tenant.UserId, CreateAdminCommand(tenant, "Ordered booking", 9, 10));
        await service.MoveAsync(tenant.UserId, new MoveBookingCommand(
            tenant.Business.Id,
            created.Id,
            tenant.Room.Id,
            Local(10),
            Local(11),
            null,
            null,
            created.Version,
            tenant.TariffVersion));

        var firstStore = new EfOutboxStore(fixture.ContextFactory);
        var secondStore = new EfOutboxStore(fixture.ContextFactory);
        var now = DateTimeOffset.UtcNow;
        IReadOnlyList<OutboxLease>[] competing = await Task.WhenAll(
            firstStore.LeaseBatchAsync(10, now, TimeSpan.FromSeconds(30), CancellationToken.None),
            secondStore.LeaseBatchAsync(10, now, TimeSpan.FromSeconds(30), CancellationToken.None));
        var firstEvent = Assert.Single(competing.SelectMany(batch => batch));
        Assert.Equal(created.Id, firstEvent.BookingId);
        Assert.Equal(1, firstEvent.BookingVersion);
        Assert.Empty(await firstStore.LeaseBatchAsync(10, now, TimeSpan.FromSeconds(30), CancellationToken.None));
        Assert.True(await firstStore.MarkDeliveredAsync(firstEvent.EventId, firstEvent.LeaseToken, now, CancellationToken.None));

        var secondEvent = Assert.Single(await secondStore.LeaseBatchAsync(
            10,
            now.AddSeconds(1),
            TimeSpan.FromSeconds(30),
            CancellationToken.None));
        Assert.Equal(2, secondEvent.BookingVersion);

        var recoveredEvent = Assert.Single(await firstStore.LeaseBatchAsync(
            10,
            now.AddSeconds(32),
            TimeSpan.FromSeconds(30),
            CancellationToken.None));
        Assert.Equal(secondEvent.EventId, recoveredEvent.EventId);
        Assert.NotEqual(secondEvent.LeaseToken, recoveredEvent.LeaseToken);
        Assert.False(await secondStore.MarkDeliveredAsync(
            secondEvent.EventId,
            secondEvent.LeaseToken,
            now.AddSeconds(33),
            CancellationToken.None));

        Assert.True(await firstStore.MarkFailedAsync(
            recoveredEvent.EventId,
            recoveredEvent.LeaseToken,
            now.AddSeconds(40),
            true,
            "HTTP 503",
            CancellationToken.None));
        IReadOnlyList<OutboxDeliverySummary> adminEvents = await firstStore.GetForAdministratorAsync(tenant.UserId, tenant.Business.Id, CancellationToken.None);
        Assert.Contains(adminEvents, item => item.EventId == recoveredEvent.EventId && item.Status == OutboxDeliveryStatus.DeadLetter);
        await Assert.ThrowsAsync<BusinessAccessDeniedException>(() => firstStore.GetForAdministratorAsync(
            Guid.NewGuid(), tenant.Business.Id, CancellationToken.None));

        await firstStore.RetryDeadLetterForAdministratorAsync(
            tenant.UserId,
            tenant.Business.Id,
            recoveredEvent.EventId,
            now.AddSeconds(41),
            CancellationToken.None);
        var retriedEvent = Assert.Single(await secondStore.LeaseBatchAsync(
            10,
            now.AddSeconds(42),
            TimeSpan.FromSeconds(30),
            CancellationToken.None));
        Assert.Equal(recoveredEvent.EventId, retriedEvent.EventId);
        Assert.Equal(1, retriedEvent.Attempt);
    }

    /// <summary>Проверяет авторизацию webhook, временный HTTP 503 и атомарную дедупликацию получателя.</summary>
    [Fact]
    public async Task WebhookRequiresSecretRetriesFailuresAndDeduplicatesByEventId()
    {
        const string secret = "integration-test-secret";
        var originalConnectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Database");
        var originalSecret = Environment.GetEnvironmentVariable("Integrations__Secret");
        Environment.SetEnvironmentVariable("ConnectionStrings__Database", fixture.ConnectionString);
        Environment.SetEnvironmentVariable("Integrations__Secret", secret);
        try
        {
            await using var factory = new WebApplicationFactory<Program>();
            using var client = factory.CreateClient();
            var envelope = new IntegrationEventEnvelope(
                1,
                Guid.NewGuid(),
                "booking.created",
                DateTimeOffset.UtcNow,
                Guid.NewGuid(),
                1,
                JsonSerializer.SerializeToElement(new { status = "Confirmed" }));
            var unauthorized = await client.PostAsJsonAsync("/webhooks/bookings", envelope);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

            client.DefaultRequestHeaders.Add("X-Integration-Secret", secret);
            using var invalidJson = new StringContent("{", System.Text.Encoding.UTF8, "application/json");
            var invalidRequest = await client.PostAsync("/webhooks/bookings", invalidJson);
            Assert.Equal(HttpStatusCode.BadRequest, invalidRequest.StatusCode);

            factory.Services.GetRequiredService<FailureSwitch>().SetFailures(1);
            var temporaryFailure = await client.PostAsJsonAsync("/webhooks/bookings", envelope);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, temporaryFailure.StatusCode);
            var accepted = await client.PostAsJsonAsync("/webhooks/bookings", envelope);
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            Assert.False((await accepted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("duplicate").GetBoolean());
            var duplicate = await client.PostAsJsonAsync("/webhooks/bookings", envelope);
            Assert.True((await duplicate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("duplicate").GetBoolean());
            var conflict = await client.PostAsJsonAsync("/webhooks/bookings", envelope with { EventType = "booking.updated" });
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

            var concurrentEnvelope = envelope with { EventId = Guid.NewGuid(), BookingId = Guid.NewGuid() };
            HttpResponseMessage[] simultaneousDuplicates = await Task.WhenAll(
                client.PostAsJsonAsync("/webhooks/bookings", concurrentEnvelope),
                client.PostAsJsonAsync("/webhooks/bookings", concurrentEnvelope));
            Assert.All(simultaneousDuplicates, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            var duplicateResults = await Task.WhenAll(simultaneousDuplicates.Select(async response =>
                (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("duplicate").GetBoolean()));
            Assert.Equal(1, duplicateResults.Count(isDuplicate => !isDuplicate));
            Assert.Equal(1, duplicateResults.Count(isDuplicate => isDuplicate));

            await using var context = await fixture.ContextFactory.CreateDbContextAsync();
            Assert.Equal(1, await context.ExternalDemoEvents.CountAsync(item => item.EventId == envelope.EventId));
            Assert.Equal(1, await context.ExternalDemoEvents.CountAsync(item => item.EventId == concurrentEnvelope.EventId));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ConnectionStrings__Database", originalConnectionString);
            Environment.SetEnvironmentVariable("Integrations__Secret", originalSecret);
        }
    }

    /// <summary>Создаёт изолированного администратора, компанию, зал, расписание и покрытый тариф.</summary>
    /// <returns>Данные тестового tenant и версия тарифа.</returns>
    private async Task<TestTenant> CreateTenantAsync()
    {
        var store = new EfBusinessManagementStore(fixture.ContextFactory);
        var accounts = new UserAccountService(store);
        var management = new BusinessManagementService(store);
        var userId = await accounts.GetOrCreateAsync($"+1{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}");
        var business = await management.CreateBusinessAsync(userId, $"Outbox {Guid.NewGuid():N}", "Europe/Moscow");
        var schedule = WeeklySchedule.Create(Enum.GetValues<DayOfWeek>().Select(day =>
            new DailyWorkingHours(day, new TimeOnly(9, 0), new TimeOnly(18, 0))));
        var room = await management.SaveRoomAsync(userId, business.Id, null, "Main room", schedule.Days);
        var category = new TariffCategory(Guid.NewGuid(), "Hourly", 0);
        var pricing = new PricingService(new EfBookingStore(fixture.ContextFactory));
        TariffRule[] rules =
        [
            .. Enum.GetValues<DayOfWeek>()
                .Select(day => new TariffRule(category.Id, day, 9 * 60, 18 * 60, 600m))
        ];
        await pricing.SaveTariffPlanAsync(userId, business.Id, room.Id, 0, [category], rules);
        return new TestTenant(userId, business, room, 1);
    }

    /// <summary>Создаёт клиентскую учётную запись, не связанную с компанией.</summary>
    /// <returns>Идентификатор клиента.</returns>
    private async Task<Guid> CreateUserAsync()
    {
        var store = new EfBusinessManagementStore(fixture.ContextFactory);
        return await new UserAccountService(store).GetOrCreateAsync($"+1{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}");
    }

    /// <summary>Создаёт административную команду для первого часа расписания.</summary>
    /// <param name="tenant">Компания и зал.</param>
    /// <param name="clientName">Имя клиента.</param>
    /// <param name="startHour">Локальный час начала.</param>
    /// <param name="endHour">Локальный час окончания.</param>
    /// <returns>Команда с ожидаемой версией тарифа.</returns>
    private static CreateBookingCommand CreateAdminCommand(TestTenant tenant, string clientName, int startHour, int endHour)
    {
        return new CreateBookingCommand(tenant.Business.Id, tenant.Room.Id, clientName, Local(startHour), Local(endHour), null, null,
            Guid.NewGuid().ToString("N"), tenant.TariffVersion);
    }

    /// <summary>Создаёт команду клиентского бронирования по публичному slug компании.</summary>
    /// <param name="tenant">Компания и зал.</param>
    /// <param name="clientName">Имя клиента.</param>
    /// <param name="startHour">Локальный час начала.</param>
    /// <param name="endHour">Локальный час окончания.</param>
    /// <param name="idempotencyKey">Ключ повторной отправки.</param>
    /// <returns>Команда клиентского создания.</returns>
    private static CreatePublicBookingCommand CreatePublicCommand(
        TestTenant tenant,
        string clientName,
        int startHour,
        int endHour,
        string idempotencyKey)
    {
        return new CreatePublicBookingCommand(tenant.Business.Slug, tenant.Room.Id, clientName, Local(startHour), Local(endHour), null, null,
            idempotencyKey, tenant.TariffVersion);
    }

    /// <summary>Создаёт локальное время фиксированного понедельника тестовой недели.</summary>
    /// <param name="hour">Час суток.</param>
    /// <returns>Дата-время без заданного часового пояса.</returns>
    private static DateTime Local(int hour)
    {
        return new DateTime(2026, 1, 5, hour, 0, 0, DateTimeKind.Unspecified);
    }

    /// <summary>Хранит созданные данные тестового tenant.</summary>
    /// <param name="UserId">Идентификатор администратора.</param>
    /// <param name="Business">Созданная компания.</param>
    /// <param name="Room">Созданный зал.</param>
    /// <param name="TariffVersion">Версия установленного тарифа.</param>
    private sealed record TestTenant(Guid UserId, BusinessSummary Business, RoomSummary Room, long TariffVersion);

}