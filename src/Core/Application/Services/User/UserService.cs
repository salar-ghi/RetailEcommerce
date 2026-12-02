using Application.Common;
using Domain.ValueObjects;

namespace Application.Services;

public class UserService : IUserService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IJwtTokenGenerator _jwtTokenGenerator;
    private readonly ICurrentUserService _currentUserService;
    private readonly JwtSettings _jwtSettings;
    private readonly IMapper _mapper;

    public UserService(IUnitOfWork unitOfWork, IMapper mapper,
        IPasswordHasher passwordHasher, ICurrentUserService currentUserService,
        IJwtTokenGenerator jwtTokenGenerator, IOptions<JwtSettings> jwtSettings)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
        _passwordHasher = passwordHasher;
        _jwtTokenGenerator = jwtTokenGenerator;
        _currentUserService = currentUserService ?? throw new ArgumentNullException(nameof(currentUserService));
        _jwtSettings = jwtSettings?.Value ?? throw new ArgumentNullException(nameof(jwtSettings));
    }

    public async Task<IEnumerable<UserDto>> GetAllUsersAsync()
    {
        //var users = await _unitOfWork.Users.GetAllAsync();
        var users = await _unitOfWork.Users.GetAllWithRolesAsync();
        return _mapper.Map<IEnumerable<UserDto>>(users);
    }

    public async Task<UserDto> GetUserByIdAsync(string id)
    {
        var user = await _unitOfWork.Users.GetByIdWithPermissionsAsync(id);
        if (user == null) throw new KeyNotFoundException($"User with ID {id} not found.");
        return _mapper.Map<UserDto>(user);
    }

    public async Task<(bool Found, IReadOnlyList<string> Permissions)> TryGetEffectivePermissionsAsync(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return (false, Array.Empty<string>());

        var user = await _unitOfWork.Users.GetByIdWithPermissionsAsync(userId.Trim());
        if (user == null || user.IsDeleted || !user.IsActive)
            return (false, Array.Empty<string>());

        return (true, PermissionCatalog.ResolveEffectivePermissions(user));
    }

    public async Task<IReadOnlyList<string>> GetRolePermissionsUnionAsync(IEnumerable<int> roleIds)
    {
        var roles = await _unitOfWork.Roles.GetByIdsWithPermissionsAsync(roleIds);
        return roles
            .Where(r => !r.IsDeleted && r.RolePermissions != null)
            .SelectMany(r => r.RolePermissions)
            .Select(rp => rp.PermissionKey)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<UserDto> UpdateUserPermissionsAsync(string userId, IEnumerable<string> permissions)
    {
        var user = await _unitOfWork.Users.GetByIdWithPermissionsAsync(userId, track: true);
        if (user == null) throw new KeyNotFoundException($"User with ID {userId} not found.");

        var validated = PermissionCatalog.ValidateAndNormalize(permissions);
        if (user.IsAdmin && validated.Count == 0)
            throw new ArgumentException("An administrator account requires at least one explicit permission grant.", nameof(permissions));

        await _unitOfWork.Users.ReplaceUserPermissionsAsync(user.Id, validated, _currentUserService.UserId);
        user.ModifiedBy = _currentUserService.UserId ?? string.Empty;
        user.ModifiedTime = DateTime.UtcNow;

        await _unitOfWork.SaveChangesAsync();

        var reloaded = await _unitOfWork.Users.GetByIdWithPermissionsAsync(userId);
        return _mapper.Map<UserDto>(reloaded!);
    }

    public async Task<Result<string>> AddUserAsync(AddUserDto dto)
    {
        if (dto == null)
            return Result<string>.Failure("اطلاعات کاربر الزامی است.");

        if (!PermissionCatalog.TryValidateAndNormalize(dto.Permissions, out var validatedPermissions, out var permError))
            return Result<string>.Failure(permError!);

        // IsAdmin alone must never grant unrestricted access; explicit catalog permissions are required.
        if (dto.IsAdmin && validatedPermissions.Count == 0)
            return Result<string>.Failure("برای کاربر مدیر حداقل یک دسترسی صریح از کاتالوگ الزامی است.");

        var existingUser = await _unitOfWork.Users.GetByAsync(u => u.PhoneNumber == dto.PhoneNumber);
        if (existingUser != null)
        {
            return Result<string>.Failure("شماره همراه تکراری می باشد");
        }

        var distinctRoleIds = (dto.RoleIds ?? new List<int>()).Distinct().ToList();
        var roles = distinctRoleIds.Count > 0
            ? (await _unitOfWork.Roles.GetByIdsWithPermissionsAsync(distinctRoleIds)).ToList()
            : new List<Role>();

        if (roles.Count != distinctRoleIds.Count)
            return Result<string>.Failure("یک یا چند نقش انتخاب‌شده یافت نشد.");

        var password = "12345678*";
        var passwordHash = _passwordHasher.HashPassword(password);
        var now = DateTime.UtcNow;
        var actorId = _currentUserService.UserId ?? string.Empty;

        var user = new User
        {
            Id = Guid.NewGuid().ToString(),
            PhoneNumber = dto.PhoneNumber,
            Username = string.IsNullOrWhiteSpace(dto.UserName) ? dto.PhoneNumber : dto.UserName.Trim(),
            PasswordHash = passwordHash,
            FirstName = dto.FirstName,
            LastName = dto.LastName,
            Email = dto.Email,
            IsActive = true,
            IsEmailConfirmed = false,
            TwoFactorEnabled = false,
            IsAdmin = dto.IsAdmin,
            CreatedBy = actorId,
            CreatedTime = now,
            ModifiedBy = actorId,
            ModifiedTime = now,
        };

        foreach (var role in roles)
        {
            user.UserRoles.Add(new UserRole
            {
                UserId = user.Id,
                RoleId = role.Id,
                CreatedBy = actorId,
                ModifiedBy = actorId,
                CreatedTime = now,
                ModifiedTime = now,
            });
        }

        foreach (var permissionKey in validatedPermissions)
        {
            user.UserPermissions.Add(new UserPermission
            {
                UserId = user.Id,
                PermissionKey = permissionKey,
                GrantedAtUtc = now,
                GrantedBy = actorId
            });
        }
        var addressCoordinates = dto.Latitude.HasValue || dto.Longitude.HasValue
            ? LocationCoordinates.TryCreate(dto.Latitude, dto.Longitude)
            : dto.Coordinates is not null && (dto.Coordinates.Latitude.HasValue || dto.Coordinates.Longitude.HasValue)
                ? LocationCoordinates.TryCreate(dto.Coordinates.Latitude, dto.Coordinates.Longitude)
                : null;

        if (!string.IsNullOrWhiteSpace(dto.Address) || addressCoordinates is not null)
        {
            user.Addresses.Add(new UserAddress
            {
                UserId = user.Id,
                FullName = $"{dto.FirstName} {dto.LastName}".Trim(),
                Street = dto.Address?.Trim() ?? string.Empty,
                City = string.Empty,
                State = string.Empty,
                ZipCode = string.Empty,
                Country = "Iran",
                Latitude = addressCoordinates?.Latitude,
                Longitude = addressCoordinates?.Longitude,
                IsPrimary = true,
                CreatedBy = _currentUserService.UserId,
                ModifiedBy = _currentUserService.UserId,
                CreatedTime = DateTime.Now,
                ModifiedTime = DateTime.Now,
            });
        }

        await _unitOfWork.Users.AddAsync(user);
        await _unitOfWork.SaveChangesAsync();

        //var userId = user.Id;
        return Result<string>.Success("کاربر مورد نظر با موفقیت ثبت گردید.");
    }

    public async Task UpdateUserAsync(UserDto userDto)
    {
        var user = await _unitOfWork.Users.GetByIdWithPermissionsAsync(userDto.Id, track: true);
        if (user == null) throw new KeyNotFoundException($"User with ID {userDto.Id} not found.");

        var actorId = _currentUserService.UserId ?? string.Empty;

        user.FirstName = userDto.FirstName;
        user.LastName = userDto.LastName;
        user.Email = userDto.Email;
        user.PhoneNumber = userDto.PhoneNumber;
        if (!string.IsNullOrWhiteSpace(userDto.Username))
            user.Username = userDto.Username.Trim();
        user.IsAdmin = userDto.IsAdmin;
        user.ModifiedBy = actorId;
        user.ModifiedTime = DateTime.UtcNow;

        if (userDto.DirectPermissions != null)
        {
            var validated = PermissionCatalog.ValidateAndNormalize(userDto.DirectPermissions);
            if (userDto.IsAdmin && validated.Count == 0)
                throw new ArgumentException("An administrator account requires at least one explicit permission grant.", nameof(userDto));

            await _unitOfWork.Users.ReplaceUserPermissionsAsync(user.Id, validated, actorId);
        }

        if (userDto.RoleIds != null)
        {
            await _unitOfWork.Users.ReplaceUserRolesAsync(user.Id, userDto.RoleIds, actorId);
        }

        await _unitOfWork.SaveChangesAsync();
    }

    public async Task DeleteUserAsync(string id)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(id);
        if (user != null)
        {
            await _unitOfWork.Users.DeleteAsync(user);
            await _unitOfWork.SaveChangesAsync();
        }
    }

    public async Task<IEnumerable<UserDto>> SearchUsersByUsernameAsync(string username)
    {
        var users = await _unitOfWork.Users.SearchByUsernameAsync(username);
        return _mapper.Map<IEnumerable<UserDto>>(users);
    }

    public async Task<IEnumerable<UserDto>> SearchUsersByEmailAsync(string email)
    {
        var users = await _unitOfWork.Users.SearchByEmailAsync(email);
        return _mapper.Map<IEnumerable<UserDto>>(users);
    }

    public async Task<Result<string>> RegisterAsync(SignupDto dto)
    {
        var existingUser = await _unitOfWork.Users.GetByAsync(u => u.PhoneNumber == dto.PhoneNumber);
        if (existingUser != null)
        {
            return Result<string>.Failure("شماره همراه تکراری می باشد");
        }
        var passwordHash = _passwordHasher.HashPassword(dto.Password);
        var user = new User
        {
            Id = Guid.NewGuid().ToString(),
            PhoneNumber = dto.PhoneNumber,
            PasswordHash = passwordHash,
            IsActive = true,
            IsEmailConfirmed = false,
            TwoFactorEnabled = false,
            Username = dto.Username,
        };

        var role = await _unitOfWork.Roles.SearchByNameAsync("Customer");
        var customerRole = role.FirstOrDefault();
        if (customerRole != null)
        {
            user.UserRoles.Add(new UserRole
            {
                UserId = user.Id,
                RoleId = customerRole.Id,
            });
        }

        await _unitOfWork.Users.AddAsync(user);
        await _unitOfWork.SaveChangesAsync();
        return Result<string>.Success("ثبت نام با موفقیت انجام شد");
    }

    public async Task<AuthResult> AuthenticateAsync(LoginDto dto)
    {
        var user = await _unitOfWork.Users.GetByPhonenumberWithRolesAsync(dto.PhoneNumber);
        if (user == null || user.IsDeleted || !user.IsActive || !_passwordHasher.VerifyPassword(dto.Password, user.PasswordHash))
        {
            return AuthResult.Failure("Invalid credentials");
        }
        var jwtToken = _jwtTokenGenerator.GenerateJwtToken(user);
        var refreshToken = GenerateRandomRefreshToken();

        user.RefreshToken = refreshToken;
        user.RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(_jwtSettings.RefreshTokenExpirationDays);
        user.LastLoginTime = DateTime.UtcNow;

        await _unitOfWork.SaveChangesAsync();

        var userDto = _mapper.Map<UserDto>(user);

        return AuthResult.Success(jwtToken, refreshToken, userDto);
    }

    public async Task<User> ValidateRefreshTokenAsync(string refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            return null;

        var user = await _unitOfWork.Users.GetByRefreshTokenAsync(refreshToken.Trim());
        if (user == null || user.IsDeleted || !user.IsActive || user.RefreshTokenExpiryTime <= DateTime.UtcNow)
        {
            return null;
        }
        return user;
    }

    public async Task RevokeRefreshTokenAsync(string refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            return;

        var user = await _unitOfWork.Users.GetByRefreshTokenAsync(refreshToken.Trim());
        if (user == null)
            return;

        user.RefreshToken = string.Empty;
        user.RefreshTokenExpiryTime = null;
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<string> GenerateRefreshTokenAsync(User user)
    {
        user.RefreshToken = GenerateRandomRefreshToken();
        user.RefreshTokenExpiryTime = DateTime.UtcNow.AddDays(_jwtSettings.RefreshTokenExpirationDays);
        await _unitOfWork.SaveChangesAsync();
        return user.RefreshToken;
    }

    private string GenerateRandomRefreshToken()
    {
        var randomNumber = new byte[32];
        using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
        {
            rng.GetBytes(randomNumber);
            return Convert.ToBase64String(randomNumber);
        }
    }
}