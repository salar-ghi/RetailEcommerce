namespace Application.DTOs;

public class UserAddressDto
{
    public int Id { get; set; }
    public string? FullName { get; set; }
    public string Street { get; set; } = string.Empty;

    public string Address
    {
        get => Street;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) || string.IsNullOrEmpty(Street))
            {
                Street = value ?? string.Empty;
            }
        }
    }

    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string ZipCode { get; set; } = string.Empty;
    public string Country { get; set; } = "Iran";
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public LocationCoordinatesDto? Coordinates { get; set; }
    public bool IsPrimary { get; set; }

    public bool IsDefault
    {
        get => IsPrimary;
        set => IsPrimary = value;
    }

    public string UserId { get; set; } = string.Empty;
}
