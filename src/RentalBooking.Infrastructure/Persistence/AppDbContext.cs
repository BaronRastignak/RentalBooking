using EntityFrameworkCore.Locking.PostgreSQL;
using Microsoft.EntityFrameworkCore;
using RentalBooking.Core.Bookings;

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

    /// <summary>Возвращает набор бронирований.</summary>
    public DbSet<BookingEntity> Bookings => Set<BookingEntity>();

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

        modelBuilder.Entity<BookingEntity>(entity =>
        {
            entity.ToTable("bookings");
            entity.HasKey(booking => booking.Id);
            entity.HasAlternateKey(booking => new { booking.BusinessId, booking.Id });
            entity.Property(booking => booking.ClientName).HasMaxLength(160).IsRequired();
            entity.Property(booking => booking.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            entity.Property(booking => booking.IdempotencyKey).HasMaxLength(100).IsRequired();
            entity.Property(booking => booking.Version).IsConcurrencyToken();
            entity.HasIndex(booking => new { booking.BusinessId, booking.IdempotencyKey }).IsUnique();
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
        });
    }
}