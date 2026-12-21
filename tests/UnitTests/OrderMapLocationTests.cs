using Application.Configuration;
using Application.DTOs;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain.Entities;
using Domain.Enums;
using Domain.ValueObjects;
using Infrastructure.Data;
using Infrastructure.Repositories;
using Mapster;
using MapsterMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Moq;
using Xunit;

namespace UnitTests;

public class OrderMapLocationTests : IDisposable
{
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly OrderService _orderService;
    private readonly UserAddressService _userAddressService;

    public OrderMapLocationTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        _dbContext = new AppDbContext(options);

        var mockDistributedCache = new Mock<IDistributedCache>();
        _unitOfWork = new UnitOfWork(_dbContext, mockDistributedCache.Object);

        var config = new TypeAdapterConfig();
        new OrderMappingProfile().Register(config);
        new PaymentMappingProfile().Register(config);
        new UserMappingProfile().Register(config);
        _mapper = new ServiceMapper(null!, config);

        var mockBasketService = new Mock<IBasketService>();
        var mockCacheService = new Mock<IRedisCacheService>();
        var mockFinanceService = new Mock<IFinanceService>();

        _orderService = new OrderService(
            _unitOfWork,
            mockBasketService.Object,
            _mapper,
            mockCacheService.Object,
            mockFinanceService.Object);

        _userAddressService = new UserAddressService(_unitOfWork, _mapper);
    }

    private async Task SeedProductWithStockAsync(long productId = 1, int quantity = 50)
    {
        _dbContext.Products.Add(new Product
        {
            Id = productId,
            Name = $"Product {productId}",
            Description = "Test product",
            StorageLocationNote = "",
            IsActive = true
        });

        _dbContext.ProductStocks.Add(new ProductStock
        {
            Id = productId,
            ProductId = productId,
            Quantity = quantity,
            ReservedQuantity = 0,
            RowVersion = Array.Empty<byte>(),
            CreatedTime = DateTime.UtcNow
        });

        await _dbContext.SaveChangesAsync();
    }

    [Fact]
    public void LocationCoordinates_ValidatesRangesAndPartialPairs()
    {
        Assert.Null(LocationCoordinates.TryCreate(null, null));

        var valid = LocationCoordinates.TryCreate(35.6892, 51.3890);
        Assert.NotNull(valid);
        Assert.Equal(35.6892, valid!.Latitude);
        Assert.Equal(51.3890, valid.Longitude);

        Assert.Throws<ArgumentException>(() => LocationCoordinates.TryCreate(35.6892, null));
        Assert.Throws<ArgumentException>(() => LocationCoordinates.TryCreate(null, 51.3890));
        Assert.Throws<ArgumentOutOfRangeException>(() => LocationCoordinates.TryCreate(91.0, 51.3890));
        Assert.Throws<ArgumentOutOfRangeException>(() => LocationCoordinates.TryCreate(-91.0, 51.3890));
        Assert.Throws<ArgumentOutOfRangeException>(() => LocationCoordinates.TryCreate(35.6892, 181.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => LocationCoordinates.TryCreate(35.6892, -181.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => LocationCoordinates.TryCreate(double.NaN, 51.3890));
    }

    [Fact]
    public async Task CreateStorefrontOrderAsync_PersistsOpenStreetMapCoordinatesAndStructuredAddress()
    {
        // Arrange
        var userId = Guid.NewGuid().ToString();
        _dbContext.Users.Add(new User
        {
            Id = userId,
            Username = "09121112233",
            PhoneNumber = "09121112233",
            Email = "buyer@example.com",
            FirstName = "Ali",
            LastName = "Rezaei",
            PasswordHash = "hash",
            IsActive = true
        });
        await SeedProductWithStockAsync(1, 20);
        _dbContext.ProductUnitPrices.Add(new ProductUnitPrice { ProductId = 1, Price = 125000m, Currency = "IRR" });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var request = new CreateStorefrontOrderRequest
        {
            UserId = userId,
            ShippingAddress = "استان تهران، شهر تهران، خیابان ولیعصر، پلاک ۱۰",
            ShippingLatitude = 35.6892,
            ShippingLongitude = 51.3890,
            City = "تهران",
            Province = "تهران",
            PostalCode = "1234567890",
            Notes = "لطفاً قبل از ارسال تماس بگیرید",
            PaymentMethod = "online",
            TotalPrice = 250000m,
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = 1, Quantity = 2, Price = 125000m }
            }
        };

        // Act
        var created = await _orderService.CreateStorefrontOrderAsync(request);
        var loadedById = await _orderService.GetOrderByIdAsync(created.Id);
        var userOrders = (await _orderService.GetUserOrdersAsync(userId)).ToList();

        // Assert persisted entity
        var stored = await _dbContext.Orders.AsNoTracking().FirstAsync(o => o.Id == created.Id);
        Assert.Equal(35.6892, stored.ShippingLatitude);
        Assert.Equal(51.3890, stored.ShippingLongitude);
        Assert.Equal(35.6892, stored.ShippingAddress.Latitude);
        Assert.Equal(51.3890, stored.ShippingAddress.Longitude);
        Assert.Equal("تهران", stored.ShippingAddress.City);
        Assert.Equal("تهران", stored.ShippingAddress.State);
        Assert.Equal("1234567890", stored.ShippingAddress.PostalCode);
        Assert.Equal("لطفاً قبل از ارسال تماس بگیرید", stored.Notes);

        // Assert DTO responses across Create / GetById / GetUserOrders
        foreach (var dto in new[] { created, loadedById, Assert.Single(userOrders) })
        {
            Assert.Equal(35.6892, dto.ShippingLatitude);
            Assert.Equal(51.3890, dto.ShippingLongitude);
            Assert.Equal(35.6892, dto.CustomerLatitude);
            Assert.Equal(51.3890, dto.CustomerLongitude);
            Assert.NotNull(dto.Coordinates);
            Assert.Equal(35.6892, dto.Coordinates!.Lat);
            Assert.Equal(51.3890, dto.Coordinates.Lng);
            Assert.NotNull(dto.ShippingAddress);
            Assert.Equal(35.6892, dto.ShippingAddress.Latitude);
            Assert.Equal(51.3890, dto.ShippingAddress.Longitude);
            Assert.NotNull(dto.ShippingAddress.Coordinates);
            Assert.Equal(35.6892, dto.ShippingAddress.Coordinates!.Latitude);
            Assert.Equal(51.3890, dto.ShippingAddress.Coordinates.Longitude);
        }
    }

    [Fact]
    public async Task CreateStorefrontOrderAsync_AcceptsCoordinatesObject_AndRejectsIncompleteCoordinates()
    {
        var userId = Guid.NewGuid().ToString();
        await SeedProductWithStockAsync(2, 10);
        _dbContext.ProductUnitPrices.Add(new ProductUnitPrice { ProductId = 2, Price = 50000m, Currency = "IRR" });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var validRequest = new CreateStorefrontOrderRequest
        {
            UserId = userId,
            ShippingAddress = "اصفهان، میدان نقش جهان",
            Coordinates = new LocationCoordinatesDto { Lat = 32.6577, Lng = 51.6776 },
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = 2, Quantity = 1, Price = 50000m }
            }
        };

        var result = await _orderService.CreateStorefrontOrderAsync(validRequest);
        Assert.Equal(32.6577, result.ShippingLatitude);
        Assert.Equal(51.6776, result.ShippingLongitude);

        var partialRequest = new CreateStorefrontOrderRequest
        {
            UserId = userId,
            ShippingAddress = "تهران",
            ShippingLatitude = 35.6892,
            ShippingLongitude = null,
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = 2, Quantity = 1, Price = 50000m }
            }
        };

        await Assert.ThrowsAsync<ArgumentException>(() => _orderService.CreateStorefrontOrderAsync(partialRequest));
    }

    [Fact]
    public async Task CreateManualOrderAsync_PersistsCustomerMapCoordinatesItemMetadataAndCustomerAddress()
    {
        // Arrange
        await SeedProductWithStockAsync(3, 15);
        _dbContext.ProductUnitPrices.Add(new ProductUnitPrice { ProductId = 3, Price = 1000000m, Currency = "IRR" });
        _dbContext.Roles.Add(new Role { Id = 1, Name = "Customer" });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var request = new CreateManualOrderRequest
        {
            Customer = "سارا محمدی",
            CustomerPhone = "09123456789",
            CustomerAddress = "تهران، میدان آزادی، خیابان آزادی",
            CustomerLatitude = 35.6997,
            CustomerLongitude = 51.3380,
            Channel = "panel",
            Notes = null,
            Total = 1000000m,
            DiscountAmount = 50000m,
            FinalTotal = 950000m,
            Items = new List<CreateOrderItemRequest>
            {
                new()
                {
                    ProductId = 3,
                    ProductName = "Product 3",
                    Quantity = 1,
                    UnitPrice = 1000000m,
                    TotalPrice = 1000000m,
                    SerialNumber = "SN-2026-001",
                    BatchCode = "BATCH-A1"
                }
            },
            Payments = new List<OrderPaymentSplitDto>
            {
                new()
                {
                    Method = "card",
                    Amount = 950000m,
                    GatewayTxnId = "REF-12345"
                }
            }
        };

        // Act
        var created = await _orderService.CreateManualOrderAsync(request);

        // Assert Order & DTO
        Assert.Equal(35.6997, created.CustomerLatitude);
        Assert.Equal(51.3380, created.CustomerLongitude);
        Assert.Equal(35.6997, created.ShippingLatitude);
        Assert.Equal(51.3380, created.ShippingLongitude);
        Assert.NotNull(created.Coordinates);
        Assert.Equal(35.6997, created.Coordinates!.Latitude);
        Assert.Equal(51.3380, created.Coordinates.Longitude);
        Assert.Equal("online", created.Channel);
        Assert.Equal(string.Empty, created.Notes);
        Assert.Single(created.Items);
        Assert.Equal("SN-2026-001", created.Items[0].SerialNumber);
        Assert.Equal("BATCH-A1", created.Items[0].BatchCode);

        // Assert newly created customer has a primary UserAddress with the pinned coordinates
        var customerAddresses = await _dbContext.UserAddresses
            .Where(a => a.UserId == created.CustomerId)
            .ToListAsync();
        var savedAddr = Assert.Single(customerAddresses);
        Assert.True(savedAddr.IsPrimary);
        Assert.Equal("تهران، میدان آزادی، خیابان آزادی", savedAddr.Street);
        Assert.Equal(35.6997, savedAddr.Latitude);
        Assert.Equal(51.3380, savedAddr.Longitude);
    }

    [Fact]
    public async Task UpdateManualOrderAsync_UpdatesShippingAddressMapCoordinatesNotesAndStatus()
    {
        // Arrange
        var customerId = Guid.NewGuid().ToString();
        _dbContext.Users.Add(new User
        {
            Id = customerId,
            Username = "09120001122",
            PhoneNumber = "09120001122",
            Email = "c@example.com",
            FirstName = "Reza",
            LastName = "Karimi",
            PasswordHash = "hash",
            IsActive = true
        });
        await SeedProductWithStockAsync(4, 10);
        _dbContext.ProductUnitPrices.Add(new ProductUnitPrice { ProductId = 4, Price = 100000m, Currency = "IRR" });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var created = await _orderService.CreateManualOrderAsync(new CreateManualOrderRequest
        {
            CustomerId = customerId,
            Customer = "Reza Karimi",
            CustomerAddress = "آدرس اولیه",
            CustomerLatitude = 35.6892,
            CustomerLongitude = 51.3890,
            FinalTotal = 100000m,
            Items = new List<CreateOrderItemRequest>
            {
                new() { ProductId = 4, Quantity = 1, UnitPrice = 100000m, TotalPrice = 100000m }
            },
            Payments = new List<OrderPaymentSplitDto>()
        });

        // Act
        var updated = await _orderService.UpdateManualOrderAsync(created.Id, new UpdateManualOrderRequest
        {
            Status = "shipped",
            CustomerAddress = "تهران، ونک، خیابان ملاصدرا",
            CustomerLatitude = 35.7575,
            CustomerLongitude = 51.4099,
            Notes = "ارسال با پیک"
        });

        // Assert
        Assert.Equal("shipped", updated.Status);
        Assert.Equal("تهران، ونک، خیابان ملاصدرا", updated.CustomerAddress);
        Assert.Equal(35.7575, updated.ShippingLatitude);
        Assert.Equal(51.4099, updated.ShippingLongitude);
        Assert.Equal(35.7575, updated.CustomerLatitude);
        Assert.Equal(51.4099, updated.CustomerLongitude);
        Assert.Equal("ارسال با پیک", updated.Notes);
        Assert.NotNull(updated.ShippingDate);
    }

    [Fact]
    public async Task UserAddressService_SupportsStringUserIdMapCoordinatesAndPrimarySwitching()
    {
        var userId = Guid.NewGuid().ToString();

        var first = await _userAddressService.AddAddressAsync(new UserAddressDto
        {
            UserId = userId,
            FullName = "سارا احمدی",
            Address = "تهران، سعادت آباد",
            City = "تهران",
            State = "تهران",
            ZipCode = "1998877665",
            Latitude = 35.7819,
            Longitude = 51.3752,
            IsPrimary = true
        });

        Assert.True(first.Id > 0);
        Assert.Equal(userId, first.UserId);
        Assert.Equal("تهران، سعادت آباد", first.Street);
        Assert.Equal("تهران، سعادت آباد", first.Address);
        Assert.Equal(35.7819, first.Latitude);
        Assert.Equal(51.3752, first.Longitude);
        Assert.NotNull(first.Coordinates);
        Assert.Equal(35.7819, first.Coordinates!.Lat);
        Assert.Equal(51.3752, first.Coordinates.Lng);
        Assert.True(first.IsPrimary);

        var second = await _userAddressService.AddAddressAsync(new UserAddressDto
        {
            UserId = userId,
            FullName = "سارا احمدی - محل کار",
            Street = "تهران، جردن",
            City = "تهران",
            State = "تهران",
            ZipCode = "1915612345",
            Coordinates = new LocationCoordinatesDto { Lat = 35.7642, Lng = 51.4161 },
            IsDefault = true
        });

        var allUserAddresses = (await _userAddressService.SearchAddressesByUserIdAsync(userId)).ToList();
        Assert.Equal(2, allUserAddresses.Count);
        Assert.False(allUserAddresses.Single(a => a.Id == first.Id).IsPrimary);
        Assert.True(allUserAddresses.Single(a => a.Id == second.Id).IsPrimary);
        Assert.Equal(35.7642, allUserAddresses.Single(a => a.Id == second.Id).Latitude);
        Assert.Equal(51.4161, allUserAddresses.Single(a => a.Id == second.Id).Longitude);

        // Invalid coordinates must be rejected on update
        second.Latitude = 120.0;
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _userAddressService.UpdateAddressAsync(second));
    }

    public void Dispose()
    {
        _dbContext.Database.EnsureDeleted();
        _dbContext.Dispose();
    }
}
