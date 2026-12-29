using Microsoft.EntityFrameworkCore;
using RentalBooking.Core.Businesses;
using RentalBooking.Core.Integrations;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.Infrastructure.Integrations;

/// <summary>Реализует tenant-защищённое управление outbox и конкурентную аренду сообщений PostgreSQL.</summary>
/// <param name="contextFactory">Фабрика короткоживущих контекстов базы данных.</param>
public sealed class EfOutboxStore(IDbContextFactory<AppDbContext> contextFactory) : IOutboxStore
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxDeliverySummary>> GetForAdministratorAsync(
        Guid userId,
        Guid businessId,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, businessId, cancellationToken);
        List<OutboxDeliverySummary> rows = await context.OutboxMessages.AsNoTracking()
            .Where(message => message.BusinessId == businessId)
            .OrderByDescending(message => message.OccurredAtUtc)
            .Take(100)
            .Select(message => new OutboxDeliverySummary(
                message.EventId,
                message.BookingId,
                message.BookingVersion,
                message.EventType,
                message.Status,
                message.AttemptCount,
                message.OccurredAtUtc,
                message.DeliveredAtUtc,
                message.LastError))
            .ToListAsync(cancellationToken);
        return rows;
    }

    /// <inheritdoc />
    public async Task RetryDeadLetterForAdministratorAsync(
        Guid userId,
        Guid businessId,
        Guid eventId,
        DateTimeOffset availableAtUtc,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await EnsureAdministratorAsync(context, userId, businessId, cancellationToken);
        var message = await context.OutboxMessages.SingleOrDefaultAsync(
            item => item.EventId == eventId && item.BusinessId == businessId,
            cancellationToken) ?? throw new BusinessAccessDeniedException();
        if (message.Status == OutboxDeliveryStatus.DeadLetter)
        {
            message.Status = OutboxDeliveryStatus.Pending;
            message.AttemptCount = 0;
            message.AvailableAtUtc = availableAtUtc;
            message.LeaseUntilUtc = null;
            message.LeaseToken = null;
            message.LastError = null;
            await context.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxLease>> LeaseBatchAsync(
        int batchSize,
        DateTimeOffset nowUtc,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        if (batchSize < 1 || leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize), "Batch size and lease duration must be positive.");
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        List<OutboxMessageEntity> messages = await context.OutboxMessages.FromSqlInterpolated($"""
                                                                                               SELECT * FROM "outbox_messages" AS message
                                                                                               WHERE ((message."Status" = 'Pending' AND message."AvailableAtUtc" <= {nowUtc})
                                                                                                   OR (message."Status" = 'Processing' AND message."LeaseUntilUtc" <= {nowUtc}))
                                                                                                 AND NOT EXISTS (
                                                                                                   SELECT 1 FROM "outbox_messages" AS earlier
                                                                                                   WHERE earlier."BusinessId" = message."BusinessId"
                                                                                                     AND earlier."BookingId" = message."BookingId"
                                                                                                     AND earlier."BookingVersion" < message."BookingVersion"
                                                                                                     AND earlier."Status" <> 'Delivered')
                                                                                               ORDER BY message."AvailableAtUtc", message."OccurredAtUtc", message."EventId"
                                                                                               LIMIT {batchSize}
                                                                                               FOR UPDATE SKIP LOCKED
                                                                                               """)
            .ToListAsync(cancellationToken);

        foreach (var message in messages)
        {
            message.Status = OutboxDeliveryStatus.Processing;
            message.AttemptCount++;
            message.LeaseUntilUtc = nowUtc.Add(leaseDuration);
            message.LeaseToken = Guid.NewGuid();
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return [.. messages.Select(message => new OutboxLease(
            message.EventId,
            message.BusinessId,
            message.BookingId,
            message.BookingVersion,
            message.EventJson,
            message.LeaseToken!.Value,
            message.AttemptCount))];
    }

    /// <inheritdoc />
    public async Task<bool> MarkDeliveredAsync(
        Guid eventId,
        Guid leaseToken,
        DateTimeOffset deliveredAtUtc,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var changed = await context.OutboxMessages
            .Where(message => message.EventId == eventId && message.Status == OutboxDeliveryStatus.Processing &&
                              message.LeaseToken == leaseToken)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(message => message.Status, OutboxDeliveryStatus.Delivered)
                .SetProperty(message => message.DeliveredAtUtc, deliveredAtUtc)
                .SetProperty(message => message.LeaseUntilUtc, (DateTimeOffset?)null)
                .SetProperty(message => message.LeaseToken, (Guid?)null)
                .SetProperty(message => message.LastError, (string?)null), cancellationToken);
        return changed == 1;
    }

    /// <inheritdoc />
    public async Task<bool> MarkFailedAsync(
        Guid eventId,
        Guid leaseToken,
        DateTimeOffset availableAtUtc,
        bool deadLetter,
        string safeError,
        CancellationToken cancellationToken)
    {
        var normalizedError = safeError.Length <= 500 ? safeError : safeError[..500];
        var status = deadLetter ? OutboxDeliveryStatus.DeadLetter : OutboxDeliveryStatus.Pending;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var changed = await context.OutboxMessages
            .Where(message => message.EventId == eventId && message.Status == OutboxDeliveryStatus.Processing &&
                              message.LeaseToken == leaseToken)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(message => message.Status, status)
                .SetProperty(message => message.AvailableAtUtc, availableAtUtc)
                .SetProperty(message => message.LeaseUntilUtc, (DateTimeOffset?)null)
                .SetProperty(message => message.LeaseToken, (Guid?)null)
                .SetProperty(message => message.LastError, normalizedError), cancellationToken);
        return changed == 1;
    }

    /// <summary>Проверяет членство пользователя с ролью администратора в компании.</summary>
    /// <param name="context">Контекст базы данных.</param>
    /// <param name="userId">Идентификатор из доверенного контекста.</param>
    /// <param name="businessId">Идентификатор компании.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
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
}