using Domain.Enums;

namespace Infrastructure.EntityTypeConfiguration;

public class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedOnAdd();
        builder.Property(p => p.OrderId).IsRequired();
        builder.Property(p => p.Amount).HasColumnType("decimal(18,2)").IsRequired();
        //builder.Property(p => p.PaymentMethod).HasMaxLength(50).IsRequired();
        builder.Property(p => p.Status).IsRequired();
        builder.Property(p => p.Provider).HasDefaultValue(PaymentProvider.None).IsRequired();
        builder.Property(p => p.TransactionId).HasMaxLength(100);
        builder.Property(p => p.Authority).HasMaxLength(128);
        builder.Property(p => p.RefId).HasMaxLength(128);
        builder.Property(p => p.CardPanMasked).HasMaxLength(64);
        builder.Property(p => p.GatewayFee).HasColumnType("decimal(18,2)");
        builder.Property(p => p.FinanceAccountId).HasMaxLength(100);
        builder.Property(p => p.BranchId).HasMaxLength(100);
        builder.Property(p => p.RowVersion).IsRowVersion();

        builder.HasIndex(p => p.Authority)
               .IsUnique()
               .HasFilter("[Authority] IS NOT NULL");
        builder.HasIndex(p => p.OrderId);
        builder.HasIndex(p => new { p.Status, p.ExpiresAt });
        builder.HasIndex(p => new { p.OrderId, p.Status, p.ExpiresAt })
               .HasFilter("[IsDeleted] = 0");

        builder.HasOne(p => p.Order)
               .WithMany(o => o.Payments)
               .HasForeignKey(p => p.OrderId)
               .OnDelete(DeleteBehavior.Restrict);
    }
}