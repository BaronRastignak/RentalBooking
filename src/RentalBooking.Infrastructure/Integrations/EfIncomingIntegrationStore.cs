using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EntityFrameworkCore.Locking;
using Microsoft.EntityFrameworkCore;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Integrations;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.Infrastructure.Integrations;

/// <summary>Аутентифицирует по tenant-bound хешу и атомарно обрабатывает inbox-события PostgreSQL.</summary>
/// <param name="contextFactory">Фабрика короткоживущих контекстов базы данных.</param>
public sealed class EfIncomingIntegrationStore(IDbContextFactory<AppDbContext> contextFactory)
    : IIncomingIntegrationStore
{
    /// <summary>Возвращает только безопасные сведения о брони компании, привязанной к секрету.</summary>
    /// <param name="secret">Секрет подключения из заголовка HTTP-запроса.</param>
    /// <param name="bookingId">Идентификатор брони.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Сведения о своей брони или <see langword="null"/>.</returns>
    public async Task<IntegrationBookingView?> GetBookingAsync(
        string secret,
        Guid bookingId,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var connection = await ResolveConnectionAsync(context, secret, cancellationToken);
        return await (
            from booking in context.Bookings.AsNoTracking()
            join room in context.Rooms.AsNoTracking()
                on new { booking.BusinessId, booking.RoomId } equals new { room.BusinessId, RoomId = room.Id }
            where booking.BusinessId == connection.BusinessId && booking.Id == bookingId
            select new IntegrationBookingView(
                booking.Id,
                room.Name,
                booking.StartUtc,
                booking.EndUtc,
                booking.Status,
                booking.Version,
                booking.TotalPrice,
                booking.PriceCurrency))
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>Атомарно фиксирует inbox-ключ, изменение брони и сохранённый результат запроса.</summary>
    /// <param name="secret">Секрет подключения из заголовка HTTP-запроса.</param>
    /// <param name="incomingEvent">Неизменяемый конверт входящего события.</param>
    /// <param name="requestedStatus">Целевой активный статус либо <see langword="null"/> для отмены.</param>
    /// <param name="cancel">Признак окончательной отмены.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Первичный или сохранённый результат обработки.</returns>
    public async Task<IncomingIntegrationResult> ApplyEventAsync(
        string secret,
        IncomingIntegrationEvent incomingEvent,
        BookingStatus? requestedStatus,
        bool cancel,
        CancellationToken cancellationToken)
    {
        var eventJson = JsonSerializer.Serialize(incomingEvent, JsonOptions);
        var contentHash = IntegrationSecretHasher.Compute(eventJson);
        var receivedAtUtc = DateTimeOffset.UtcNow;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var connection = await ResolveConnectionAsync(context, secret, cancellationToken);
        var inserted = await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "integration_inbox_messages"
                ("IntegrationConnectionId", "EventId", "BookingId", "EventJson", "ContentHash", "ResultJson", "ReceivedAtUtc", "ProcessedAtUtc")
            VALUES
                ({connection.Id}, {incomingEvent.EventId}, {incomingEvent.BookingId}, CAST({eventJson} AS jsonb), {contentHash}, NULL, {receivedAtUtc}, NULL)
            ON CONFLICT ("IntegrationConnectionId", "EventId") DO NOTHING
            """, cancellationToken);

        if (inserted == 0)
        {
            var existing = await context.IntegrationInboxMessages.AsNoTracking().SingleAsync(
                message => message.IntegrationConnectionId == connection.Id && message.EventId == incomingEvent.EventId,
                cancellationToken);
            if (!string.Equals(existing.ContentHash, contentHash, StringComparison.Ordinal))
            {
                throw new BookingConflictException("integration.eventIdContentConflict");
            }

            if (existing.ResultJson is null)
            {
                throw new BookingConflictException("integration.eventResultUnavailable");
            }

            var savedResult = JsonSerializer.Deserialize<IncomingIntegrationResult>(existing.ResultJson, JsonOptions)
                              ?? throw new BookingConflictException("integration.eventResultUnavailable");
            await transaction.CommitAsync(cancellationToken);
            return savedResult with { Duplicate = true };
        }

        var lockedBookingId = await context.Bookings.AsNoTracking()
            .Where(booking => booking.BusinessId == connection.BusinessId && booking.Id == incomingEvent.BookingId)
            .ForUpdate()
            .Select(booking => booking.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (lockedBookingId == Guid.Empty)
        {
            throw new IntegrationBookingNotFoundException();
        }

        var booking = await context.Bookings.SingleAsync(
            candidate => candidate.BusinessId == connection.BusinessId && candidate.Id == incomingEvent.BookingId,
            cancellationToken);
        var lockedRoomId = await context.Rooms.AsNoTracking()
            .Where(room => room.BusinessId == connection.BusinessId && room.Id == booking.RoomId)
            .ForUpdate()
            .Select(room => room.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (lockedRoomId == Guid.Empty)
        {
            throw new IntegrationBookingNotFoundException();
        }

        if (booking.Version != incomingEvent.ExpectedVersion)
        {
            throw new BookingConflictException("integration.versionConflict");
        }

        booking.Status = IncomingBookingStatusRules.Resolve(booking.Status, requestedStatus, cancel);
        booking.Version++;
        var result = new IncomingIntegrationResult(
            incomingEvent.EventId,
            booking.Id,
            booking.Version,
            booking.Status,
            false);
        var resultJson = JsonSerializer.Serialize(result, JsonOptions);
        await context.SaveChangesAsync(cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "integration_inbox_messages"
            SET "ResultJson" = CAST({resultJson} AS jsonb), "ProcessedAtUtc" = {DateTimeOffset.UtcNow}
            WHERE "IntegrationConnectionId" = {connection.Id} AND "EventId" = {incomingEvent.EventId}
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    /// <summary>Находит включённое подключение по хешу и проверяет его без сравнения открытых секретов.</summary>
    /// <param name="context">Текущий контекст запроса или транзакции.</param>
    /// <param name="secret">Предъявленный открытый секрет.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Подключение с доверенным идентификатором компании.</returns>
    /// <exception cref="IntegrationAuthenticationException">Секрет отсутствует, неизвестен или отключён.</exception>
    private static async Task<IntegrationConnectionEntity> ResolveConnectionAsync(
        AppDbContext context,
        string secret,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new IntegrationAuthenticationException();
        }

        var suppliedHash = IntegrationSecretHasher.Compute(secret);
        var connection = await context.IntegrationConnections.SingleOrDefaultAsync(
            candidate => candidate.IsEnabled && candidate.SecretHash == suppliedHash,
            cancellationToken);
        if (connection is null)
        {
            throw new IntegrationAuthenticationException();
        }

        var expectedBytes = Convert.FromHexString(connection.SecretHash);
        var suppliedBytes = Convert.FromHexString(suppliedHash);
        if (!CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes))
        {
            throw new IntegrationAuthenticationException();
        }

        return connection;
    }

    /// <summary>Сериализует входящие конверты и их результаты с общей настройкой JSON.</summary>
    private static JsonSerializerOptions JsonOptions => new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
}

/// <summary>Вычисляет устойчивое представление случайных интеграционных секретов.</summary>
public static class IntegrationSecretHasher
{
    /// <summary>Возвращает SHA-256-хеш значения без сохранения исходного секрета.</summary>
    /// <param name="secret">Случайный секрет интеграционного подключения.</param>
    /// <returns>Хеш фиксированной длины в верхнем регистре hex.</returns>
    public static string Compute(string secret)
    {
        var secretBytes = Encoding.UTF8.GetBytes(secret);
        return Convert.ToHexString(SHA256.HashData(secretBytes));
    }
}