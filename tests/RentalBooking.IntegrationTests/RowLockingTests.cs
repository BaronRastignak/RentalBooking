using System.Reflection;
using EntityFrameworkCore.Locking;
using EntityFrameworkCore.Locking.Exceptions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RentalBooking.Core.Bookings;
using RentalBooking.Infrastructure.Bookings;
using RentalBooking.Infrastructure.Businesses;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.IntegrationTests;

/// <summary>Проверяет блокировки строк хранилищ на настоящем PostgreSQL.</summary>
/// <param name="fixture">Фикстура с мигрированной базой PostgreSQL.</param>
public sealed class RowLockingTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    /// <summary>Проверяет изоляцию компании, удержание и освобождение блокировки каждым методом хранилища.</summary>
    /// <param name="method">Проверяемый метод блокировки.</param>
    [Theory]
    [InlineData("BookingRoom")]
    [InlineData("BusinessRoom")]
    [InlineData("Booking")]
    public async Task StoreLocksOnlyMatchingRowsUntilTransactionEnds(string method)
    {
        var (businessId, otherBusinessId, roomId, otherRoomId, bookingId, otherBookingId) = await SeedAsync();
        var isBooking = method == "Booking";
        var rowId = isBooking ? bookingId : roomId;
        var otherRowId = isBooking ? otherBookingId : otherRoomId;

        await using var owner = await fixture.ContextFactory.CreateDbContextAsync();
        await using var ownerTransaction = await owner.Database.BeginTransactionAsync();
        Assert.Equal(Guid.Empty, await LockFromStoreAsync(method, owner, otherBusinessId, rowId));

        await using var contender = await fixture.ContextFactory.CreateDbContextAsync();
        await using (var transaction = await contender.Database.BeginTransactionAsync())
        {
            Assert.Equal(rowId, await LockWithoutWaitingAsync(contender, isBooking, rowId));
            await transaction.CommitAsync();
        }

        Assert.Equal(rowId, await LockFromStoreAsync(method, owner, businessId, rowId));
        Assert.Empty(owner.ChangeTracker.Entries());

        await using (var transaction = await contender.Database.BeginTransactionAsync())
        {
            Assert.Equal(otherRowId, await LockWithoutWaitingAsync(contender, isBooking, otherRowId));
            var exception = await Assert.ThrowsAsync<LockTimeoutException>(() => LockWithoutWaitingAsync(contender, isBooking, rowId));
            var postgresException = Assert.IsType<PostgresException>(exception.InnerException);
            Assert.Equal(PostgresErrorCodes.LockNotAvailable, postgresException.SqlState);
            await transaction.RollbackAsync();
        }

        await ownerTransaction.CommitAsync();
        await using (var transaction = await contender.Database.BeginTransactionAsync())
        {
            Assert.Equal(rowId, await LockWithoutWaitingAsync(contender, isBooking, rowId));
            await transaction.CommitAsync();
        }
    }

    /// <summary>Вызывает фактический приватный метод блокировки соответствующего хранилища.</summary>
    /// <param name="method">Имя сценария блокировки.</param>
    /// <param name="context">Контекст с открытой транзакцией.</param>
    /// <param name="businessId">Идентификатор компании для фильтра.</param>
    /// <param name="rowId">Идентификатор зала или брони.</param>
    /// <returns>Идентификатор заблокированной записи либо пустой идентификатор.</returns>
    private static async Task<Guid> LockFromStoreAsync(string method, AppDbContext context, Guid businessId, Guid rowId)
    {
        var type = method == "BusinessRoom" ? typeof(EfBusinessManagementStore) : typeof(EfBookingStore);
        var methodName = method switch
        {
            "BookingRoom" => "LockRoomsAsync",
            "BusinessRoom" => "LockRoomAsync",
            "Booking" => "LockBookingAsync",
            _ => throw new ArgumentOutOfRangeException(nameof(method))
        };
        var lockMethod = type.GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Method {methodName} not found.");
        object rowArgument = method == "BookingRoom" ? new[] { rowId } : rowId;
        var task = lockMethod.Invoke(null, [context, businessId, rowArgument, CancellationToken.None]);
        if (task is Task<HashSet<Guid>> roomsTask)
        {
            var rooms = await roomsTask;
            return rooms.SingleOrDefault();
        }

        return await (Task<Guid>) task!;
    }

    /// <summary>Пытается получить независимую блокировку строки без ожидания.</summary>
    /// <param name="context">Контекст с независимой транзакцией.</param>
    /// <param name="isBooking">Признак блокировки бронирования вместо зала.</param>
    /// <param name="rowId">Идентификатор строки.</param>
    /// <returns>Идентификатор заблокированной строки.</returns>
    private static Task<Guid> LockWithoutWaitingAsync(AppDbContext context, bool isBooking, Guid rowId)
    {
        if (isBooking)
        {
            return context.Bookings.Where(booking => booking.Id == rowId)
                .ForUpdate(LockBehavior.NoWait).Select(booking => booking.Id).SingleAsync();
        }

        return context.Rooms.Where(room => room.Id == rowId)
            .ForUpdate(LockBehavior.NoWait).Select(room => room.Id).SingleAsync();
    }

    /// <summary>Создаёт две независимые компании с залами и бронями.</summary>
    /// <returns>Идентификаторы компаний, залов и бронирований.</returns>
    private async Task<(Guid, Guid, Guid, Guid, Guid, Guid)> SeedAsync()
    {
        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        var user = new UserEntity
        {
            Id = Guid.NewGuid(),
            NormalizedPhone = $"+1{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        var business = NewBusiness();
        var otherBusiness = NewBusiness();
        var room = new RoomEntity { Id = Guid.NewGuid(), BusinessId = business.Id, Name = "Room" };
        var otherRoom = new RoomEntity { Id = Guid.NewGuid(), BusinessId = otherBusiness.Id, Name = "Room" };
        var booking = NewBooking(user.Id, business.Id, room.Id);
        var otherBooking = NewBooking(user.Id, otherBusiness.Id, otherRoom.Id);
        context.Users.Add(user);
        context.Businesses.AddRange(business, otherBusiness);
        context.Rooms.AddRange(room, otherRoom);
        context.Bookings.AddRange(booking, otherBooking);
        await context.SaveChangesAsync();
        return (business.Id, otherBusiness.Id, room.Id, otherRoom.Id, booking.Id, otherBooking.Id);
    }

    /// <summary>Создаёт компанию с уникальным адресом.</summary>
    /// <returns>Новая компания.</returns>
    private static BusinessEntity NewBusiness()
    {
        return new BusinessEntity
        {
            Id = Guid.NewGuid(),
            Name = "Lock test",
            Slug = $"lock-{Guid.NewGuid():N}",
            TimeZoneId = "Europe/Moscow",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
    }

    /// <summary>Создаёт тестовую бронь для указанной компании и зала.</summary>
    /// <param name="userId">Идентификатор создателя.</param>
    /// <param name="businessId">Идентификатор компании.</param>
    /// <param name="roomId">Идентификатор зала.</param>
    /// <returns>Новая бронь.</returns>
    private static BookingEntity NewBooking(Guid userId, Guid businessId, Guid roomId)
    {
        return new BookingEntity
        {
            Id = Guid.NewGuid(),
            BusinessId = businessId,
            RoomId = roomId,
            CreatedByUserId = userId,
            ClientName = "Test",
            StartUtc = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero),
            EndUtc = new DateTimeOffset(2026, 1, 5, 10, 0, 0, TimeSpan.Zero),
            Status = BookingStatus.Confirmed,
            Version = 1,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
    }
}