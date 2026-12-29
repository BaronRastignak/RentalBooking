using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EntityFrameworkCore.Locking;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Integrations;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.Infrastructure.Integrations;

/// <summary>Аутентифицирует по tenant-bound хешу и атомарно обрабатывает inbox-события PostgreSQL.</summary>
/// <param name="contextFactory">Фабрика короткоживущих контекстов базы данных.</param>
public sealed class EfIncomingIntegrationStore(IDbContextFactory<AppDbContext> contextFactory)
    : IIncomingIntegrationStore
{
    /// <summary>Задаёт единственное подключение, используемое для входящих событий компании.</summary>
    private const string ExternalDemoConnectionName = "external-demo";

    /// <inheritdoc />
    public async Task<string> RotateSecretForAdministratorAsync(
        Guid userId,
        Guid businessId,
        CancellationToken cancellationToken)
    {
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var secretHash = IntegrationSecretHasher.Compute(secret);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, businessId, cancellationToken);

        var lockedBusinessId = await context.Businesses.AsNoTracking()
            .Where(business => business.Id == businessId)
            .ForUpdate()
            .Select(business => business.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (lockedBusinessId == Guid.Empty)
        {
            throw new BusinessAccessDeniedException();
        }

        var connection = await context.IntegrationConnections.SingleOrDefaultAsync(
            candidate => candidate.BusinessId == businessId && candidate.Name == ExternalDemoConnectionName,
            cancellationToken);
        if (connection is null)
        {
            context.IntegrationConnections.Add(new IntegrationConnectionEntity
            {
                Id = Guid.NewGuid(),
                BusinessId = businessId,
                Name = ExternalDemoConnectionName,
                SecretHash = secretHash,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
        }
        else
        {
            connection.SecretHash = secretHash;
            connection.IsEnabled = true;
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return secret;
    }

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
        var inboxMessage = new IntegrationInboxMessageEntity
        {
            IntegrationConnectionId = connection.Id,
            EventId = incomingEvent.EventId,
            BookingId = incomingEvent.BookingId,
            EventJson = eventJson,
            ContentHash = contentHash,
            ReceivedAtUtc = receivedAtUtc
        };
        context.IntegrationInboxMessages.Add(inboxMessage);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsInboxPrimaryKeyConflict(exception))
        {
            context.Entry(inboxMessage).State = EntityState.Detached;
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
        inboxMessage.ResultJson = JsonSerializer.Serialize(result, JsonOptions);
        inboxMessage.ProcessedAtUtc = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    /// <summary>Распознаёт только конфликт уникального ключа входящего inbox-события.</summary>
    /// <param name="exception">Ошибка сохранения EF Core.</param>
    /// <returns><see langword="true"/>, если PostgreSQL сообщил о конфликте первичного ключа inbox.</returns>
    private static bool IsInboxPrimaryKeyConflict(DbUpdateException exception)
    {
        return exception.GetBaseException() is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "PK_integration_inbox_messages"
        };
    }

    /// <summary>Проверяет связь пользователя с указанной компанией в роли администратора.</summary>
    /// <param name="context">Текущий контекст операции.</param>
    /// <param name="userId">Идентификатор пользователя из доверенного контекста.</param>
    /// <param name="businessId">Идентификатор компании.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <exception cref="BusinessAccessDeniedException">Пользователь не является администратором компании.</exception>
    private static async Task EnsureAdministratorAsync(
        AppDbContext context,
        Guid userId,
        Guid businessId,
        CancellationToken cancellationToken)
    {
        var isAdministrator = await context.BusinessMemberships.AnyAsync(
            membership => membership.BusinessId == businessId &&
                          membership.UserId == userId &&
                          membership.Role == "Administrator",
            cancellationToken);
        if (!isAdministrator)
        {
            throw new BusinessAccessDeniedException();
        }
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