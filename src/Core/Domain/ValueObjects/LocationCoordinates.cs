namespace Domain.ValueObjects;

public sealed record LocationCoordinates
{
    public double Latitude { get; init; }
    public double Longitude { get; init; }

    public LocationCoordinates()
    {
    }

    public LocationCoordinates(double latitude, double longitude)
    {
        if (double.IsNaN(latitude) || double.IsInfinity(latitude) || latitude is < -90 or > 90)
        {
            throw new ArgumentOutOfRangeException(
                nameof(latitude),
                latitude,
                "Latitude must be a finite number between -90 and 90.");
        }

        if (double.IsNaN(longitude) || double.IsInfinity(longitude) || longitude is < -180 or > 180)
        {
            throw new ArgumentOutOfRangeException(
                nameof(longitude),
                longitude,
                "Longitude must be a finite number between -180 and 180.");
        }

        Latitude = latitude;
        Longitude = longitude;
    }

    public static LocationCoordinates? TryCreate(double? latitude, double? longitude)
    {
        if (!latitude.HasValue && !longitude.HasValue)
        {
            return null;
        }

        if (!latitude.HasValue || !longitude.HasValue)
        {
            throw new ArgumentException("Both latitude and longitude must be provided together.");
        }

        return new LocationCoordinates(latitude.Value, longitude.Value);
    }
}
