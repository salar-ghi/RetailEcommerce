namespace Infrastructure.Data;

public class AppDbContext : DbContext
{
    public DbSet<Brand> Brands { get; set; }
    public DbSet<Category> Categories { get; set; }
    public DbSet<BrandCategory> BrandCategories { get; set; }
    public DbSet<Domain.Entities.CategoryAttribute> CategoryAttributes { get; set; }
    public DbSet<AttributeDefinition> AttributeDefinitions { get; set; }
    public DbSet<AttributeOption> AttributeOptions { get; set; }
    public DbSet<CategoryAttributeDefinition> CategoryAttributeDefinitions { get; set; }
    public DbSet<ProductAttributeValue> ProductAttributeValues { get; set; }
    public DbSet<Banner> Banners { get; set; }
    public DbSet<BannerPlacement> BannerPlacement { get; set; }

    public DbSet<Supplier> Suppliers { get; set; }
    public DbSet<User> Users { get; set; }
    public DbSet<Role> Roles { get; set; }
    public DbSet<UserRole> UserRoles { get; set; }
    public DbSet<RolePermission> RolePermissions { get; set; }
    public DbSet<UserPermission> UserPermissions { get; set; }
    public DbSet<UserProfile> UserProfiles { get; set; }
    public DbSet<UserAddress> UserAddresses { get; set; }
    public DbSet<UserActivity> UserActivities { get; set; }
    public DbSet<UserAnonymousLink> UserAnonymousLinks { get; set; }
    public DbSet<VisitorProfile> VisitorProfiles { get; set; }
    public DbSet<DailyFunnelMetric> DailyFunnelMetrics { get; set; }
    public DbSet<DailyProductMetric> DailyProductMetrics { get; set; }
    public DbSet<DailySearchMetric> DailySearchMetrics { get; set; }
    public DbSet<DailyBannerMetric> DailyBannerMetrics { get; set; }
    public DbSet<DailyWebVital> DailyWebVitals { get; set; }
    public DbSet<DailyCampaignMetric> DailyCampaignMetrics { get; set; }
    public DbSet<DailyUserMetric> DailyUserMetrics { get; set; }
    public DbSet<DailyCheckoutStepMetric> DailyCheckoutStepMetrics { get; set; }
    public DbSet<DailyCheckoutFrictionMetric> DailyCheckoutFrictionMetrics { get; set; }
    public DbSet<DailyFilterGapMetric> DailyFilterGapMetrics { get; set; }
    public DbSet<DailyPricingStrategyMetric> DailyPricingStrategyMetrics { get; set; }
    public DbSet<DailyPromoMetric> DailyPromoMetrics { get; set; }
    public DbSet<BehaviorGoal> BehaviorGoals { get; set; }

    public DbSet<Product> Products { get; set; }
    public DbSet<ProductAttribute> ProductAttributes { get; set; }
    public DbSet<ProductDimensions> ProductDimensions { get; set; }
    public DbSet<ProductInventoryBatch> InventoryBatch { get; set; }
    public DbSet<ProductVariantDefinition> ProductVariantDefinition { get; set; }
    public DbSet<ProductVariantOption> ProductVariantOption { get; set; }

    public DbSet<ProductImage> ProductImages { get; set; }
    public DbSet<ProductContentBlock> ProductContentBlocks { get; set; }
    public DbSet<ProductReview> ProductReviews { get; set; }
    public DbSet<ProductStock> ProductStocks { get; set; }
    public DbSet<StorageSpace> StorageSpaces { get; set; }
    public DbSet<StorageZone> StorageZones { get; set; }
    public DbSet<Shelf> Shelves { get; set; }
    public DbSet<ProductSupplier> ProductSuppliers { get; set; }
    public DbSet<Tag> Tags { get; set; }
    public DbSet<ProductTag> ProductTags { get; set; }
    public DbSet<ProductUnitPrice> ProductUnitPrices { get; set; }
    public DbSet<ProductVariant> ProductVariants { get; set; }
    public DbSet<Order> Orders { get; set; }
    public DbSet<OrderItem> OrderItems { get; set; }
    public DbSet<Basket> Baskets { get; set; }
    public DbSet<BasketItem> BasketItems { get; set; }
    public DbSet<ShippingAddress> ShippingAddressess { get; set; }

    
    public DbSet<Promotion> Promotions { get; set; }
    public DbSet<PromotionCondition> PromotionCondition { get; set; }
    public DbSet<Discount> Discount { get; set; }
    public DbSet<CategoryPromotion> CategoryPromotion { get; set; }
    public DbSet<BrandPromotion> BrandPromotion { get; set; }
    public DbSet<UserPromotion> UserPromotion { get; set; }
    public DbSet<RolePromotion> RolePromotion { get; set; }
    public DbSet<BranchPromotion> BranchPromotion { get; set; }
    public DbSet<PromotionRedemption> PromotionRedemptions { get; set; }
    public DbSet<OrderPromotion> OrderPromotion { get; set; }
    public DbSet<ProductPromotion> ProductPromotion { get; set; }
    public DbSet<Payment> Payments { get; set; }
    public DbSet<FinanceTenant> FinanceTenants { get; set; }
    public DbSet<FinanceBranch> FinanceBranches { get; set; }
    public DbSet<CostCenter> CostCenters { get; set; }
    public DbSet<ChartOfAccount> ChartOfAccounts { get; set; }
    public DbSet<FinanceAccount> FinanceAccounts { get; set; }
    public DbSet<AccountingPeriod> AccountingPeriods { get; set; }
    public DbSet<JournalEntry> JournalEntries { get; set; }
    public DbSet<JournalEntryLine> JournalEntryLines { get; set; }
    public DbSet<FinancialTransaction> FinancialTransactions { get; set; }
    public DbSet<RecurringFinancialObligation> RecurringFinancialObligations { get; set; }
    public DbSet<PayrollRun> PayrollRuns { get; set; }
    public DbSet<PayrollLine> PayrollLines { get; set; }
    public DbSet<FinancialApprovalLog> FinancialApprovalLogs { get; set; }
    public DbSet<FinancialAuditLog> FinancialAuditLogs { get; set; }
    public DbSet<FinanceNumberSequence> FinanceNumberSequences { get; set; }
    public DbSet<CashRegister> CashRegisters { get; set; }
    public DbSet<CashierShift> CashierShifts { get; set; }
    public DbSet<CashShiftMovement> CashShiftMovements { get; set; }
    public DbSet<CustomerReceivable> CustomerReceivables { get; set; }
    public DbSet<SupplierPayable> SupplierPayables { get; set; }


    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        modelBuilder.ApplyConfiguration(new CategoryConfiguration());
        modelBuilder.ApplyConfiguration(new CategoryAttributeConfiguration());
        ConfigureEavAttributes(modelBuilder);
        modelBuilder.ApplyConfiguration(new BannerConfiguration());
        modelBuilder.ApplyConfiguration(new BannerPlacementConfiguration());
        modelBuilder.ApplyConfiguration(new BrandConfiguration());
        modelBuilder.ApplyConfiguration(new SupplierConfiguration());
        modelBuilder.ApplyConfiguration(new UserConfiguration());
        modelBuilder.ApplyConfiguration(new RoleConfiguration());
        modelBuilder.ApplyConfiguration(new RolePermissionConfiguration());
        modelBuilder.ApplyConfiguration(new UserPermissionConfiguration());
        modelBuilder.ApplyConfiguration(new UserProfileConfiguration());
        modelBuilder.ApplyConfiguration(new UserAddressConfiguration());
        modelBuilder.ApplyConfiguration(new UserActivityConfiguration());
        modelBuilder.ApplyConfiguration(new UserAnonymousLinkConfiguration());
        modelBuilder.ApplyConfiguration(new VisitorProfileConfiguration());
        modelBuilder.ApplyConfiguration(new DailyFunnelMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyProductMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailySearchMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyBannerMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyWebVitalConfiguration());
        modelBuilder.ApplyConfiguration(new DailyCampaignMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyUserMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyCheckoutStepMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyCheckoutFrictionMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyFilterGapMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyPricingStrategyMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyPromoMetricConfiguration());
        modelBuilder.ApplyConfiguration(new BehaviorGoalConfiguration());
        modelBuilder.ApplyConfiguration(new OrderConfiguration());
        modelBuilder.ApplyConfiguration(new OrderItemConfiguration());
        modelBuilder.ApplyConfiguration(new ProductAttributeConfiguration());
        modelBuilder.ApplyConfiguration(new ProductDimensionsConfiguration());
        modelBuilder.ApplyConfiguration(new ProductImageConfiguration());
        modelBuilder.ApplyConfiguration(new ProductReviewConfiguration());
        modelBuilder.ApplyConfiguration(new ProductStockConfiguration());
        modelBuilder.ApplyConfiguration(new StorageSpaceConfiguration());
        modelBuilder.ApplyConfiguration(new StorageZoneConfiguration());
        modelBuilder.ApplyConfiguration(new ShelfConfiguration());
        modelBuilder.ApplyConfiguration(new ProductSupplierConfiguration());
        modelBuilder.ApplyConfiguration(new TagConfiguration());
        modelBuilder.ApplyConfiguration(new ProductTagConfiguration());
        modelBuilder.ApplyConfiguration(new ProductUnitPriceConfiguration());
        modelBuilder.ApplyConfiguration(new ProductVariantConfiguration());
        modelBuilder.ApplyConfiguration(new PaymentConfiguration());
        modelBuilder.ApplyConfiguration(new FinanceTenantConfiguration());
        modelBuilder.ApplyConfiguration(new FinanceBranchConfiguration());
        modelBuilder.ApplyConfiguration(new CostCenterConfiguration());
        modelBuilder.ApplyConfiguration(new ChartOfAccountConfiguration());
        modelBuilder.ApplyConfiguration(new FinanceAccountConfiguration());
        modelBuilder.ApplyConfiguration(new AccountingPeriodConfiguration());
        modelBuilder.ApplyConfiguration(new JournalEntryConfiguration());
        modelBuilder.ApplyConfiguration(new JournalEntryLineConfiguration());
        modelBuilder.ApplyConfiguration(new FinancialTransactionConfiguration());
        modelBuilder.ApplyConfiguration(new RecurringFinancialObligationConfiguration());
        modelBuilder.ApplyConfiguration(new PayrollRunConfiguration());
        modelBuilder.ApplyConfiguration(new PayrollLineConfiguration());
        modelBuilder.ApplyConfiguration(new FinancialApprovalLogConfiguration());
        modelBuilder.ApplyConfiguration(new FinancialAuditLogConfiguration());
        modelBuilder.ApplyConfiguration(new FinanceNumberSequenceConfiguration());
        modelBuilder.ApplyConfiguration(new CashRegisterConfiguration());
        modelBuilder.ApplyConfiguration(new CashierShiftConfiguration());
        modelBuilder.ApplyConfiguration(new CashShiftMovementConfiguration());
        modelBuilder.ApplyConfiguration(new CustomerReceivableConfiguration());
        modelBuilder.ApplyConfiguration(new SupplierPayableConfiguration());

        modelBuilder.ApplyConfiguration(new PromotionConfiguration());
        modelBuilder.ApplyConfiguration(new PromotionConditionConfiguration());
        modelBuilder.ApplyConfiguration(new DiscountConfiguration());
        modelBuilder.ApplyConfiguration(new ProductPromotionConfiguration());
        modelBuilder.ApplyConfiguration(new OrderPromotionConfiguration());
        modelBuilder.ApplyConfiguration(new CategoryPromotionConfiguration());
        modelBuilder.ApplyConfiguration(new BrandPromotionConfiguration());
        modelBuilder.ApplyConfiguration(new UserPromotionConfiguration());
        modelBuilder.ApplyConfiguration(new RolePromotionConfiguration());
        modelBuilder.ApplyConfiguration(new BranchPromotionConfiguration());
        modelBuilder.ApplyConfiguration(new PromotionRedemptionConfiguration());
        modelBuilder.ApplyConfiguration(new BasketConfiguration());
        modelBuilder.ApplyConfiguration(new BasketItemConfiguration());
    }

    private static void ConfigureEavAttributes(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AttributeDefinition>(builder =>
        {
            builder.HasKey(a => a.Id);
            builder.Property(a => a.Code).IsRequired().HasMaxLength(100);
            builder.Property(a => a.Name).IsRequired().HasMaxLength(200);
            builder.Property(a => a.Unit).HasMaxLength(50);
            builder.Property(a => a.ValidationRegex).HasMaxLength(500);
            builder.Property(a => a.MinValue).HasPrecision(18, 2);
            builder.Property(a => a.MaxValue).HasPrecision(18, 2);
            builder.HasIndex(a => new { a.Code, a.DataType }).IsUnique().HasFilter("[IsDeleted] = 0");
            builder.HasMany(a => a.Options).WithOne(o => o.AttributeDefinition).HasForeignKey(o => o.AttributeDefinitionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AttributeOption>(builder =>
        {
            builder.HasKey(o => o.Id);
            builder.Property(o => o.Value).IsRequired().HasMaxLength(200);
            builder.Property(o => o.Label).HasMaxLength(200);
        });

        modelBuilder.Entity<CategoryAttributeDefinition>(builder =>
        {
            builder.HasKey(ca => ca.Id);
            builder.HasIndex(ca => new { ca.CategoryId, ca.AttributeDefinitionId }).IsUnique().HasFilter("[IsDeleted] = 0");
            builder.HasOne(ca => ca.Category).WithMany(c => c.CategoryAttributeDefinitions).HasForeignKey(ca => ca.CategoryId).OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(ca => ca.AttributeDefinition).WithMany().HasForeignKey(ca => ca.AttributeDefinitionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProductAttributeValue>(builder =>
        {
            builder.HasKey(v => v.Id);
            builder.Property(v => v.StringValue).HasMaxLength(2000);
            builder.Property(v => v.AttributeOptionIds).HasMaxLength(1000);
            builder.Property(v => v.DecimalValue).HasPrecision(18, 2);
            builder.HasIndex(v => v.ProductId);
            builder.HasIndex(v => new { v.ProductId, v.IsDeleted });
            builder.HasIndex(v => new { v.ProductId, v.AttributeDefinitionId });
            builder.HasOne(v => v.Product).WithMany(p => p.AttributeValues).HasForeignKey(v => v.ProductId).OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(v => v.AttributeDefinition).WithMany().HasForeignKey(v => v.AttributeDefinitionId).OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(v => v.AttributeOption).WithMany().HasForeignKey(v => v.AttributeOptionId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
