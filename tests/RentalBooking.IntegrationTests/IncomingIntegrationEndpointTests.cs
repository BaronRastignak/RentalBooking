extern alias RentalBookingWeb;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Integrations;
using RentalBooking.Infrastructure.Integrations;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.IntegrationTests;

/// <summary>Проверяет доступ к входящему integration API на PostgreSQL.</summary>
/// <param name="fixture">Фикстура с мигрированной базой PostgreSQL.</param>
public sealed class IncomingIntegrationEndpointTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    /// <summary>Не допускает чтение брони без секрета интеграционного подключения.</summary>
    [Fact]
    public async Task BookingReadRequiresIntegrationSecret()
    {
        await using WebApplicationFactory<RentalBookingWeb::Program> factory = CreateFactory();
        using var client = CreateClient(factory);

        var response = await client.GetAsync($"/api/v1/bookings/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Проверяет tenant-изоляцию, inbox-повтор, конфликт содержимого и подавление webhook echo.</summary>
    [Fact]
    public async Task IncomingStatusChangeIsScopedDeduplicatedAndDoesNotCreateOutboxEcho()
    {
        var firstTenant = await CreateTenantAsync();
        var otherTenant = await CreateTenantAsync();
        await using WebApplicationFactory<RentalBookingWeb::Program> factory = CreateFactory();
        using var client = CreateClient(factory);

        using var authorizedRead = await SendReadAsync(client, firstTenant.Secret, firstTenant.BookingId);
        Assert.Equal(HttpStatusCode.OK, authorizedRead.StatusCode);
        var readBody = await authorizedRead.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Private customer name", readBody, StringComparison.Ordinal);

        using var crossTenantRead = await SendReadAsync(client, firstTenant.Secret, otherTenant.BookingId);
        Assert.Equal(HttpStatusCode.NotFound, crossTenantRead.StatusCode);
        using var crossTenantMutation = await SendEventAsync(
            client,
            firstTenant.Secret,
            CreateStatusEvent(otherTenant.BookingId, Guid.NewGuid(), 1, BookingStatus.Pending));
        Assert.Equal(HttpStatusCode.NotFound, crossTenantMutation.StatusCode);
        using var wrongSecretRead = await SendReadAsync(client, "unknown-secret", firstTenant.BookingId);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongSecretRead.StatusCode);

        var incomingEvent = CreateStatusEvent(firstTenant.BookingId, Guid.NewGuid(), 1, BookingStatus.Pending);
        using var firstResponse = await client.PostAsJsonAsync("/api/v1/integrations/events", incomingEvent);
        Assert.True(
            firstResponse.StatusCode == HttpStatusCode.Unauthorized,
            $"{firstResponse.StatusCode} {firstResponse.Content.Headers.ContentType}: " +
            await firstResponse.Content.ReadAsStringAsync());

        using var authorizedRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/events");
        authorizedRequest.Headers.Add("X-Integration-Secret", firstTenant.Secret);
        authorizedRequest.Content = JsonContent.Create(incomingEvent);
        using var appliedResponse = await client.SendAsync(authorizedRequest);
        Assert.Equal(HttpStatusCode.OK, appliedResponse.StatusCode);
        using var appliedJson = JsonDocument.Parse(await appliedResponse.Content.ReadAsStringAsync());
        Assert.Equal(2, appliedJson.RootElement.GetProperty("bookingVersion").GetInt64());
        Assert.Equal("Pending", appliedJson.RootElement.GetProperty("status").GetString());

        using var duplicateRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/events");
        duplicateRequest.Headers.Add("X-Integration-Secret", firstTenant.Secret);
        duplicateRequest.Content = JsonContent.Create(incomingEvent);
        using var duplicateResponse = await client.SendAsync(duplicateRequest);
        Assert.Equal(HttpStatusCode.OK, duplicateResponse.StatusCode);
        using var duplicateJson = JsonDocument.Parse(await duplicateResponse.Content.ReadAsStringAsync());
        Assert.True(duplicateJson.RootElement.GetProperty("duplicate").GetBoolean());

        var changedContent = CreateStatusEvent(firstTenant.BookingId, incomingEvent.EventId, 1, BookingStatus.Confirmed);
        using var conflictRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/events");
        conflictRequest.Headers.Add("X-Integration-Secret", firstTenant.Secret);
        conflictRequest.Content = JsonContent.Create(changedContent);
        using var conflictResponse = await client.SendAsync(conflictRequest);
        Assert.Equal(HttpStatusCode.Conflict, conflictResponse.StatusCode);

        await using var verify = await fixture.ContextFactory.CreateDbContextAsync();
        var booking = await verify.Bookings.AsNoTracking().SingleAsync(item => item.Id == firstTenant.BookingId);
        Assert.Equal(BookingStatus.Pending, booking.Status);
        Assert.Equal(2, booking.Version);
        Assert.Empty(await verify.OutboxMessages.Where(item => item.BookingId == firstTenant.BookingId).ToListAsync());
        Assert.Single(await verify.IntegrationInboxMessages
            .Where(item => item.IntegrationConnectionId == firstTenant.ConnectionId)
            .ToListAsync());
    }

    /// <summary>Применяет конкурентные точные повторы одного события ровно один раз.</summary>
    [Fact]
    public async Task ConcurrentDuplicateEventReturnsOneAppliedAndOneDuplicateResult()
    {
        var tenant = await CreateTenantAsync();
        await using WebApplicationFactory<RentalBookingWeb::Program> factory = CreateFactory();
        using var client = CreateClient(factory);
        var incomingEvent = CreateStatusEvent(tenant.BookingId, Guid.NewGuid(), 1, BookingStatus.Pending);

        var responses = await Task.WhenAll(
            SendEventAsync(client, tenant.Secret, incomingEvent),
            SendEventAsync(client, tenant.Secret, incomingEvent));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var duplicateResults = new List<bool>();
        foreach (var response in responses)
        {
            using (response)
            using (var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
            {
                duplicateResults.Add(json.RootElement.GetProperty("duplicate").GetBoolean());
            }
        }

        Assert.Single(duplicateResults, duplicate => !duplicate);
        Assert.Single(duplicateResults, duplicate => duplicate);
        await using var verify = await fixture.ContextFactory.CreateDbContextAsync();
        var booking = await verify.Bookings.AsNoTracking().SingleAsync(item => item.Id == tenant.BookingId);
        Assert.Equal(BookingStatus.Pending, booking.Status);
        Assert.Equal(2, booking.Version);
        Assert.Single(await verify.IntegrationInboxMessages
            .Where(item => item.IntegrationConnectionId == tenant.ConnectionId)
            .ToListAsync());
        Assert.Empty(await verify.OutboxMessages.Where(item => item.BookingId == tenant.BookingId).ToListAsync());
    }

    /// <summary>Сериализует конкурирующие отмены по версии и не восстанавливает отменённую бронь.</summary>
    [Fact]
    public async Task ConcurrentCancellationUsesExpectedVersionAndIsTerminal()
    {
        var tenant = await CreateTenantAsync();
        await using WebApplicationFactory<RentalBookingWeb::Program> factory = CreateFactory();
        using var client = CreateClient(factory);
        var firstCancel = CreateCancelEvent(tenant.BookingId, Guid.NewGuid(), 1);
        var secondCancel = CreateCancelEvent(tenant.BookingId, Guid.NewGuid(), 1);

        HttpResponseMessage[] responses = await Task.WhenAll(
            SendEventAsync(client, tenant.Secret, firstCancel),
            SendEventAsync(client, tenant.Secret, secondCancel));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        foreach (var response in responses)
        {
            response.Dispose();
        }

        using var restoreRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/events");
        restoreRequest.Headers.Add("X-Integration-Secret", tenant.Secret);
        restoreRequest.Content = JsonContent.Create(
            CreateStatusEvent(tenant.BookingId, Guid.NewGuid(), 2, BookingStatus.Confirmed));
        using var restoreResponse = await client.SendAsync(restoreRequest);
        Assert.Equal(HttpStatusCode.Conflict, restoreResponse.StatusCode);

        await using var verify = await fixture.ContextFactory.CreateDbContextAsync();
        var booking = await verify.Bookings.AsNoTracking().SingleAsync(item => item.Id == tenant.BookingId);
        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.Equal(2, booking.Version);
        Assert.Empty(await verify.OutboxMessages.Where(item => item.BookingId == tenant.BookingId).ToListAsync());
        Assert.Single(await verify.IntegrationInboxMessages
            .Where(item => item.IntegrationConnectionId == tenant.ConnectionId)
            .ToListAsync());
    }

    /// <summary>Создаёт Web host с базой текущей PostgreSQL-фикстуры.</summary>
    /// <returns>Изолированный HTTP-клиент интеграционных маршрутов.</returns>
    private WebApplicationFactory<RentalBookingWeb::Program> CreateFactory()
    {
        return new WebApplicationFactory<RentalBookingWeb::Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ConnectionStrings:Database", fixture.ConnectionString);
                builder.UseSetting("DemoMode:Enabled", "false");
            });
    }

    /// <summary>Создаёт HTTP-клиент с HTTPS-схемой, требуемой secure antiforgery cookies.</summary>
    /// <param name="factory">Тестовый Web host.</param>
    /// <returns>Клиент для защищённых API-запросов.</returns>
    private static HttpClient CreateClient(WebApplicationFactory<RentalBookingWeb::Program> factory)
    {
        return factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
    }

    /// <summary>Создаёт тестовую компанию, бронь и единственный принадлежащий компании секрет.</summary>
    /// <returns>Идентификаторы и секрет нового тестового подключения.</returns>
    private async Task<TestTenant> CreateTenantAsync()
    {
        var businessId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roomId = Guid.NewGuid();
        var bookingId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var secret = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        context.Businesses.Add(new BusinessEntity
        {
            Id = businessId,
            Name = "Integration test business",
            Slug = $"test-{Guid.NewGuid():N}",
            TimeZoneId = "Europe/Moscow",
            Currency = "RUB",
            CreatedAtUtc = now
        });
        context.Users.Add(new UserEntity
        {
            Id = userId,
            NormalizedPhone = $"+7{Guid.NewGuid():N}"[..12],
            CreatedAtUtc = now
        });
        context.Rooms.Add(new RoomEntity
        {
            Id = roomId,
            BusinessId = businessId,
            Name = "Integration room"
        });
        context.Bookings.Add(new BookingEntity
        {
            Id = bookingId,
            BusinessId = businessId,
            RoomId = roomId,
            CreatedByUserId = userId,
            ClientName = "Private customer name",
            StartUtc = now.AddDays(1),
            EndUtc = now.AddDays(1).AddHours(1),
            Status = BookingStatus.Confirmed,
            Version = 1,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            CreatedAtUtc = now
        });
        context.IntegrationConnections.Add(new IntegrationConnectionEntity
        {
            Id = connectionId,
            BusinessId = businessId,
            Name = "test-connection",
            SecretHash = IntegrationSecretHasher.Compute(secret),
            CreatedAtUtc = now
        });
        await context.SaveChangesAsync();
        return new TestTenant(bookingId, connectionId, secret);
    }

    /// <summary>Отправляет аутентифицированный запрос чтения брони.</summary>
    /// <param name="client">HTTP-клиент для Web host.</param>
    /// <param name="secret">Секрет tenant-bound подключения.</param>
    /// <param name="bookingId">Идентификатор брони.</param>
    /// <returns>HTTP-ответ чтения.</returns>
    private static Task<HttpResponseMessage> SendReadAsync(HttpClient client, string secret, Guid bookingId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/bookings/{bookingId}");
        request.Headers.Add("X-Integration-Secret", secret);
        return client.SendAsync(request);
    }

    /// <summary>Отправляет входящее событие с выделенным секретом компании.</summary>
    /// <param name="client">HTTP-клиент для Web host.</param>
    /// <param name="secret">Секрет tenant-bound подключения.</param>
    /// <param name="incomingEvent">Команда, отправляемая в API.</param>
    /// <returns>HTTP-ответ обработки.</returns>
    private static Task<HttpResponseMessage> SendEventAsync(
        HttpClient client,
        string secret,
        IncomingIntegrationEvent incomingEvent)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/integrations/events");
        request.Headers.Add("X-Integration-Secret", secret);
        request.Content = JsonContent.Create(incomingEvent);
        return client.SendAsync(request);
    }

    /// <summary>Создаёт входящее событие смены активного статуса.</summary>
    /// <param name="bookingId">Идентификатор брони.</param>
    /// <param name="eventId">Идентификатор события.</param>
    /// <param name="expectedVersion">Ожидаемая версия брони.</param>
    /// <param name="status">Целевой активный статус.</param>
    /// <returns>Нормализованный JSON-конверт смены статуса.</returns>
    private static IncomingIntegrationEvent CreateStatusEvent(
        Guid bookingId,
        Guid eventId,
        long expectedVersion,
        BookingStatus status)
    {
        return new IncomingIntegrationEvent(
            eventId,
            bookingId,
            expectedVersion,
            "booking.status_changed",
            JsonSerializer.SerializeToElement(new { status = status.ToString() }));
    }

    /// <summary>Создаёт входящее событие окончательной отмены.</summary>
    /// <param name="bookingId">Идентификатор брони.</param>
    /// <param name="eventId">Идентификатор события.</param>
    /// <param name="expectedVersion">Ожидаемая версия брони.</param>
    /// <returns>Нормализованный JSON-конверт отмены.</returns>
    private static IncomingIntegrationEvent CreateCancelEvent(Guid bookingId, Guid eventId, long expectedVersion)
    {
        return new IncomingIntegrationEvent(
            eventId,
            bookingId,
            expectedVersion,
            "booking.cancelled",
            JsonSerializer.SerializeToElement(new { }));
    }

    /// <summary>Хранит идентификаторы тестовой брони и её подключения.</summary>
    /// <param name="BookingId">Идентификатор брони.</param>
    /// <param name="ConnectionId">Идентификатор подключения.</param>
    /// <param name="Secret">Единственный секрет подключения.</param>
    private sealed record TestTenant(Guid BookingId, Guid ConnectionId, string Secret);
}