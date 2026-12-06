namespace Infrastructure.EntityTypeConfiguration;

public class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.HasKey(u => u.Id);
        builder.Property(u => u.Id).ValueGeneratedOnAdd();
        builder.Property(u => u.Username).IsRequired().HasMaxLength(50);
        builder.Property(u => u.PhoneNumber).IsRequired().HasMaxLength(50);
        builder.Property(u => u.Email).IsRequired(false).HasMaxLength(100);
        builder.Property(u => u.PasswordHash).IsRequired();

        builder.Property(u => u.FirstName).IsRequired(false).HasMaxLength(50);
        builder.Property(u => u.LastName).IsRequired(false).HasMaxLength(50);
        builder.Property(u => u.RefreshToken).IsRequired(false).HasMaxLength(500);
        builder.Property(u => u.RefreshTokenExpiryTime).IsRequired(false);
        builder.Property(u => u.ProfilePictureUrl).IsRequired(false).HasMaxLength(5000);

        builder.Property(u => u.IsAdmin).HasDefaultValue(false);

        builder.HasOne(u => u.Supplier)
               .WithOne(b => b.User)
               .HasForeignKey<Supplier>(s => s.UserId); // Assuming Supplier has a one-to-one with User

        builder.HasOne(u => u.Profile)
               .WithOne(p => p.User)
               .HasForeignKey<UserProfile>(p => p.UserId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.UserRoles)
               .WithOne(r => r.User)
               .HasForeignKey(r => r.UserId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.UserPermissions)
               .WithOne(p => p.User)
               .HasForeignKey(p => p.UserId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.Addresses)
               .WithOne(a => a.User)
               .HasForeignKey(a => a.UserId)
               .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.Reviewer)
               .WithOne(a => a.User)
               .HasForeignKey(a => a.UserId);

        builder.HasMany(u => u.Orders)
            .WithOne(a => a.Customer)
            .HasForeignKey(a => a.CustomerId);

        builder.HasIndex(u => u.Username).IsUnique();
        builder.HasIndex(u => u.Email).IsUnique();
    }
}

public class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> builder)
    {
        builder.HasKey(ur => ur.Id);
        builder.Property(ur => ur.Id).ValueGeneratedOnAdd();
        builder.Property(ur => ur.Name).IsRequired().HasMaxLength(50);
        builder.HasMany(u => u.UserRoles)
               .WithOne(r => r.Role)
               .HasForeignKey(r => r.RoleId)
               .OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(r => r.RolePermissions)
               .WithOne(rp => rp.Role)
               .HasForeignKey(rp => rp.RoleId)
               .OnDelete(DeleteBehavior.Cascade);
    }
}

public class RolePermissionConfiguration : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> builder)
    {
        builder.ToTable("RolePermissions");

        builder.HasKey(rp => new { rp.RoleId, rp.PermissionKey });

        builder.Property(rp => rp.PermissionKey)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(rp => rp.GrantedAtUtc)
            .IsRequired();

        builder.Property(rp => rp.GrantedBy)
            .IsRequired(false)
            .HasMaxLength(150);

        builder.HasOne(rp => rp.Role)
            .WithMany(r => r.RolePermissions)
            .HasForeignKey(rp => rp.RoleId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(rp => rp.PermissionKey)
            .HasDatabaseName("IX_RolePermissions_PermissionKey");
    }
}

public class UserPermissionConfiguration : IEntityTypeConfiguration<UserPermission>
{
    public void Configure(EntityTypeBuilder<UserPermission> builder)
    {
        builder.ToTable("UserPermissions");

        builder.HasKey(up => new { up.UserId, up.PermissionKey });

        builder.Property(up => up.PermissionKey)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(up => up.GrantedAtUtc)
            .IsRequired();

        builder.Property(up => up.GrantedBy)
            .IsRequired(false)
            .HasMaxLength(150);

        builder.HasOne(up => up.User)
            .WithMany(u => u.UserPermissions)
            .HasForeignKey(up => up.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(up => up.PermissionKey)
            .HasDatabaseName("IX_UserPermissions_PermissionKey");
    }
}

public class UserProfileConfiguration : IEntityTypeConfiguration<UserProfile>
{
    public void Configure(EntityTypeBuilder<UserProfile> builder)
    {
        builder.ToTable("UserProfiles");

        builder.HasKey(p => p.UserId);
        builder.Property(p => p.UserId).HasMaxLength(450).IsRequired();

        builder.Property(p => p.DisplayName).IsRequired(false).HasMaxLength(120);
        builder.Property(p => p.JobTitle).IsRequired(false).HasMaxLength(120);
        builder.Property(p => p.Department).IsRequired(false).HasMaxLength(120);
        builder.Property(p => p.BranchName).IsRequired(false).HasMaxLength(120);
        builder.Property(p => p.EmployeeCode).IsRequired(false).HasMaxLength(40);
        builder.Property(p => p.NationalCode).IsRequired(false).HasMaxLength(10);
        builder.Property(p => p.BirthDate).IsRequired(false).HasMaxLength(30);
        builder.Property(p => p.City).IsRequired(false).HasMaxLength(80);
        builder.Property(p => p.Address).IsRequired(false).HasMaxLength(400);
        builder.Property(p => p.EmergencyContact).IsRequired(false).HasMaxLength(30);
        builder.Property(p => p.Website).IsRequired(false).HasMaxLength(250);
        builder.Property(p => p.AvatarUrl).IsRequired(false).HasColumnType("nvarchar(max)");
        builder.Property(p => p.Description).IsRequired(false).HasMaxLength(1000);
        builder.Property(p => p.PreferencesJson).IsRequired(false).HasColumnType("nvarchar(max)");
        builder.Property(p => p.UpdatedAtUtc).IsRequired();
    }
}

public class UserRoleConfiguration : IEntityTypeConfiguration<UserRole>
{
    public void Configure(EntityTypeBuilder<UserRole> builder)
    {
        builder.HasKey(ur => new { ur.UserId, ur.RoleId });
        builder.Ignore(ur => ur.Id);
        builder.HasOne(ur => ur.User)
        .WithMany(u => u.UserRoles)
        .HasForeignKey(ur => ur.UserId);
        builder.HasOne(ur => ur.Role)
        .WithMany(r => r.UserRoles)
        .HasForeignKey(ur => ur.RoleId);
    }
}

public class UserAddressConfiguration : IEntityTypeConfiguration<UserAddress>
{
    public void Configure(EntityTypeBuilder<UserAddress> builder)
    {
        builder.HasKey(ua => ua.Id);
        builder.Property(ua => ua.Id).ValueGeneratedOnAdd();
        builder.Property(ua => ua.FullName).HasMaxLength(150).IsRequired(false);
        builder.Property(ua => ua.Street).HasMaxLength(500);
        builder.Property(ua => ua.City).HasMaxLength(100);
        builder.Property(ua => ua.State).HasMaxLength(100);
        builder.Property(ua => ua.ZipCode).HasMaxLength(20);
        builder.Property(ua => ua.Country).HasMaxLength(100);
        builder.Property(ua => ua.Latitude).IsRequired(false);
        builder.Property(ua => ua.Longitude).IsRequired(false);
        builder.Ignore(ua => ua.Coordinates);
    }
}