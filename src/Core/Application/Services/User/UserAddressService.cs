using Domain.ValueObjects;

namespace Application.Services;

// Application/Services/UserAddressService.cs
public class UserAddressService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMapper _mapper;

    public UserAddressService(IUnitOfWork unitOfWork, IMapper mapper)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
    }

    public async Task<IEnumerable<UserAddressDto>> GetAllAddressesAsync()
    {
        var addresses = await _unitOfWork.UserAddresses.GetAllAsync();
        return _mapper.Map<IEnumerable<UserAddressDto>>(addresses);
    }

    public async Task<UserAddressDto> GetAddressByIdAsync(int id)
    {
        var address = await _unitOfWork.UserAddresses.GetByIdAsync(id);
        if (address == null) throw new KeyNotFoundException($"Address with ID {id} not found.");
        return _mapper.Map<UserAddressDto>(address);
    }

    public async Task<UserAddressDto> AddAddressAsync(UserAddressDto addressDto)
    {
        var coordinates = ResolveCoordinates(addressDto);
        var address = _mapper.Map<UserAddress>(addressDto);
        ApplyNormalizedFields(address, addressDto, coordinates);

        if (address.IsPrimary && !string.IsNullOrWhiteSpace(address.UserId))
        {
            await ClearExistingPrimaryAddressesAsync(address.UserId);
        }

        await _unitOfWork.UserAddresses.AddAsync(address);
        await _unitOfWork.SaveChangesAsync();
        addressDto.Id = address.Id;
        return _mapper.Map<UserAddressDto>(address);
    }

    public async Task UpdateAddressAsync(UserAddressDto addressDto)
    {
        var address = await _unitOfWork.UserAddresses.GetByIdAsync(addressDto.Id);
        if (address == null) throw new KeyNotFoundException($"Address with ID {addressDto.Id} not found.");

        var coordinates = ResolveCoordinates(addressDto);
        var existingUserId = address.UserId;
        _mapper.Map(addressDto, address);
        if (string.IsNullOrWhiteSpace(address.UserId))
        {
            address.UserId = existingUserId;
        }
        ApplyNormalizedFields(address, addressDto, coordinates);

        if (address.IsPrimary && !string.IsNullOrWhiteSpace(address.UserId))
        {
            await ClearExistingPrimaryAddressesAsync(address.UserId, excludeAddressId: address.Id);
        }

        await _unitOfWork.UserAddresses.UpdateAsync(address);
        await _unitOfWork.SaveChangesAsync();
    }

    private static LocationCoordinates? ResolveCoordinates(UserAddressDto dto)
    {
        if (dto.Latitude.HasValue || dto.Longitude.HasValue)
        {
            return LocationCoordinates.TryCreate(dto.Latitude, dto.Longitude);
        }

        if (dto.Coordinates is not null && (dto.Coordinates.Latitude.HasValue || dto.Coordinates.Longitude.HasValue))
        {
            return LocationCoordinates.TryCreate(dto.Coordinates.Latitude, dto.Coordinates.Longitude);
        }

        return null;
    }

    private static void ApplyNormalizedFields(UserAddress entity, UserAddressDto dto, LocationCoordinates? coordinates)
    {
        entity.FullName = string.IsNullOrWhiteSpace(dto.FullName) ? null : dto.FullName.Trim();
        entity.Street = (dto.Street ?? string.Empty).Trim();
        entity.City = (dto.City ?? string.Empty).Trim();
        entity.State = (dto.State ?? string.Empty).Trim();
        entity.ZipCode = (dto.ZipCode ?? string.Empty).Trim();
        entity.Country = string.IsNullOrWhiteSpace(dto.Country) ? "Iran" : dto.Country.Trim();
        entity.Latitude = coordinates?.Latitude;
        entity.Longitude = coordinates?.Longitude;
    }

    private async Task ClearExistingPrimaryAddressesAsync(string userId, int? excludeAddressId = null)
    {
        var existingAddresses = await _unitOfWork.UserAddresses.GetAllAsync(q =>
            q.AsTracking().Where(a => a.UserId == userId && a.IsPrimary && (!excludeAddressId.HasValue || a.Id != excludeAddressId.Value)));

        foreach (var existing in existingAddresses)
        {
            existing.IsPrimary = false;
        }
    }

    public async Task DeleteAddressAsync(int id)
    {
        var address = await _unitOfWork.UserAddresses.GetByIdAsync(id);
        if (address != null)
        {
            await _unitOfWork.UserAddresses.DeleteAsync(address);
            await _unitOfWork.SaveChangesAsync();
        }
    }

    public async Task<IEnumerable<UserAddressDto>> SearchAddressesByUserIdAsync(string userId)
    {
        var addresses = await _unitOfWork.UserAddresses.GetByUserIdAsync(userId);
        return _mapper.Map<IEnumerable<UserAddressDto>>(addresses);
    }

    public async Task<IEnumerable<UserAddressDto>> SearchAddressesByCityAsync(string city)
    {
        var addresses = await _unitOfWork.UserAddresses.SearchByCityAsync(city);
        return _mapper.Map<IEnumerable<UserAddressDto>>(addresses);
    }

    public async Task<IEnumerable<UserAddressDto>> SearchAddressesByCountryAsync(string country)
    {
        var addresses = await _unitOfWork.UserAddresses.SearchByCountryAsync(country);
        return _mapper.Map<IEnumerable<UserAddressDto>>(addresses);
    }

    public async Task<IEnumerable<UserAddressDto>> SearchAddressesByPrimaryAsync(bool isPrimary)
    {
        var addresses = await _unitOfWork.UserAddresses.SearchByPrimaryAsync(isPrimary);
        return _mapper.Map<IEnumerable<UserAddressDto>>(addresses);
    }
}