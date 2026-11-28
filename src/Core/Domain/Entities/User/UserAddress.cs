using System.ComponentModel.DataAnnotations.Schema;
using Domain.ValueObjects;

namespace Domain.Entities;

public class UserAddress : BaseModel<int>
{
    public string? FullName { get; set; }
    public string Street { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string ZipCode { get; set; } = string.Empty;
    public string Country { get; set; } = "Iran";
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

    public bool IsPrimary { get; set; }
    public string UserId { get; set; } = string.Empty;
    public User User { get; set; } = null!;
}