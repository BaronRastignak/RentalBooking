using Microsoft.EntityFrameworkCore;
using RentalBooking.Infrastructure.Integrations;

namespace RentalBooking.Infrastructure.Persistence;

/// <summary>Создаёт воспроизводимый демонстрационный набор компаний, учётных записей, залов и расписаний.</summary>
public static class DemoDataSeeder
{
    /// <summary>Содержит неизменяемые идентификаторы демонстрационных компаний и номера телефонов владельцев.</summary>
    private static readonly (string Slug, string Name, string Phone)[] DemoBusinesses =
    [
        ("demo-studio-one", "Демо-студия 1", "+70000000001"),
        ("demo-studio-two", "Демо-студия 2", "+70000000002")
    ];

    /// <summary>Добавляет демонстрационные данные при включённом деморежиме, не дублируя существующие записи.</summary>
    /// <param name="contextFactory">Фабрика короткоживущих контекстов базы данных.</param>
    /// <param name="demoModeEnabled">Разрешены ли демонстрационные данные в этом развёртывании.</param>
    /// <param name="cancellationToken">Токен отмены операций с базой данных.</param>
    public static async Task SeedAsync(
        IDbContextFactory<AppDbContext> contextFactory,
        bool demoModeEnabled,
        CancellationToken cancellationToken = default)
    {
        await SeedAsync(contextFactory, demoModeEnabled, null, cancellationToken);
    }

    /// <summary>Добавляет демоданные и обновляет хеши настроенных входящих подключений.</summary>
    /// <param name="contextFactory">Фабрика короткоживущих контекстов базы данных.</param>
    /// <param name="demoModeEnabled">Разрешены ли демонстрационные данные в этом развёртывании.</param>
    /// <param name="integrationSecrets">Секреты, индексированные публичными slug компаний.</param>
    /// <param name="cancellationToken">Токен отмены операций с базой данных.</param>
    public static async Task SeedAsync(
        IDbContextFactory<AppDbContext> contextFactory,
        bool demoModeEnabled,
        IReadOnlyDictionary<string, string>? integrationSecrets,
        CancellationToken cancellationToken = default)
    {
        if (!demoModeEnabled)
        {
            return;
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        foreach (var seed in DemoBusinesses)
        {
            var user = await context.Users.SingleOrDefaultAsync(
                candidate => candidate.NormalizedPhone == seed.Phone,
                cancellationToken);
            if (user is null)
            {
                user = new UserEntity
                {
                    Id = Guid.NewGuid(),
                    NormalizedPhone = seed.Phone,
                    CreatedAtUtc = DateTimeOffset.UtcNow
                };
                context.Users.Add(user);
            }

            var business = await context.Businesses.SingleOrDefaultAsync(
                candidate => candidate.Slug == seed.Slug,
                cancellationToken);
            var isNewBusiness = business is null;
            if (business is null)
            {
                business = new BusinessEntity
                {
                    Id = Guid.NewGuid(),
                    Name = seed.Name,
                    Slug = seed.Slug,
                    TimeZoneId = "Europe/Moscow",
                    Currency = "RUB",
                    CreatedAtUtc = DateTimeOffset.UtcNow
                };
                context.Businesses.Add(business);
            }

            var hasMembership = isNewBusiness || await context.BusinessMemberships.AnyAsync(
                membership => membership.BusinessId == business.Id && membership.UserId == user.Id,
                cancellationToken);
            if (!hasMembership)
            {
                context.BusinessMemberships.Add(new BusinessMembershipEntity
                {
                    BusinessId = business.Id,
                    UserId = user.Id,
                    Role = "Administrator"
                });
            }

            for (var index = 1; index <= 15; index++)
            {
                var roomName = $"Зал {index:00}";
                var room = await context.Rooms.SingleOrDefaultAsync(
                    candidate => candidate.BusinessId == business.Id && candidate.Name == roomName,
                    cancellationToken);
                if (room is not null)
                {
                    continue;
                }

                room = new RoomEntity
                {
                    Id = Guid.NewGuid(),
                    BusinessId = business.Id,
                    Name = roomName
                };
                context.Rooms.Add(room);
                foreach (var day in Enum.GetValues<DayOfWeek>())
                {
                    var isWeekday = day is DayOfWeek.Monday or DayOfWeek.Tuesday or DayOfWeek.Wednesday or
                        DayOfWeek.Thursday or DayOfWeek.Friday;
                    var isSaturday = day == DayOfWeek.Saturday;
                    context.WorkingHours.Add(new WorkingHoursEntity
                    {
                        BusinessId = business.Id,
                        RoomId = room.Id,
                        Day = day,
                        OpensAt = isWeekday ? new TimeOnly(9, 0) : isSaturday ? new TimeOnly(10, 0) : null,
                        ClosesAt = isWeekday ? new TimeOnly(21, 0) : isSaturday ? new TimeOnly(18, 0) : null
                    });
                }
            }

            List<RoomEntity> businessRooms = await context.Rooms
                .Where(room => room.BusinessId == business.Id)
                .ToListAsync(cancellationToken);
            businessRooms.AddRange(context.Rooms.Local.Where(room =>
                room.BusinessId == business.Id && businessRooms.All(existing => existing.Id != room.Id)));
            foreach (var room in businessRooms)
            {
                if (await context.TariffCategories.AnyAsync(
                        category => category.BusinessId == business.Id && category.RoomId == room.Id,
                        cancellationToken))
                {
                    continue;
                }

                TariffCategoryEntity standardCategory = new()
                {
                    BusinessId = business.Id,
                    RoomId = room.Id,
                    Id = Guid.NewGuid(),
                    Name = "Базовая",
                    MinimumDurationMinutes = 0
                };
                TariffCategoryEntity longBookingCategory = new()
                {
                    BusinessId = business.Id,
                    RoomId = room.Id,
                    Id = Guid.NewGuid(),
                    Name = "Длительная",
                    MinimumDurationMinutes = 180
                };
                context.TariffCategories.AddRange(standardCategory, longBookingCategory);
                foreach (var day in Enum.GetValues<DayOfWeek>())
                {
                    var isWeekend = day is DayOfWeek.Saturday or DayOfWeek.Sunday;
                    context.TariffRules.AddRange(
                        CreateDemoRule(standardCategory, day, isWeekend ? 1200m : 1000m),
                        CreateDemoRule(longBookingCategory, day, isWeekend ? 1000m : 800m));
                }

                room.TariffVersion = 1;
            }
        }

        await context.SaveChangesAsync(cancellationToken);
        if (integrationSecrets is null)
        {
            return;
        }

        foreach (var (slug, secret) in integrationSecrets)
        {
            if (string.IsNullOrWhiteSpace(secret))
            {
                continue;
            }

            var businessId = await context.Businesses.AsNoTracking()
                .Where(business => business.Slug == slug)
                .Select(business => business.Id)
                .SingleOrDefaultAsync(cancellationToken);
            if (businessId == Guid.Empty)
            {
                continue;
            }

            var connection = await context.IntegrationConnections.SingleOrDefaultAsync(
                candidate => candidate.BusinessId == businessId && candidate.Name == "external-demo",
                cancellationToken);
            if (connection is null)
            {
                context.IntegrationConnections.Add(new IntegrationConnectionEntity
                {
                    Id = Guid.NewGuid(),
                    BusinessId = businessId,
                    Name = "external-demo",
                    SecretHash = IntegrationSecretHasher.Compute(secret),
                    CreatedAtUtc = DateTimeOffset.UtcNow
                });
            }
            else
            {
                connection.SecretHash = IntegrationSecretHasher.Compute(secret);
                connection.IsEnabled = true;
            }
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Создаёт дневное правило для демонстрационной категории по заданной ставке.</summary>
    /// <param name="category">Категория тарифов зала.</param>
    /// <param name="day">Локальный день недели.</param>
    /// <param name="hourlyRate">Ставка в рублях за час.</param>
    /// <returns>Правило, покрывающее локальные сутки.</returns>
    private static TariffRuleEntity CreateDemoRule(TariffCategoryEntity category, DayOfWeek day, decimal hourlyRate)
    {
        return new TariffRuleEntity
        {
            BusinessId = category.BusinessId,
            RoomId = category.RoomId,
            CategoryId = category.Id,
            Day = day,
            StartMinute = 0,
            EndMinute = 1440,
            HourlyRate = hourlyRate
        };
    }
}