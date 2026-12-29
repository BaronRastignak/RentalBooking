using EntityFrameworkCore.Locking.PostgreSQL;
using Microsoft.EntityFrameworkCore;
using RentalBooking.Core.Bookings;
using RentalBooking.Core.Integrations;

namespace RentalBooking.Infrastructure.Persistence;

/// <summary>Контекст EF Core и реляционная модель базового приложения аренды.</summary>
/// <param name="options">Настроенные параметры EF Core для провайдера базы данных.</param>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    /// <summary>Возвращает набор учётных записей пользователей.</summary>
    public DbSet<UserEntity> Users => Set<UserEntity>();
    
    /// <summary>Возвращает набор компаний - владельцев залов.</summary>
    public DbSet<BusinessEntity> Businesses => Set<BusinessEntity>();
    
    /// <summary>Возвращает набор записей о связи пользователей с компаниями.</summary>
    public DbSet<BusinessMembershipEntity> BusinessMemberships => Set<BusinessMembershipEntity>();
    
    /// <summary>Возвращает набор залов.</summary>
    public DbSet<RoomEntity> Rooms => Set<RoomEntity>();
    
    /// <summary>Возвращает набор записей недельного расписания залов.</summary>
    public DbSet<WorkingHoursEntity> WorkingHours => Set<WorkingHoursEntity>();

    /// <summary>Возвращает категории тарифов залов.</summary>
    public DbSet<TariffCategoryEntity> TariffCategories => Set<TariffCategoryEntity>();

    /// <summary>Возвращает интервальные ставки тарифных категорий.</summary>
    public DbSet<TariffRuleEntity> TariffRules => Set<TariffRuleEntity>();

    /// <summary>Возвращает набор бронирований.</summary>
    public DbSet<BookingEntity> Bookings => Set<BookingEntity>();

    /// <summary>Возвращает сохранённые снимки сегментов стоимости бронирований.</summary>
    public DbSet<BookingPriceSegmentEntity> BookingPriceSegments => Set<BookingPriceSegmentEntity>();

    /// <summary>Возвращает транзакционный журнал исходящих событий.</summary>
    public DbSet<OutboxMessageEntity> OutboxMessages => Set<OutboxMessageEntity>();

    /// <summary>Возвращает сохранённые события, принятые демонстрационным получателем.</summary>
    public DbSet<ExternalDemoEventEntity> ExternalDemoEvents => Set<ExternalDemoEventEntity>();

    /// <summary>Возвращает tenant-bound секреты внешних интеграционных подключений.</summary>
    public DbSet<IntegrationConnectionEntity> IntegrationConnections => Set<IntegrationConnectionEntity>();

    /// <summary>Возвращает атомарно обработанные входящие интеграционные события.</summary>
    public DbSet<IntegrationInboxMessageEntity> IntegrationInboxMessages => Set<IntegrationInboxMessageEntity>();

    /// <summary>Включает поддержку блокировок строк PostgreSQL для всех фабрик контекста.</summary>
    /// <param name="optionsBuilder">Параметры контекста базы данных.</param>
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.UseLocking();
    }

    /// <summary>Настраивает имена таблиц, индексы, связи и ограничение интервалов расписания.</summary>
    /// <param name="modelBuilder"><see cref="ModelBuilder"/> модели EF Core.</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserEntity>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(user => user.Id);
            entity.Property(user => user.NormalizedPhone).HasMaxLength(16).IsRequired();
            entity.HasIndex(user => user.NormalizedPhone).IsUnique();
        });

        modelBuilder.Entity<BusinessEntity>(entity =>
        {
            entity.ToTable("businesses");
            entity.HasKey(business => business.Id);
            entity.Property(business => business.Name).HasMaxLength(100).IsRequired();
            entity.Property(business => business.Slug).HasMaxLength(40).IsRequired();
            entity.Property(business => business.TimeZoneId).HasMaxLength(100).IsRequired();
            entity.Property(business => business.Currency).HasMaxLength(3).HasDefaultValue("RUB").IsRequired();
            entity.HasIndex(business => business.Slug).IsUnique();
        });

        modelBuilder.Entity<BusinessMembershipEntity>(entity =>
        {
            entity.ToTable("business_memberships");
            entity.HasKey(membership => new { membership.BusinessId, membership.UserId });
            entity.Property(membership => membership.Role).HasMaxLength(32).IsRequired();
            entity.HasIndex(membership => membership.UserId);
            entity.HasOne(membership => membership.Business)
                .WithMany(business => business.Memberships)
                .HasForeignKey(membership => membership.BusinessId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(membership => membership.User)
                .WithMany(user => user.Memberships)
                .HasForeignKey(membership => membership.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RoomEntity>(entity =>
        {
            entity.ToTable("rooms");
            entity.HasKey(room => room.Id);
            entity.HasAlternateKey(room => new { room.BusinessId, room.Id });
            entity.Property(room => room.Name).HasMaxLength(100).IsRequired();
            entity.Property(room => room.TariffVersion).HasDefaultValue(0L).IsConcurrencyToken();
            entity.HasIndex(room => new { room.BusinessId, room.Name }).IsUnique();
            entity.HasIndex(room => new { room.BusinessId, room.IsActive });
            entity.HasOne(room => room.Business)
                .WithMany(business => business.Rooms)
                .HasForeignKey(room => room.BusinessId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WorkingHoursEntity>(entity =>
        {
            entity.ToTable("working_hours", table => table.HasCheckConstraint(
                "ck_working_hours_interval",
                "(\"OpensAt\" IS NULL AND \"ClosesAt\" IS NULL) OR " +
                "(\"OpensAt\" IS NOT NULL AND \"ClosesAt\" IS NOT NULL AND " +
                "(\"OpensAt\" < \"ClosesAt\" OR (\"ClosesAt\" = TIME '00:00:00' AND \"OpensAt\" > TIME '00:00:00')))"));
            entity.HasKey(hours => new { hours.BusinessId, hours.RoomId, hours.Day });
            entity.Property(hours => hours.Day).HasConversion<int>();
            entity.HasOne(hours => hours.Room)
                .WithMany(room => room.WorkingHours)
                .HasForeignKey(hours => new { hours.BusinessId, hours.RoomId })
                .HasPrincipalKey(room => new { room.BusinessId, room.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TariffCategoryEntity>(entity =>
        {
            entity.ToTable("tariff_categories", table => table.HasCheckConstraint(
                "ck_tariff_categories_minimum_duration",
                "\"MinimumDurationMinutes\" >= 0"));
            entity.HasKey(category => new { category.BusinessId, category.RoomId, category.Id });
            entity.Property(category => category.Name).HasMaxLength(80).IsRequired();
            entity.HasIndex(category => new { category.BusinessId, category.RoomId, category.MinimumDurationMinutes }).IsUnique();
            entity.HasOne<RoomEntity>()
                .WithMany(room => room.TariffCategories)
                .HasForeignKey(category => new { category.BusinessId, category.RoomId })
                .HasPrincipalKey(room => new { room.BusinessId, room.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TariffRuleEntity>(entity =>
        {
            entity.ToTable("tariff_rules", table => table.HasCheckConstraint(
                "ck_tariff_rules_interval_and_rate",
                "\"StartMinute\" >= 0 AND \"StartMinute\" < 1440 AND \"EndMinute\" > \"StartMinute\" AND \"EndMinute\" <= 1440 AND \"HourlyRate\" >= 0"));
            entity.HasKey(rule => new
            {
                rule.BusinessId,
                rule.RoomId,
                rule.CategoryId,
                rule.Day,
                rule.StartMinute
            });
            entity.Property(rule => rule.Day).HasConversion<int>();
            entity.Property(rule => rule.HourlyRate).HasPrecision(12, 2);
            entity.HasOne(rule => rule.Category)
                .WithMany(category => category.Rules)
                .HasForeignKey(rule => new { rule.BusinessId, rule.RoomId, rule.CategoryId })
                .HasPrincipalKey(category => new { category.BusinessId, category.RoomId, category.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BookingEntity>(entity =>
        {
            entity.ToTable("bookings", table => table.HasCheckConstraint(
                "ck_booking_price_snapshot",
                "(\"TotalPrice\" IS NULL AND \"PriceCurrency\" IS NULL AND \"TariffVersion\" IS NULL) OR (\"TotalPrice\" >= 0 AND \"PriceCurrency\" = 'RUB' AND \"TariffVersion\" > 0)"));
            entity.HasKey(booking => booking.Id);
            entity.HasAlternateKey(booking => new { booking.BusinessId, booking.Id });
            entity.Property(booking => booking.ClientName).HasMaxLength(160).IsRequired();
            entity.Property(booking => booking.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(booking => booking.IdempotencyKey).HasMaxLength(100).IsRequired();
            entity.Property(booking => booking.TotalPrice).HasPrecision(18, 2);
            entity.Property(booking => booking.PriceCurrency).HasMaxLength(3);
            entity.Property(booking => booking.Version).IsConcurrencyToken();
            entity.HasIndex(booking => new { booking.BusinessId, booking.IdempotencyKey }).IsUnique();
            entity.HasIndex(booking => booking.ClientUserId);
            entity.HasIndex(booking => new { booking.BusinessId, booking.RoomId, booking.StartUtc, booking.EndUtc });
            entity.HasOne<RoomEntity>()
                .WithMany()
                .HasForeignKey(booking => new { booking.BusinessId, booking.RoomId })
                .HasPrincipalKey(room => new { room.BusinessId, room.Id })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<UserEntity>()
                .WithMany()
                .HasForeignKey(booking => booking.CreatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<UserEntity>()
                .WithMany()
                .HasForeignKey(booking => booking.ClientUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(booking => booking.PriceSegments)
                .WithOne(segment => segment.Booking)
                .HasForeignKey(segment => new { segment.BusinessId, segment.BookingId })
                .HasPrincipalKey(booking => new { booking.BusinessId, booking.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BookingPriceSegmentEntity>(entity =>
        {
            entity.ToTable("booking_price_segments", table => table.HasCheckConstraint(
                "ck_booking_price_segments_interval_and_amount",
                "\"EndUtc\" > \"StartUtc\" AND \"HourlyRate\" >= 0 AND \"Amount\" >= 0"));
            entity.HasKey(segment => new { segment.BusinessId, segment.BookingId, segment.Sequence });
            entity.Property(segment => segment.CategoryName).HasMaxLength(80).IsRequired();
            entity.Property(segment => segment.HourlyRate).HasPrecision(12, 2);
            entity.Property(segment => segment.Amount).HasPrecision(24, 12);
        });

        modelBuilder.Entity<OutboxMessageEntity>(entity =>
        {
            entity.ToTable("outbox_messages", table => table.HasCheckConstraint(
                "ck_outbox_messages_attempt_count", "\"AttemptCount\" >= 0"));
            entity.HasKey(message => message.EventId);
            entity.Property(message => message.EventType).HasMaxLength(80).IsRequired();
            entity.Property(message => message.EventJson).HasColumnType("jsonb").IsRequired();
            entity.Property(message => message.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(message => message.LastError).HasMaxLength(500);
            entity.HasIndex(message => new { message.BusinessId, message.OccurredAtUtc });
            entity.HasIndex(message => new { message.BusinessId, message.BookingId, message.BookingVersion }).IsUnique();
            entity.HasIndex(message => new { message.Status, message.AvailableAtUtc, message.OccurredAtUtc });
        });

        modelBuilder.Entity<ExternalDemoEventEntity>(entity =>
        {
            entity.ToTable("external_demo_events");
            entity.HasKey(item => item.EventId);
            entity.Property(item => item.EventJson).HasColumnType("jsonb").IsRequired();
            entity.Property(item => item.ContentHash).HasMaxLength(32).IsRequired();
            entity.HasIndex(item => item.ReceivedAtUtc);
        });

        modelBuilder.Entity<IntegrationConnectionEntity>(entity =>
        {
            entity.ToTable("integration_connections");
            entity.HasKey(connection => connection.Id);
            entity.Property(connection => connection.Name).HasMaxLength(80).IsRequired();
            entity.Property(connection => connection.SecretHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(connection => connection.SecretHash).IsUnique();
            entity.HasIndex(connection => new { connection.BusinessId, connection.Name }).IsUnique();
            entity.HasOne<BusinessEntity>()
                .WithMany()
                .HasForeignKey(connection => connection.BusinessId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<IntegrationInboxMessageEntity>(entity =>
        {
            entity.ToTable("integration_inbox_messages");
            entity.HasKey(message => new { message.IntegrationConnectionId, message.EventId });
            entity.Property(message => message.EventJson).HasColumnType("jsonb").IsRequired();
            entity.Property(message => message.ContentHash).HasMaxLength(64).IsRequired();
            entity.Property(message => message.ResultJson).HasColumnType("jsonb");
            entity.HasIndex(message => message.ReceivedAtUtc);
            entity.HasOne<IntegrationConnectionEntity>()
                .WithMany()
                .HasForeignKey(message => message.IntegrationConnectionId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}