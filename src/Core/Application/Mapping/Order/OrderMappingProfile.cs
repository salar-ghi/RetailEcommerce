namespace Application.Mapping;

public class OrderMappingProfile : IRegister
{
    public void Register(TypeAdapterConfig config)
    {
        config.NewConfig<Order, OrderDto>()
            .Map(dest => dest.UserId, src => src.CustomerId)
            .Map(dest => dest.CustomerId, src => src.CustomerId)
            .Map(dest => dest.Customer, src => src.Customer != null ? ($"{src.Customer.FirstName} {src.Customer.LastName}").Trim() : string.Empty)
            .Map(dest => dest.CustomerPhone, src => src.Customer != null ? src.Customer.PhoneNumber : string.Empty)
            .Map(dest => dest.OrderDate, src => src.CreatedTime)
            .Map(dest => dest.Date, src => src.CreatedTime.ToString("yyyy-MM-dd"))
            .Map(dest => dest.CustomerAddress, src => src.ShippingAddress != null ? src.ShippingAddress.AddressLine1 : string.Empty)
            .Map(dest => dest.ShippingLatitude, src => src.ShippingLatitude ?? (src.ShippingAddress != null ? src.ShippingAddress.Latitude : null))
            .Map(dest => dest.ShippingLongitude, src => src.ShippingLongitude ?? (src.ShippingAddress != null ? src.ShippingAddress.Longitude : null))
            .Map(dest => dest.CustomerLatitude, src => src.ShippingLatitude ?? (src.ShippingAddress != null ? src.ShippingAddress.Latitude : null))
            .Map(dest => dest.CustomerLongitude, src => src.ShippingLongitude ?? (src.ShippingAddress != null ? src.ShippingAddress.Longitude : null))
            .Map(dest => dest.Coordinates, src => BuildCoordinatesDto(
                src.ShippingLatitude ?? (src.ShippingAddress != null ? src.ShippingAddress.Latitude : null),
                src.ShippingLongitude ?? (src.ShippingAddress != null ? src.ShippingAddress.Longitude : null)))
            .Map(dest => dest.Source, src => ToClientEnum(src.Source.ToString()))
            .Map(dest => dest.Channel, src => MapOrderChannel(src.Channel))
            .Map(dest => dest.BranchId, src => src.BranchId)
            .Map(dest => dest.RegisterId, src => src.RegisterId)
            .Map(dest => dest.CashierShiftId, src => src.CashierShiftId)
            .Map(dest => dest.Status, src => MapOrderStatus(src.Status))
            .Map(dest => dest.DiscountAmount, src => src.DiscountAmount)
            .Map(dest => dest.AppliedPromotionCode, src => src.AppliedPromotionCode)
            .Map(dest => dest.AppliedPromotionId, src => src.AppliedPromotionId)
            .Map(dest => dest.TaxRate, src => src.TaxRate)
            .Map(dest => dest.TaxAmount, src => src.TaxAmount)
            .Map(dest => dest.ShippingAmount, src => src.ShippingAmount)
            .Map(dest => dest.TotalAmount, src => src.TotalAmount)
            .Map(dest => dest.TotalPrice, src => src.FinalAmount)
            .Map(dest => dest.Total, src => src.SubtotalAmount)
            .Map(dest => dest.PaymentStatus, src => src.Payments.Any(p => p.Status != PaymentStatus.Completed) ? "pending" : "paid")
            .Map(dest => dest.TotalItems, src => src.TotalItems)
            .Map(dest => dest.FinalTotal, src => src.FinalAmount)
            .Map(dest => dest.ShippingAddress, src => src.ShippingAddress);

        config.NewConfig<ShippingAddress, ShippingAddressDto>()
            .Map(dest => dest.Coordinates, src => BuildCoordinatesDto(src.Latitude, src.Longitude));

        config.NewConfig<ShippingAddressDto, ShippingAddress>()
            .Ignore(dest => dest.Coordinates)
            .Ignore(dest => dest.OrderId)
            .Ignore(dest => dest.Order);

        config.NewConfig<OrderItem, OrderItemDto>()
            .Map(dest => dest.ProductName, src => src.Product != null ? src.Product.Name : string.Empty)
            .Map(dest => dest.DiscountAmount, src => src.DiscountAmount)
            .Map(dest => dest.DiscountedPrice, src => src.DiscountedPrice)
            .Map(dest => dest.TotalPrice, src => src.Subtotal)
            .TwoWays();
    }

    private static LocationCoordinatesDto? BuildCoordinatesDto(double? latitude, double? longitude)
    {
        if (!latitude.HasValue || !longitude.HasValue)
            return null;

        return new LocationCoordinatesDto
        {
            Latitude = latitude.Value,
            Longitude = longitude.Value
        };
    }

    private static string MapOrderChannel(OrderChannel channel) => channel switch
    {
        OrderChannel.Online => "online",
        OrderChannel.PhysicalPos => "physical_pos",
        OrderChannel.Phone => "phone",
        OrderChannel.Marketplace => "marketplace",
        _ => "online"
    };

    private static string MapOrderStatus(OrderStatus status) => status switch
    {
        OrderStatus.Processing => "approved",
        OrderStatus.Pending => "pending",
        OrderStatus.Rejected => "rejected",
        OrderStatus.Shipped => "shipped",
        OrderStatus.Delivered or OrderStatus.Completed => "delivered",
        _ => ToClientEnum(status.ToString())
    };

    private static string ToClientEnum(string value) => string.Concat(value.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
}
