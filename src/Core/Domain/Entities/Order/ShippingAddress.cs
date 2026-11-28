using System.ComponentModel.DataAnnotations.Schema;
using Domain.ValueObjects;

namespace Domain.Entities;

public class ShippingAddress
{
    public string AddressLine1 { get; set; } = string.Empty;
    public string Street { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string PostalCode { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    [NotMapped]
    public LocationCoordinates? Coordinates
    {
        get => LocationCoordinates.TryCreate(Latitude, Longitude);
        set
        {
            Latitude = value?.Latitude;
            Longitude = value?.Longitude;
        }
    }

    public string OrderId { get; set; } = string.Empty;
    public Order Order { get; set; } = null!;
}
