using Microsoft.EntityFrameworkCore;
using RentalBooking.Infrastructure.Persistence;

namespace RentalBooking.IntegrationTests;

/// <summary>Проверяет ограничения базы данных для интервалов расписания и уникальности нормализованных номеров телефонов.</summary>
/// <param name="fixture">Фикстура PostgreSQL для этого класса тестов.</param>
public sealed class PostgresConstraintTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    /// <summary>Отклоняет интервал работы, в котором время закрытия предшествует времени открытия.</summary>
    [Fact]
    public async Task InvalidScheduleIntervalIsRejectedByPostgres()
    {
        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        var user = new UserEntity { Id = Guid.NewGuid(), NormalizedPhone = "+12025550103", CreatedAtUtc = DateTimeOffset.UtcNow };
        context.Users.Add(user);
        var business = new BusinessEntity
        {
            Id = Guid.NewGuid(),
            Name = "Constraint studio",
            Slug = $"constraint-{Guid.NewGuid():N}",
            TimeZoneId = "Europe/Moscow",
            Currency = "RUB",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        context.Businesses.Add(business);
        context.BusinessMemberships.Add(new BusinessMembershipEntity
        {
            BusinessId = business.Id,
            UserId = user.Id,
            Role = "Administrator"
        });
        var room = new RoomEntity { Id = Guid.NewGuid(), BusinessId = business.Id, Name = "Constraint room" };
        context.Rooms.Add(room);
        context.WorkingHours.Add(new WorkingHoursEntity
        {
            BusinessId = business.Id,
            RoomId = room.Id,
            Day = DayOfWeek.Monday,
            OpensAt = new TimeOnly(18, 0),
            ClosesAt = new TimeOnly(9, 0)
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }

    /// <summary>Отклоняет создание второй учётной записи с уже сохранённым номером телефона.</summary>
    [Fact]
    public async Task DuplicateNormalizedPhoneIsRejectedByUniqueConstraint()
    {
        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        context.Users.Add(new UserEntity
        {
            Id = Guid.NewGuid(),
            NormalizedPhone = "+12025550104",
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await context.SaveChangesAsync();

        await using var duplicateContext = await fixture.ContextFactory.CreateDbContextAsync();
        duplicateContext.Users.Add(new UserEntity
        {
            Id = Guid.NewGuid(),
            NormalizedPhone = "+12025550104",
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => duplicateContext.SaveChangesAsync());
    }

    /// <summary>Отклоняет пересекающиеся тарифные интервалы одной категории и локального дня.</summary>
    [Fact]
    public async Task OverlappingTariffIntervalsAreRejectedByPostgres()
    {
        await using var context = await fixture.ContextFactory.CreateDbContextAsync();
        var business = new BusinessEntity
        {
            Id = Guid.NewGuid(),
            Name = "Tariff constraint studio",
            Slug = $"tariff-{Guid.NewGuid():N}",
            TimeZoneId = "Europe/Moscow",
            Currency = "RUB",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        var room = new RoomEntity { Id = Guid.NewGuid(), BusinessId = business.Id, Name = "Tariff room" };
        var category = new TariffCategoryEntity
        {
            BusinessId = business.Id,
            RoomId = room.Id,
            Id = Guid.NewGuid(),
            Name = "Hourly",
            MinimumDurationMinutes = 0
        };
        context.Businesses.Add(business);
        context.Rooms.Add(room);
        context.TariffCategories.Add(category);
        context.TariffRules.Add(new TariffRuleEntity
        {
            BusinessId = business.Id,
            RoomId = room.Id,
            CategoryId = category.Id,
            Day = DayOfWeek.Monday,
            StartMinute = 9 * 60,
            EndMinute = 11 * 60,
            HourlyRate = 600m
        });
        await context.SaveChangesAsync();

        context.TariffRules.Add(new TariffRuleEntity
        {
            BusinessId = business.Id,
            RoomId = room.Id,
            CategoryId = category.Id,
            Day = DayOfWeek.Monday,
            StartMinute = 10 * 60,
            EndMinute = 12 * 60,
            HourlyRate = 900m
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
    }
}
