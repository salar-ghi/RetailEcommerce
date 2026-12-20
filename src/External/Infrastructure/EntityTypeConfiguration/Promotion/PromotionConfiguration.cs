using Domain.Enums;

namespace Infrastructure.EntityTypeConfiguration;

public class PromotionConfiguration : IEntityTypeConfiguration<Promotion>
{
    public void Configure(EntityTypeBuilder<Promotion> builder)
    {
        // Primary Key
        builder.HasKey(p => p.Id);

        // Properties
        builder.Property(p => p.Code)
            .IsRequired()
            .HasMaxLength(50)
            .HasColumnName("PromotionCode"); // Custom column name for clarity

        builder.HasIndex(p => p.Code)
            .HasDatabaseName("IX_Promotions_PromotionCode");

        builder.Property(p => p.Name)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(p => p.Description)
            .HasMaxLength(500);

        builder.Property(p => p.StartDate)
            .IsRequired()
            .HasColumnType("datetime");

        builder.Property(p => p.EndDate)
            .IsRequired()
            .HasColumnType("datetime");

        builder.Property(p => p.Scope)
            .IsRequired()
            .HasConversion<string>(); // Store enum as string in DB

        builder.Property(p => p.Channel)
            .IsRequired()
            .HasMaxLength(32)
            .HasConversion<string>()
            .HasDefaultValue(PromotionChannel.All);

        builder.Property(p => p.MaxDiscountAmount)
            .HasColumnType("decimal(18,2)");

        builder.Property(p => p.PerUserMaxUsage);

        builder.Property(p => p.IsStackable)
            .IsRequired()
            .HasDefaultValue(false);

        builder.Property(p => p.Priority)
            .IsRequired()
            .HasDefaultValue(0);

        builder.Property(p => p.IsEnabled)
            .IsRequired()
            .HasDefaultValue(true);

        // Ignore computed property
        builder.Ignore(p => p.IsActive);

        //// BaseModel properties
        //builder.Property(p => p.CreatedDate)
        //    .IsRequired()
        //    .HasColumnType("datetime");

        //builder.Property(p => p.UpdatedDate)
        //    .HasColumnType("datetime");

        // Relationships
        builder.HasMany(p => p.Conditions)
            .WithOne(pc => pc.Promotion)
            .HasForeignKey(pc => pc.PromotionId)
            .OnDelete(DeleteBehavior.Cascade); // Delete conditions when promotion is deleted

        builder.HasMany(p => p.Discounts)
            .WithOne(d => d.Promotion)
            .HasForeignKey(d => d.PromotionId)
            .OnDelete(DeleteBehavior.Cascade); // Delete discounts when promotion is deleted

        builder.HasMany(p => p.Products)
            .WithOne(pp => pp.Promotion)
            .HasForeignKey(pp => pp.PromotionId)
            .OnDelete(DeleteBehavior.Cascade); // Delete product mappings when promotion is deleted

        builder.HasMany(p => p.Categories)
            .WithOne(cp => cp.Promotion)
            .HasForeignKey(cp => cp.PromotionId)
            .OnDelete(DeleteBehavior.Cascade); // Delete category mappings when promotion is deleted

        // Table name
        builder.ToTable("Promotions");
    }
}

public class PromotionConditionConfiguration : IEntityTypeConfiguration<PromotionCondition>
{
    public void Configure(EntityTypeBuilder<PromotionCondition> builder)
    {
        builder.HasKey(pc => pc.Id);

        builder.Property(pc => pc.Type)
            .IsRequired()
            .HasConversion<string>();

        builder.Property(pc => pc.Value)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(pc => pc.PromotionId)
            .IsRequired();

        builder.HasOne(pc => pc.Promotion)
            .WithMany(p => p.Conditions)
            .HasForeignKey(pc => pc.PromotionId)
            .OnDelete(DeleteBehavior.Cascade);

        // Table name
        builder.ToTable("PromotionConditions");
    }
}


public class DiscountConfiguration : IEntityTypeConfiguration<Discount>
{
    public void Configure(EntityTypeBuilder<Discount> builder)
    {
        // Primary Key
        builder.HasKey(d => d.Id);

        // Properties
        builder.Property(d => d.Type)
            .IsRequired()
            .HasConversion<string>();

        builder.Property(d => d.Value)
            .IsRequired()
            .HasColumnType("decimal(18,2)");

        builder.Property(d => d.MaxUsage);

        builder.Property(d => d.UsedCount)
            .IsRequired()
            .HasDefaultValue(0);

        builder.Property(d => d.PromotionId)
            .IsRequired();

        // Relationships
        builder.HasOne(d => d.Promotion)
            .WithMany(p => p.Discounts)
            .HasForeignKey(d => d.PromotionId)
            .OnDelete(DeleteBehavior.Cascade);

        // Table name
        builder.ToTable("Discounts");
    }
}

public class ProductPromotionConfiguration : IEntityTypeConfiguration<ProductPromotion>
{
    public void Configure(EntityTypeBuilder<ProductPromotion> builder)
    {
        // Composite Primary Key
        builder.HasKey(pp => new { pp.ProductId, pp.PromotionId });

        // Properties
        builder.Property(pp => pp.ProductId)
            .IsRequired();

        builder.Property(pp => pp.PromotionId)
            .IsRequired();

        // Relationships
        builder.HasOne(pp => pp.Product)
            .WithMany() 
            .HasForeignKey(pp => pp.ProductId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(pp => pp.Promotion)
            .WithMany(p => p.Products)
            .HasForeignKey(pp => pp.PromotionId)
            .OnDelete(DeleteBehavior.Cascade); 

        // Table name
        builder.ToTable("ProductPromotions");
    }
}

public class OrderPromotionConfiguration : IEntityTypeConfiguration<OrderPromotion>
{
    public void Configure(EntityTypeBuilder<OrderPromotion> builder)
    {
        // Composite Primary Key
        builder.HasKey(pp => new { pp.OrderId, pp.PromotionId });

        // Properties
        builder.Property(pp => pp.OrderId)
            .IsRequired();

        builder.Property(pp => pp.PromotionId)
            .IsRequired();

        // Relationships
        builder.HasOne(pp => pp.Order)
            .WithMany()
            .HasForeignKey(pp => pp.OrderId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(pp => pp.Promotion)
            .WithMany(p => p.Orders)
            .HasForeignKey(pp => pp.PromotionId)
            .OnDelete(DeleteBehavior.Cascade);

        // Table name
        builder.ToTable("OrderPromotions");
    }
}


public class CategoryPromotionConfiguration : IEntityTypeConfiguration<CategoryPromotion>
{
    public void Configure(EntityTypeBuilder<CategoryPromotion> builder)
    {
        // Composite Primary Key
        builder.HasKey(pp => new { pp.CategoryId, pp.PromotionId });

        // Properties
        builder.Property(pp => pp.CategoryId)
            .IsRequired();

        builder.Property(pp => pp.PromotionId)
            .IsRequired();

        // Relationships
        builder.HasOne(pp => pp.Category)
            .WithMany()
            .HasForeignKey(pp => pp.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(pp => pp.Promotion)
            .WithMany(p => p.Categories)
            .HasForeignKey(pp => pp.PromotionId)
            .OnDelete(DeleteBehavior.Cascade);

        // Table name
        builder.ToTable("CategoryPromotions");
    }
}

public class BrandPromotionConfiguration : IEntityTypeConfiguration<BrandPromotion>
{
    public void Configure(EntityTypeBuilder<BrandPromotion> builder)
    {
        builder.HasKey(bp => new { bp.BrandId, bp.PromotionId });
        builder.HasOne(bp => bp.Brand).WithMany().HasForeignKey(bp => bp.BrandId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(bp => bp.Promotion).WithMany(p => p.Brands).HasForeignKey(bp => bp.PromotionId).OnDelete(DeleteBehavior.Cascade);
        builder.ToTable("BrandPromotions");
    }
}

public class UserPromotionConfiguration : IEntityTypeConfiguration<UserPromotion>
{
    public void Configure(EntityTypeBuilder<UserPromotion> builder)
    {
        builder.HasKey(up => new { up.UserId, up.PromotionId });
        builder.Property(up => up.UserId).HasMaxLength(450).IsRequired();
        builder.HasOne(up => up.User).WithMany().HasForeignKey(up => up.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(up => up.Promotion).WithMany(p => p.Users).HasForeignKey(up => up.PromotionId).OnDelete(DeleteBehavior.Cascade);
        builder.ToTable("UserPromotions");
    }
}

public class RolePromotionConfiguration : IEntityTypeConfiguration<RolePromotion>
{
    public void Configure(EntityTypeBuilder<RolePromotion> builder)
    {
        builder.HasKey(rp => new { rp.RoleId, rp.PromotionId });
        builder.HasOne(rp => rp.Role).WithMany().HasForeignKey(rp => rp.RoleId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(rp => rp.Promotion).WithMany(p => p.Roles).HasForeignKey(rp => rp.PromotionId).OnDelete(DeleteBehavior.Cascade);
        builder.ToTable("RolePromotions");
    }
}

public class BranchPromotionConfiguration : IEntityTypeConfiguration<BranchPromotion>
{
    public void Configure(EntityTypeBuilder<BranchPromotion> builder)
    {
        builder.HasKey(bp => new { bp.BranchId, bp.PromotionId });
        builder.Property(bp => bp.BranchId).HasMaxLength(450).IsRequired();
        builder.HasOne(bp => bp.Branch).WithMany().HasForeignKey(bp => bp.BranchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(bp => bp.Promotion).WithMany(p => p.Branches).HasForeignKey(bp => bp.PromotionId).OnDelete(DeleteBehavior.Cascade);
        builder.ToTable("BranchPromotions");
    }
}

public class PromotionRedemptionConfiguration : IEntityTypeConfiguration<PromotionRedemption>
{
    public void Configure(EntityTypeBuilder<PromotionRedemption> builder)
    {
        builder.HasKey(r => r.Id);
        builder.Property(r => r.OrderId).HasMaxLength(450).IsRequired();
        builder.Property(r => r.UserId).HasMaxLength(450).IsRequired();
        builder.Property(r => r.DiscountAmount).HasColumnType("decimal(18,2)").IsRequired();
        builder.Property(r => r.RedeemedAt).IsRequired();
        builder.HasIndex(r => new { r.OrderId, r.PromotionId }).IsUnique();
        builder.HasIndex(r => new { r.PromotionId, r.UserId });
        builder.HasIndex(r => new { r.DiscountId, r.UserId });
        builder.HasOne(r => r.Promotion).WithMany(p => p.Redemptions).HasForeignKey(r => r.PromotionId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(r => r.Discount).WithMany().HasForeignKey(r => r.DiscountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(r => r.Order).WithMany().HasForeignKey(r => r.OrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(r => r.User).WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.ToTable("PromotionRedemptions");
    }
}