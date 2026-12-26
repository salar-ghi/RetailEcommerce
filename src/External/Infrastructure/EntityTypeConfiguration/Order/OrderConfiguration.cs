using Domain.Enums;

namespace Infrastructure.EntityTypeConfiguration;

public class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedOnAdd();
        builder.Property(o => o.RowVersion).IsRowVersion();

        builder.Property(o => o.CustomerId).IsRequired();
        builder.Property(o => o.Status).IsRequired();
        builder.Property(o => o.DiscountAmount).HasPrecision(18, 2).HasDefaultValue(0m);
        builder.Property(o => o.AppliedPromotionCode).HasMaxLength(100);
        builder.Property(o => o.AppliedPromotionId);
        builder.Property(o => o.TaxRate).HasPrecision(18, 4).HasDefaultValue(0m);
        builder.Property(o => o.TaxAmount).HasPrecision(18, 2).HasDefaultValue(0m);
        builder.Property(o => o.ShippingAmount).HasPrecision(18, 2).HasDefaultValue(0m);
        builder.Property(o => o.Notes).HasMaxLength(1000);
        builder.Property(o => o.Source).IsRequired();
        builder.Property(o => o.Channel).HasDefaultValue(OrderChannel.Online).IsRequired();
        builder.Property(o => o.BranchId).HasMaxLength(450).IsRequired(false);
        builder.Property(o => o.RegisterId).HasMaxLength(450).IsRequired(false);
        builder.Property(o => o.CashierShiftId).HasMaxLength(450).IsRequired(false);
        builder.Property(o => o.BasketId).HasMaxLength(50);
        builder.HasIndex(o => o.BasketId);
        builder.HasIndex(o => o.BranchId);
        builder.HasIndex(o => o.RegisterId);
        builder.HasIndex(o => o.CashierShiftId);
        builder.HasIndex(o => new { o.BranchId, o.Channel });
        //builder.Property(o => o.ShippingAddress).IsRequired().HasMaxLength(500);
        //builder.Property(o => o.PaymentMethod).IsRequired();
        builder.Property(o => o.RowVersion).IsConcurrencyToken();

        builder.Ignore(o => o.TotalAmount);
        builder.Ignore(o => o.NetSubtotal);
        builder.Ignore(o => o.TotalItems);
        builder.Ignore(o => o.SubtotalAmount);
        builder.Ignore(o => o.FinalAmount);
        builder.Ignore(o => o.ShippingCoordinates);

        builder.Property(o => o.ShippingLatitude).IsRequired(false);
        builder.Property(o => o.ShippingLongitude).IsRequired(false);

        builder.OwnsOne(o => o.ShippingAddress, sa =>
        {
            sa.Property(a => a.Latitude).IsRequired(false);
            sa.Property(a => a.Longitude).IsRequired(false);
            sa.Ignore(a => a.Coordinates);
        });

        // Relationships
        builder.HasOne(o => o.Customer)
               .WithMany()
               .HasForeignKey(o => o.CustomerId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(o => o.Branch)
               .WithMany()
               .HasForeignKey(o => o.BranchId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(o => o.Register)
               .WithMany()
               .HasForeignKey(o => o.RegisterId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(o => o.CashierShift)
               .WithMany()
               .HasForeignKey(o => o.CashierShiftId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(o => o.Items)
               .WithOne(oi => oi.Order)
               .HasForeignKey(oi => oi.OrderId);

        builder.HasMany(o => o.Payments)
            .WithOne(p => p.Order)
            .HasForeignKey(p => p.OrderId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(o => o.CustomerId);
        builder.HasIndex(o => new { o.CustomerId, o.CreatedTime })
               .IsDescending(false, true);
        builder.HasIndex(o => new { o.IsDeleted, o.CreatedTime })
               .IsDescending(false, true);
        builder.HasIndex(o => new { o.IsDeleted, o.Status, o.CreatedTime })
               .IsDescending(false, false, true);
        builder.HasIndex(o => new { o.Status, o.Channel, o.CreatedTime })
               .IsDescending(false, false, true);
        builder.HasIndex(o => new { o.Status, o.IsDeleted });
    }
}

public class OrderItemConfiguration : IEntityTypeConfiguration<OrderItem>
{
    public void Configure(EntityTypeBuilder<OrderItem> builder)
    {
        // Primary key (inherited from BaseModel<int>)
        builder.HasKey(oi => oi.Id);

        // Properties
        builder.Property(oi => oi.ProductId).IsRequired();
        builder.Property(oi => oi.Quantity).HasPrecision(18, 3).IsRequired();
        builder.Property(oi => oi.UnitPrice).HasPrecision(18, 2).IsRequired();
        builder.Property(oi => oi.OrderId).IsRequired();
        builder.Property(oi => oi.SaleUnit).HasMaxLength(20);
        builder.Property(oi => oi.WeightUnit).HasMaxLength(20).IsRequired(false);
        builder.Property(oi => oi.SpaceName).HasMaxLength(150).IsRequired(false);
        builder.Property(oi => oi.ZoneName).HasMaxLength(150).IsRequired(false);
        builder.Property(oi => oi.ShelfCode).HasMaxLength(80).IsRequired(false);
        builder.Property(oi => oi.SerialNumber).HasMaxLength(150).IsRequired(false);
        builder.Property(oi => oi.BatchCode).HasMaxLength(100).IsRequired(false);

        builder.Property(oi => oi.DiscountAmount)
            .HasColumnType("decimal(18,2)")
            .HasDefaultValue(0m);

        builder.Property(oi => oi.DiscountedPrice)
            .HasColumnType("decimal(18,2)");

        // Relationships
        builder.HasOne(oi => oi.Product)
               .WithMany(p => p.OrderItems)
               .HasForeignKey(oi => oi.ProductId)
               .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(oi => oi.Order)
               .WithMany(o => o.Items)
               .HasForeignKey(oi => oi.OrderId);


        // Indexes
        builder.HasIndex(oi => oi.OrderId);
        builder.HasIndex(oi => oi.ProductId);
    }
}