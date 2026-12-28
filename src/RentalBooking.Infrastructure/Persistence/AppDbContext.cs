using Microsoft.EntityFrameworkCore;

namespace RentalBooking.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<UserEntity> Users => Set<UserEntity>();
    public DbSet<BusinessEntity> Businesses => Set<BusinessEntity>();
    public DbSet<BusinessMembershipEntity> BusinessMemberships => Set<BusinessMembershipEntity>();
    public DbSet<RoomEntity> Rooms => Set<RoomEntity>();
    public DbSet<WorkingHoursEntity> WorkingHours => Set<WorkingHoursEntity>();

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
                "(\"OpensAt\" IS NOT NULL AND \"ClosesAt\" IS NOT NULL AND \"OpensAt\" < \"ClosesAt\")"));
            entity.HasKey(hours => new { hours.BusinessId, hours.RoomId, hours.Day });
            entity.Property(hours => hours.Day).HasConversion<int>();
            entity.HasOne(hours => hours.Room)
                .WithMany(room => room.WorkingHours)
                .HasForeignKey(hours => new { hours.BusinessId, hours.RoomId })
                .HasPrincipalKey(room => new { room.BusinessId, room.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}