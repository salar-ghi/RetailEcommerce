namespace Application.DTOs;

public class LocationCoordinatesDto
{
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    public double? Lat
    {
        get => Latitude;
        set
        {
            if (value.HasValue || !Latitude.HasValue)
            {
                Latitude = value;
            }
        }
    }

    public double? Lng
    {
        get => Longitude;
        set
        {
            if (value.HasValue || !Longitude.HasValue)
            {
                Longitude = value;
            }
        }
    }
}
