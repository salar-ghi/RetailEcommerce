using Infrastructure.Diagnostics;
using Infrastructure.Persistence;
using Infrastructure.Services;
using Mapster;
using MapsterMapper;
using Microsoft.Extensions.Options;

namespace Infrastructure;
public static class DependencyInjection
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = NormalizeSqlConnectionString(configuration.GetConnectionString("DefaultConnection"));
        services.AddSingleton<DbTelemetryStore>();
        services.AddSingleton<DbTelemetryInterceptor>();
        services.AddSingleton<DbQueryTimingInterceptor>();
        services.AddDbContext<AppDbContext>((serviceProvider, options) =>
        {
            options.UseSqlServer(connectionString,
                sqlServerOptionsAction: sqlOptions =>
                {
                    sqlOptions.EnableRetryOnFailure(
                        maxRetryCount: 3,
                        maxRetryDelay: TimeSpan.FromSeconds(1),
                        errorNumbersToAdd: null);
                });
            options.AddInterceptors(
                serviceProvider.GetRequiredService<AuditInterceptor>(),
                serviceProvider.GetRequiredService<DbTelemetryInterceptor>());
            options.EnableThreadSafetyChecks(true);
            options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
        });

        // Dedicated pooled DbContextFactory for non-blocking activity batch writes & rollups
        // (isolated from request-scoped Order/Basket transactions and AuditInterceptor).
        services.AddPooledDbContextFactory<ActivityDbContext>((serviceProvider, options) =>
        {
            options.UseSqlServer(connectionString,
                sqlServerOptionsAction: sqlOptions =>
                {
                    sqlOptions.EnableRetryOnFailure(
                        maxRetryCount: 3,
                        maxRetryDelay: TimeSpan.FromMilliseconds(50),
                        errorNumbersToAdd: null);
                });
            options.AddInterceptors(serviceProvider.GetRequiredService<DbTelemetryInterceptor>());
            options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
        });

        // Redis Distributed Cache - Singleton (shared across app lifetime)
        // Fall back to in-memory distributed cache when unconfigured; enforce fast timeouts and IPv4 loopback when configured.
        var redisConnection = configuration.GetConnectionString("RedisConnection");
        if (string.IsNullOrWhiteSpace(redisConnection))
        {
            services.AddDistributedMemoryCache();
        }
        else
        {
            var redisOptions = StackExchange.Redis.ConfigurationOptions.Parse(redisConnection);
            redisOptions.AbortOnConnectFail = false;
            redisOptions.ConnectTimeout = 1500;
            redisOptions.SyncTimeout = 1500;
            redisOptions.AsyncTimeout = 1500;
            redisOptions.ConnectRetry = 1;

            // Normalize 'localhost' to 127.0.0.1 to avoid IPv6 (::1) DNS/connect stalls.
            for (var i = 0; i < redisOptions.EndPoints.Count; i++)
            {
                if (redisOptions.EndPoints[i] is System.Net.DnsEndPoint dns &&
                    string.Equals(dns.Host, "localhost", StringComparison.OrdinalIgnoreCase))
                {
                    redisOptions.EndPoints[i] = new System.Net.IPEndPoint(
                        System.Net.IPAddress.Loopback,
                        dns.Port > 0 ? dns.Port : 6379);
                }
            }

            services.AddStackExchangeRedisCache(options =>
            {
                options.ConfigurationOptions = redisOptions;
            });
        }


        services.AddMemoryCache();
        services.AddSingleton<RedisCacheService>();
        services.AddSingleton<IRedisCacheService>(sp => sp.GetRequiredService<RedisCacheService>());
        services.AddSingleton<IHomeCacheService, HomeCacheService>();

        var typeAdapterConfig = TypeAdapterConfig.GlobalSettings;
        typeAdapterConfig.Scan(typeof(BrandMappingProfile).Assembly);
        services.AddSingleton(typeAdapterConfig);
        services.AddScoped<IMapper, ServiceMapper>();

        // Logging - Singleton (default ILogger<T> is fine)
        services.AddLogging();

        // Unit of Work - Scoped (shared per request)
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        // Generic Repository - Scoped (shared per request)
        services.AddScoped(typeof(IRepository<,>), typeof(Repository<,>));

        // Specific Repositories - Scoped (shared per request)
        services.AddScoped<IBrandRepository, BrandRepository>();
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<ICategoryAttributeRepository, CategoryAttributeRepository>();
        services.AddScoped<ICategoryAttributeDefinitionRepository, CategoryAttributeDefinitionRepository>();
        services.AddScoped<IAttributeDefinitionRepository, AttributeDefinitionRepository>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IProductAttributeRepository, ProductAttributeRepository>();
        services.AddScoped<IProductDimensionsRepository, ProductDimensionsRepository>();
        services.AddScoped<IProductImageRepository, ProductImageRepository>();
        services.AddScoped<IProductContentBlockRepository, ProductContentBlockRepository>();
        services.AddScoped<IProductReviewRepository, ProductReviewRepository>();
        services.AddScoped<IProductStockRepository, ProductStockRepository>();
        services.AddScoped<IProductSupplierRepository, ProductSupplierRepository>();
        services.AddScoped<IProductTagRepository, ProductTagRepository>();
        services.AddScoped<IProductUnitPriceRepository, ProductUnitPriceRepository>();
        services.AddScoped<IProductVariantRepository, ProductVariantRepository>();
        services.AddScoped<IStorageSpaceRepository, StorageSpaceRepository>();
        services.AddScoped<IStorageZoneRepository, StorageZoneRepository>();
        services.AddScoped<IShelfRepository, ShelfRepository>();
        services.AddScoped<ISupplierRepository, SupplierRepository>();
        services.AddScoped<ITagRepository, TagRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IUserRoleRepository, UserRoleRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IUserAddressRepository, UserAddressRepository>();
        services.AddScoped<IUserActivityRepository, UserActivityRepository>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<IOrderItemRepository, OrderItemRepository>();
        services.AddScoped<IBasketRepository, BasketRepository>();
        services.AddScoped<IPromotionRepository, PromotionRepository>();
        services.AddScoped<IPaymentRepository, PaymentRepository>();
        services.AddScoped<IFinanceRepository, FinanceRepository>();
        services.AddScoped<IBannerRepository, BannerRepository>();
        services.AddScoped<IBannerPlacementRepository, BannerPlacementRepository>();
        services.AddScoped<IBannerPlacementMapRepository, BannerPlacementMapRepository>();

        services.AddScoped<IAnalyticsRepository, AnalyticsRepository>();

        // Register Services from Application Layer

        services.AddScoped<IBasketService, BasketService>();
        services.AddScoped<IOrderService, OrderService>();
        services.AddScoped<IPromotionService, PromotionService>();
        services.AddScoped<IPaymentService, PaymentService>();
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IBannerService, BannerService>();
        services.AddScoped<IBannerPlacementService, BannerPlacementService>();
        services.AddScoped<IHomeService, HomeService>();
        services.AddScoped<ISeoService, SeoService>();

        services.AddScoped<IProductService, ProductService>();
        services.AddScoped<ProductAttributeService>();
        services.AddScoped<ProductDimensionsService>();
        services.AddScoped<ProductReviewService>();
        services.AddScoped<ProductStockService>();
        services.AddScoped<ProductVariantService>();
        services.AddScoped<ProductImageService>();
        services.AddScoped<ProductSupplierService>();
        services.AddScoped<ProductTagService>();
        services.AddScoped<ProductUnitPriceService>();
        services.AddScoped<IInventoryService, InventoryService>();
        services.AddScoped<IFinanceService, FinanceService>();

        services.AddScoped<BrandService>();
        services.AddScoped<CategoryService>();
        services.AddScoped<CategoryAttributeService>();
        services.AddScoped<AttributeDefinitionService>();
        services.AddScoped<SupplierService>();
        services.AddScoped<TagService>();
        services.AddScoped<RoleService>();
        services.AddScoped<UserRoleService>();
        services.AddScoped<UserAddressService>();
        services.AddScoped<IUserActivityService, UserActivityService>();

        services.AddScoped<IAnalyticsService, AnalyticsService>();

        // Add other services as needed: services.AddScoped<CategoryService>();

        // Register Caching Service
        services.AddScoped<IPasswordHasher, PasswordHasher>();
        services.AddScoped<IJwtTokenGenerator, JwtTokenGenerator>();

        services.AddScoped<DatabaseSeeder>();
        services.AddScoped<MediaStorageMigrationService>();

        services.AddScoped<IImageHelper, ImageHelper>();
        services.Configure<CatalogImportOptions>(configuration.GetSection(CatalogImportOptions.SectionName));
        services.AddHttpClient(SafeExternalHttpClient.HttpClientName, (sp, client) =>
            {
                var options = sp.GetRequiredService<IOptions<CatalogImportOptions>>().Value;
                SafeExternalHttpClient.ConfigureClient(client, options);
            })
            .ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var options = sp.GetRequiredService<IOptions<CatalogImportOptions>>().Value;
                return SafeExternalHttpClient.CreateSocketsHttpHandler(options);
            });
        services.AddHttpClient(ProductUrlImportService.ScraperWorkerHttpClientName, (sp, client) =>
        {
            var options = sp.GetRequiredService<IOptions<CatalogImportOptions>>().Value;
            var timeoutSeconds = options.TimeoutSeconds > 0 ? Math.Clamp(options.TimeoutSeconds, 5, 120) : 15;
            client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        });
        services.AddScoped<ISafeExternalHttpClient>(sp =>
        {
            var factory = sp.GetRequiredService<System.Net.Http.IHttpClientFactory>();
            var options = sp.GetRequiredService<IOptions<CatalogImportOptions>>();
            var logger = sp.GetService<ILogger<SafeExternalHttpClient>>();
            return new SafeExternalHttpClient(
                factory.CreateClient(SafeExternalHttpClient.HttpClientName),
                dnsResolver: null,
                options: options,
                logger: logger);
        });
        services.AddSingleton<IBrowserProductFetcher, HeadlessBrowserProductFetcher>();
        services.AddScoped<IProductUrlImportService, ProductUrlImportService>();
        services.AddSingleton<IActivityIngestionQueue>(_ =>
            new ActivityIngestionQueue(configuration.GetValue<int?>("ActivityTracking:QueueCapacity") ?? ActivityIngestionQueue.DefaultCapacity));
        services.AddSingleton<IIdentityStitchQueue>(_ =>
            new IdentityStitchQueue(configuration.GetValue<int?>("ActivityTracking:StitchQueueCapacity") ?? IdentityStitchQueue.DefaultCapacity));
        services.AddSingleton<IActivityAnalyticsCache, ActivityAnalyticsCache>();
        services.AddSingleton<IActivityBatchWriter, ActivityBatchWriter>();
        services.AddSingleton<IActivityRollupService, ActivityRollupService>();
        services.AddSingleton<IActivityAnalyticsReadService, ActivityAnalyticsReadService>();
        services.AddSingleton<IBehaviorGoalService, BehaviorGoalService>();
        services.Configure<PaymentGatewaysOptions>(configuration.GetSection(PaymentGatewaysOptions.SectionName));
        services.AddHttpClient(ZarinpalGatewayProvider.HttpClientName, (sp, client) =>
        {
            var options = sp.GetRequiredService<IOptions<PaymentGatewaysOptions>>().Value;
            var timeoutSeconds = options.Zarinpal?.TimeoutSeconds ?? 15;
            client.Timeout = TimeSpan.FromSeconds(timeoutSeconds > 0 ? Math.Clamp(timeoutSeconds, 5, 120) : 15);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
        });
        services.AddScoped<IPaymentGatewayProvider>(sp =>
            new ZarinpalGatewayProvider(
                sp.GetRequiredService<System.Net.Http.IHttpClientFactory>().CreateClient(ZarinpalGatewayProvider.HttpClientName),
                sp.GetRequiredService<IOptions<PaymentGatewaysOptions>>(),
                sp.GetService<ILogger<ZarinpalGatewayProvider>>()));
        services.AddHostedService<DatabaseSeederHostedService>();
        services.AddHostedService<HomeCacheWarmupService>();
        services.AddHostedService<ExpiredOrderReservationWorker>();
        services.AddHostedService<ActivityIngestionWorker>();
        services.AddHostedService<IdentityStitchWorker>();
        services.AddHostedService<ActivityRollupWorker>();
        return services;
    }

    public static string? NormalizeSqlConnectionString(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return connectionString;
        }

        try
        {
            var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString)
            {
                Pooling = true
            };

            if (builder.MinPoolSize < 5)
            {
                builder.MinPoolSize = 5;
            }

            if (builder.MaxPoolSize < 100)
            {
                builder.MaxPoolSize = 100;
            }

            return builder.ConnectionString;
        }
        catch (ArgumentException)
        {
            return connectionString;
        }
    }
}
