namespace Infrastructure.EntityTypeConfiguration;

public class BasketConfiguration : IEntityTypeConfiguration<Basket>
{
    public void Configure(EntityTypeBuilder<Basket> builder)
    {
        builder.ToTable("Baskets");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Id).ValueGeneratedOnAdd();
        builder.Property(b => b.OwnerId).IsRequired().HasMaxLength(200);
        builder.Property(b => b.ExpiresAt).IsRequired();

        builder.HasIndex(b => b.OwnerId)
            .IsUnique()
            .HasFilter("[IsDeleted] = 0");

        builder.HasMany(b => b.Items)
            .WithOne(i => i.Basket)
            .HasForeignKey(i => i.BasketId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
