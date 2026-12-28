using System.Net.Mail;
using System.Text.RegularExpressions;
using Application.Common;
using Domain.ValueObjects;

namespace Application.Services;

public class UserService : IUserService
{
    private static readonly JsonSerializerOptions ProfileJsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly HashSet<string> JobDepartmentAllowedRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Admin", "SuperAdmin", "Manager", "BranchManager", "FinanceManager",
        "Accountant", "Warehouse", "Inventory", "Storekeeper", "Analytics", "Developer"
    };

    private static readonly HashSet<string> BranchNameAllowedRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Admin", "SuperAdmin", "Manager", "BranchManager", "FinanceManager",
        "Accountant", "Warehouse", "Inventory", "Storekeeper"
    };

    private static readonly HashSet<string> IdentityAllowedRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Admin", "SuperAdmin", "Manager"
    };

    private static readonly string[] JobDepartmentAllowedPermissionPrefixes =
    {
        "finance.", "inventory.", "dashboard.analytics.", "dashboard.behavior."
    };

    private static readonly string[] BranchNameAllowedPermissionPrefixes =
    {
        "finance.", "inventory."
    };

    private static readonly Regex NationalCodeRegex = new(@"^\d{10}$", RegexOptions.Compiled);
    private static readonly Regex SafeDataImageRegex = new(
        @"^data:image/(webp|png|jpeg|jpg|gif|avif);base64,[A-Za-z0-9+/=]+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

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

    public UserDto MapUserDto(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return _mapper.Map<UserDto>(user);
    }

    public async Task<IEnumerable<UserDto>> GetAllUsersAsync()
    {
        //var users = await _unitOfWork.Users.GetAllAsync();
        var users = await _unitOfWork.Users.GetAllWithRolesAsync();
        return _mapper.Map<IEnumerable<UserDto>>(users);
    }

    public async Task<PagedResultDto<UserListItemDto>> GetUsersPagedAsync(
        UserQueryParams query,
        CancellationToken cancellationToken = default)
    {
        query ??= new UserQueryParams();
        var page = query.ResolvedPage;
        var pageSize = query.ResolvedPageSize;

        var usersQuery = _unitOfWork.Users
            .GetAll(u => !u.IsDeleted)
            .AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Role))
        {
            var roleFilter = query.Role.Trim();
            if (int.TryParse(roleFilter, out var roleId))
            {
                usersQuery = usersQuery.Where(u =>
                    u.UserRoles.Any(ur => !ur.IsDeleted && ur.RoleId == roleId));
            }
            else
            {
                var roleLower = roleFilter.ToLower();
                usersQuery = usersQuery.Where(u =>
                    u.UserRoles.Any(ur => !ur.IsDeleted && ur.Role != null && !ur.Role.IsDeleted && ur.Role.Name.ToLower() == roleLower));
            }
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim().ToLower();
            usersQuery = usersQuery.Where(u =>
                (u.FirstName != null && u.FirstName.ToLower().Contains(search)) ||
                (u.LastName != null && u.LastName.ToLower().Contains(search)) ||
                (u.Username != null && u.Username.ToLower().Contains(search)) ||
                (u.Email != null && u.Email.ToLower().Contains(search)) ||
                (u.PhoneNumber != null && u.PhoneNumber.ToLower().Contains(search)));
        }

        var totalCount = await usersQuery.CountAsync(cancellationToken);

        var rows = await usersQuery
            .OrderByDescending(u => u.CreatedTime)
            .ThenBy(u => u.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(u => new
            {
                u.Id,
                u.FirstName,
                u.LastName,
                u.Username,
                u.Email,
                u.PhoneNumber,
                u.IsActive,
                u.IsAdmin,
                u.CreatedTime,
                Roles = u.UserRoles
                    .Where(ur => !ur.IsDeleted && ur.Role != null && !ur.Role.IsDeleted)
                    .Select(ur => new { ur.RoleId, ur.Role.Name })
                    .ToList()
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(u => new UserListItemDto
        {
            Id = u.Id,
            FirstName = u.FirstName ?? string.Empty,
            LastName = u.LastName ?? string.Empty,
            FullName = $"{u.FirstName} {u.LastName}".Trim(),
            Username = u.Username ?? string.Empty,
            Email = u.Email ?? string.Empty,
            PhoneNumber = u.PhoneNumber ?? string.Empty,
            IsActive = u.IsActive,
            IsAdmin = u.IsAdmin,
            Roles = u.Roles.Select(r => r.Name).ToList(),
            RoleIds = u.Roles.Select(r => r.RoleId).ToList(),
            CreatedTime = u.CreatedTime
        }).ToList();

        return new PagedResultDto<UserListItemDto>
        {
            Items = items,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize
        };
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

        var requestedPermissions = (!dto.HasExplicitPermissions && dto.DirectPermissions != null)
            ? dto.DirectPermissions
            : dto.Permissions;

        if (!PermissionCatalog.TryValidateAndNormalize(requestedPermissions, out var validatedPermissions, out var permError))
            return Result<string>.Failure(permError!);

        // IsAdmin alone must never grant unrestricted access; explicit catalog permissions are required.
        if (dto.IsAdmin && validatedPermissions.Count == 0)
            return Result<string>.Failure("برای کاربر مدیر حداقل یک دسترسی صریح از کاتالوگ الزامی است.");

        if (string.IsNullOrWhiteSpace(dto.PhoneNumber))
            return Result<string>.Failure("شماره همراه الزامی است.");

        var normalizedPhone = dto.PhoneNumber.Trim();
        if (await _unitOfWork.Users.IsPhoneNumberTakenAsync(normalizedPhone))
            return Result<string>.Failure("شماره همراه تکراری می باشد");

        var normalizedUsername = string.IsNullOrWhiteSpace(dto.UserName) ? normalizedPhone : dto.UserName.Trim();
        if (await _unitOfWork.Users.IsUsernameTakenAsync(normalizedUsername))
            return Result<string>.Failure("نام کاربری تکراری می باشد");

        var normalizedEmail = string.IsNullOrWhiteSpace(dto.Email) ? null : dto.Email.Trim();
        if (normalizedEmail != null)
        {
            if (!IsValidEmail(normalizedEmail))
                return Result<string>.Failure("فرمت ایمیل معتبر نیست.");
            if (await _unitOfWork.Users.IsEmailTakenAsync(normalizedEmail))
                return Result<string>.Failure("ایمیل تکراری می باشد");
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
            PhoneNumber = normalizedPhone,
            Username = normalizedUsername,
            PasswordHash = passwordHash,
            FirstName = dto.FirstName?.Trim() ?? string.Empty,
            LastName = dto.LastName?.Trim() ?? string.Empty,
            Email = normalizedEmail,
            IsActive = true,
            IsEmailConfirmed = false,
            TwoFactorEnabled = false,
            IsAdmin = dto.IsAdmin,
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty,
            CreatedBy = actorId,
            CreatedTime = now,
            ModifiedBy = actorId,
            ModifiedTime = now,
        };

        if (!string.IsNullOrWhiteSpace(dto.Description))
        {
            user.Profile = new UserProfile
            {
                UserId = user.Id,
                Description = dto.Description.Trim(),
                UpdatedAtUtc = now
            };
        }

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

        return Result<string>.Success(user.Id);
    }

    public async Task<UserDto> UpdateUserAsync(UserDto userDto)
    {
        ArgumentNullException.ThrowIfNull(userDto);

        var user = await _unitOfWork.Users.GetByIdWithPermissionsAsync(userDto.Id, track: true);
        if (user == null) throw new KeyNotFoundException($"User with ID {userDto.Id} not found.");

        var actorId = _currentUserService.UserId ?? string.Empty;

        if (string.IsNullOrWhiteSpace(userDto.PhoneNumber))
            throw new ArgumentException("Phone number is required.", nameof(userDto));

        var normalizedPhone = userDto.PhoneNumber.Trim();
        if (!string.Equals(normalizedPhone, user.PhoneNumber, StringComparison.Ordinal) &&
            await _unitOfWork.Users.IsPhoneNumberTakenAsync(normalizedPhone, user.Id))
        {
            throw new ArgumentException("Phone number is already in use.", nameof(userDto));
        }

        var normalizedUsername = string.IsNullOrWhiteSpace(userDto.Username)
            ? user.Username
            : userDto.Username.Trim();

        if (!string.Equals(normalizedUsername, user.Username, StringComparison.OrdinalIgnoreCase) &&
            await _unitOfWork.Users.IsUsernameTakenAsync(normalizedUsername, user.Id))
        {
            throw new ArgumentException("Username is already in use.", nameof(userDto));
        }

        var normalizedEmail = string.IsNullOrWhiteSpace(userDto.Email) ? null : userDto.Email.Trim();
        if (normalizedEmail != null)
        {
            if (!IsValidEmail(normalizedEmail))
                throw new ArgumentException("Email address format is invalid.", nameof(userDto));

            if (!string.Equals(normalizedEmail, user.Email, StringComparison.OrdinalIgnoreCase) &&
                await _unitOfWork.Users.IsEmailTakenAsync(normalizedEmail, user.Id))
            {
                throw new ArgumentException("Email address is already in use.", nameof(userDto));
            }
        }

        var requestedDirect = userDto.DirectPermissions ?? (userDto.HasExplicitPermissions ? userDto.Permissions : null);
        List<string>? validatedDirect = null;
        if (requestedDirect != null)
        {
            validatedDirect = PermissionCatalog.ValidateAndNormalize(requestedDirect);
        }

        List<Role>? validatedRoles = null;
        if (userDto.RoleIds != null)
        {
            var distinctRoleIds = userDto.RoleIds.Distinct().ToList();
            validatedRoles = distinctRoleIds.Count > 0
                ? (await _unitOfWork.Roles.GetByIdsWithPermissionsAsync(distinctRoleIds)).ToList()
                : new List<Role>();

            if (validatedRoles.Count != distinctRoleIds.Count)
                throw new ArgumentException("One or more selected roles do not exist.", nameof(userDto));
        }

        if (userDto.IsAdmin)
        {
            var resultingDirect = validatedDirect
                ?? user.UserPermissions.Select(p => p.PermissionKey).ToList();
            var resultingRolePerms = validatedRoles != null
                ? validatedRoles.SelectMany(r => r.RolePermissions.Select(rp => rp.PermissionKey)).ToList()
                : user.UserRoles
                    .Where(ur => !ur.IsDeleted && ur.Role != null && !ur.Role.IsDeleted)
                    .SelectMany(ur => ur.Role.RolePermissions.Select(rp => rp.PermissionKey))
                    .ToList();

            if (!resultingDirect.Concat(resultingRolePerms).Any(PermissionCatalog.IsValid))
                throw new ArgumentException("An administrator account requires at least one explicit permission grant.", nameof(userDto));
        }

        user.FirstName = userDto.FirstName?.Trim() ?? string.Empty;
        user.LastName = userDto.LastName?.Trim() ?? string.Empty;
        user.Email = normalizedEmail;
        user.PhoneNumber = normalizedPhone;
        user.Username = normalizedUsername;
        user.IsAdmin = userDto.IsAdmin;
        user.ModifiedBy = actorId;
        user.ModifiedTime = DateTime.UtcNow;

        if (validatedDirect != null)
            await _unitOfWork.Users.ReplaceUserPermissionsAsync(user.Id, validatedDirect, actorId);

        if (userDto.RoleIds != null)
            await _unitOfWork.Users.ReplaceUserRolesAsync(user.Id, userDto.RoleIds.Distinct(), actorId);

        await _unitOfWork.SaveChangesAsync();

        var reloaded = await _unitOfWork.Users.GetByIdWithPermissionsAsync(user.Id);
        return _mapper.Map<UserDto>(reloaded!);
    }

    public async Task<UserProfileDto> GetProfileAsync(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new KeyNotFoundException("Authenticated user ID is missing.");

        var user = await _unitOfWork.Users.GetByIdWithProfileAsync(userId.Trim(), track: false);
        if (user == null || user.IsDeleted || !user.IsActive)
            throw new KeyNotFoundException("Authenticated user account was not found or is inactive.");

        return MapProfileDto(user);
    }

    public async Task<UserProfileDto> UpdateProfileAsync(string userId, UpdateUserProfileDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        if (string.IsNullOrWhiteSpace(userId))
            throw new KeyNotFoundException("Authenticated user ID is missing.");

        var user = await _unitOfWork.Users.GetByIdWithProfileAsync(userId.Trim(), track: true);
        if (user == null || user.IsDeleted || !user.IsActive)
            throw new KeyNotFoundException("Authenticated user account was not found or is inactive.");

        var roles = user.UserRoles
            .Where(ur => !ur.IsDeleted && ur.Role != null && !ur.Role.IsDeleted && !string.IsNullOrWhiteSpace(ur.Role.Name))
            .Select(ur => ur.Role.Name.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var effectivePermissions = PermissionCatalog.ResolveEffectivePermissions(user);

        var canEditJobDepartment =
            HasAnyRole(roles, JobDepartmentAllowedRoles) ||
            HasAnyPermissionPrefix(effectivePermissions, JobDepartmentAllowedPermissionPrefixes) ||
            PermissionCatalog.HasPermission(effectivePermissions, PermissionCatalog.UsersUpdate);

        var canEditBranchName =
            HasAnyRole(roles, BranchNameAllowedRoles) ||
            HasAnyPermissionPrefix(effectivePermissions, BranchNameAllowedPermissionPrefixes) ||
            PermissionCatalog.HasPermission(effectivePermissions, PermissionCatalog.UsersUpdate);

        var canEditIdentityFields =
            HasAnyRole(roles, IdentityAllowedRoles) ||
            PermissionCatalog.HasPermission(effectivePermissions, PermissionCatalog.UsersUpdate);

        var forbiddenFields = new List<string>();
        if (!canEditJobDepartment)
        {
            if (IsFieldModified(dto.JobTitle, user.Profile?.JobTitle))
                forbiddenFields.Add("jobTitle");
            if (IsFieldModified(dto.Department, user.Profile?.Department))
                forbiddenFields.Add("department");
        }

        if (!canEditBranchName && IsFieldModified(dto.BranchName, user.Profile?.BranchName))
            forbiddenFields.Add("branchName");

        if (!canEditIdentityFields)
        {
            if (IsFieldModified(dto.Username, user.Username))
                forbiddenFields.Add("username");
            if (IsFieldModified(dto.PhoneNumber, user.PhoneNumber))
                forbiddenFields.Add("phoneNumber");
            if (IsFieldModified(dto.EmployeeCode, user.Profile?.EmployeeCode))
                forbiddenFields.Add("employeeCode");
        }

        if (forbiddenFields.Count > 0)
        {
            throw new UnauthorizedAccessException(
                $"You do not have permission to modify restricted profile field(s): {string.Join(", ", forbiddenFields)}.");
        }

        ValidateProfilePayload(dto);

        if (dto.Username != null)
        {
            var nextUsername = dto.Username.Trim();
            if (string.IsNullOrEmpty(nextUsername))
                throw new ArgumentException("نام کاربری نمی‌تواند خالی باشد.");

            if (!string.Equals(nextUsername, user.Username, StringComparison.OrdinalIgnoreCase) &&
                await _unitOfWork.Users.IsUsernameTakenAsync(nextUsername, user.Id))
            {
                throw new ArgumentException("این نام کاربری قبلاً ثبت شده است.");
            }

            user.Username = nextUsername;
        }

        if (dto.PhoneNumber != null)
        {
            var nextPhone = dto.PhoneNumber.Trim();
            if (string.IsNullOrEmpty(nextPhone))
                throw new ArgumentException("شماره همراه نمی‌تواند خالی باشد.");

            if (!string.Equals(nextPhone, user.PhoneNumber, StringComparison.Ordinal) &&
                await _unitOfWork.Users.IsPhoneNumberTakenAsync(nextPhone, user.Id))
            {
                throw new ArgumentException("این شماره همراه قبلاً ثبت شده است.");
            }

            user.PhoneNumber = nextPhone;
        }

        if (dto.Email != null)
        {
            var nextEmail = string.IsNullOrWhiteSpace(dto.Email) ? null : dto.Email.Trim();
            if (nextEmail != null &&
                !string.Equals(nextEmail, user.Email, StringComparison.OrdinalIgnoreCase) &&
                await _unitOfWork.Users.IsEmailTakenAsync(nextEmail, user.Id))
            {
                throw new ArgumentException("این ایمیل قبلاً ثبت شده است.");
            }

            user.Email = nextEmail;
        }

        if (dto.FirstName != null)
            user.FirstName = dto.FirstName.Trim();

        if (dto.LastName != null)
            user.LastName = dto.LastName.Trim();

        var now = DateTime.UtcNow;
        var profile = user.Profile;
        if (profile == null)
        {
            profile = new UserProfile
            {
                UserId = user.Id,
                UpdatedAtUtc = now
            };
            user.Profile = profile;
            await _unitOfWork.Users.AddProfileAsync(profile);
        }

        if (dto.DisplayName != null)
            profile.DisplayName = NormalizeOptional(dto.DisplayName);
        if (dto.Description != null)
            profile.Description = NormalizeOptional(dto.Description);
        if (dto.JobTitle != null && canEditJobDepartment)
            profile.JobTitle = NormalizeOptional(dto.JobTitle);
        if (dto.Department != null && canEditJobDepartment)
            profile.Department = NormalizeOptional(dto.Department);
        if (dto.BranchName != null && canEditBranchName)
            profile.BranchName = NormalizeOptional(dto.BranchName);
        if (dto.EmployeeCode != null && canEditIdentityFields)
            profile.EmployeeCode = NormalizeOptional(dto.EmployeeCode);
        if (dto.NationalCode != null)
            profile.NationalCode = NormalizeOptional(dto.NationalCode);
        if (dto.BirthDate != null)
            profile.BirthDate = NormalizeOptional(dto.BirthDate);
        if (dto.City != null)
            profile.City = NormalizeOptional(dto.City);
        if (dto.Address != null)
            profile.Address = NormalizeOptional(dto.Address);
        if (dto.EmergencyContact != null)
            profile.EmergencyContact = NormalizeOptional(dto.EmergencyContact);
        if (dto.Website != null)
            profile.Website = NormalizeOptional(dto.Website);
        if (dto.AvatarUrl != null)
        {
            var normalizedAvatar = NormalizeOptional(dto.AvatarUrl);
            profile.AvatarUrl = normalizedAvatar;
            if (normalizedAvatar == null || normalizedAvatar.Length <= 5000)
                user.ProfilePictureUrl = normalizedAvatar ?? string.Empty;
        }
        if (dto.Preferences != null)
        {
            var normalizedPrefs = NormalizePreferences(dto.Preferences);
            profile.PreferencesJson = JsonSerializer.Serialize(normalizedPrefs, ProfileJsonOptions);
        }

        profile.UpdatedAtUtc = now;
        user.ModifiedBy = user.Id;
        user.ModifiedTime = now;

        await _unitOfWork.SaveChangesAsync();

        var reloaded = await _unitOfWork.Users.GetByIdWithProfileAsync(user.Id, track: false);
        return MapProfileDto(reloaded!);
    }

    public async Task<Result<string>> ChangePasswordAsync(string userId, ChangePasswordDto dto)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return Result<string>.Failure("کاربر احراز هویت نشده است.");

        if (dto == null || string.IsNullOrEmpty(dto.CurrentPassword))
            return Result<string>.Failure("رمز عبور فعلی الزامی است.");

        if (string.IsNullOrWhiteSpace(dto.NewPassword) || dto.NewPassword.Length < 6)
            return Result<string>.Failure("رمز عبور جدید باید حداقل ۶ کاراکتر باشد.");

        var user = await _unitOfWork.Users.GetByIdWithPermissionsAsync(userId.Trim(), track: true);
        if (user == null || user.IsDeleted || !user.IsActive)
            return Result<string>.Failure("حساب کاربری یافت نشد یا غیرفعال است.");

        bool currentValid;
        try
        {
            currentValid = !string.IsNullOrEmpty(user.PasswordHash) &&
                           _passwordHasher.VerifyPassword(dto.CurrentPassword, user.PasswordHash);
        }
        catch
        {
            currentValid = false;
        }

        if (!currentValid)
            return Result<string>.Failure("رمز عبور فعلی نادرست است.");

        user.PasswordHash = _passwordHasher.HashPassword(dto.NewPassword);
        user.ModifiedBy = user.Id;
        user.ModifiedTime = DateTime.UtcNow;

        await _unitOfWork.SaveChangesAsync();
        return Result<string>.Success("رمز عبور با موفقیت تغییر یافت");
    }

    private UserProfileDto MapProfileDto(User user)
    {
        var profile = user.Profile;
        var roles = user.UserRoles
            .Where(ur => !ur.IsDeleted && ur.Role != null && !ur.Role.IsDeleted && !string.IsNullOrWhiteSpace(ur.Role.Name))
            .Select(ur => ur.Role.Name.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return new UserProfileDto
        {
            Id = user.Id,
            Username = user.Username ?? string.Empty,
            FirstName = user.FirstName ?? string.Empty,
            LastName = user.LastName ?? string.Empty,
            DisplayName = profile?.DisplayName ?? string.Empty,
            Email = user.Email ?? string.Empty,
            PhoneNumber = user.PhoneNumber ?? string.Empty,
            Description = profile?.Description ?? string.Empty,
            JobTitle = profile?.JobTitle ?? string.Empty,
            Department = profile?.Department ?? string.Empty,
            BranchName = profile?.BranchName ?? string.Empty,
            EmployeeCode = profile?.EmployeeCode ?? string.Empty,
            NationalCode = profile?.NationalCode ?? string.Empty,
            BirthDate = !string.IsNullOrWhiteSpace(profile?.BirthDate)
                ? profile!.BirthDate!
                : user.DateOfBirth?.ToString("yyyy-MM-dd") ?? string.Empty,
            City = profile?.City ?? string.Empty,
            Address = profile?.Address ?? string.Empty,
            EmergencyContact = profile?.EmergencyContact ?? string.Empty,
            Website = profile?.Website ?? string.Empty,
            AvatarUrl = !string.IsNullOrWhiteSpace(profile?.AvatarUrl)
                ? profile!.AvatarUrl!
                : user.ProfilePictureUrl ?? string.Empty,
            Roles = roles,
            Permissions = PermissionCatalog.ResolveEffectivePermissions(user),
            IsAdmin = user.IsAdmin,
            Preferences = DeserializePreferences(profile?.PreferencesJson)
        };
    }

    private static UserPreferencesDto DeserializePreferences(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new UserPreferencesDto();

        try
        {
            var parsed = JsonSerializer.Deserialize<UserPreferencesDto>(json, ProfileJsonOptions);
            return parsed != null ? NormalizePreferences(parsed) : new UserPreferencesDto();
        }
        catch
        {
            return new UserPreferencesDto();
        }
    }

    private static UserPreferencesDto NormalizePreferences(UserPreferencesDto prefs)
    {
        if (prefs.ItemsPerPage < 1 || prefs.ItemsPerPage > 200)
            throw new ArgumentException("تعداد آیتم در هر صفحه باید بین ۱ تا ۲۰۰ باشد.");

        return new UserPreferencesDto
        {
            PreferredLandingPage = string.IsNullOrWhiteSpace(prefs.PreferredLandingPage) ? "/" : prefs.PreferredLandingPage.Trim(),
            ItemsPerPage = prefs.ItemsPerPage,
            CompactMode = prefs.CompactMode,
            EmailNotifications = prefs.EmailNotifications,
            SmsNotifications = prefs.SmsNotifications,
            DesktopNotifications = prefs.DesktopNotifications,
            DefaultAnalyticsRange = string.IsNullOrWhiteSpace(prefs.DefaultAnalyticsRange) ? "7d" : prefs.DefaultAnalyticsRange.Trim(),
            DefaultBranchName = prefs.DefaultBranchName?.Trim() ?? string.Empty,
            DefaultWarehouseName = prefs.DefaultWarehouseName?.Trim() ?? string.Empty
        };
    }

    private static void ValidateProfilePayload(UpdateUserProfileDto dto)
    {
        ValidateMaxLength(dto.FirstName, 50, "firstName");
        ValidateMaxLength(dto.LastName, 50, "lastName");
        ValidateMaxLength(dto.DisplayName, 120, "displayName");
        ValidateMaxLength(dto.Username, 50, "username");
        ValidateMaxLength(dto.Email, 100, "email");
        ValidateMaxLength(dto.PhoneNumber, 50, "phoneNumber");
        ValidateMaxLength(dto.Description, 1000, "description");
        ValidateMaxLength(dto.JobTitle, 120, "jobTitle");
        ValidateMaxLength(dto.Department, 120, "department");
        ValidateMaxLength(dto.BranchName, 120, "branchName");
        ValidateMaxLength(dto.EmployeeCode, 40, "employeeCode");
        ValidateMaxLength(dto.NationalCode, 10, "nationalCode");
        ValidateMaxLength(dto.BirthDate, 30, "birthDate");
        ValidateMaxLength(dto.City, 80, "city");
        ValidateMaxLength(dto.Address, 400, "address");
        ValidateMaxLength(dto.EmergencyContact, 30, "emergencyContact");
        ValidateMaxLength(dto.Website, 250, "website");

        if (!string.IsNullOrWhiteSpace(dto.Email) && !IsValidEmail(dto.Email.Trim()))
            throw new ArgumentException("فرمت ایمیل معتبر نیست.");

        if (!string.IsNullOrWhiteSpace(dto.NationalCode) && !NationalCodeRegex.IsMatch(dto.NationalCode.Trim()))
            throw new ArgumentException("کد ملی باید دقیقاً ۱۰ رقم باشد.");

        if (!string.IsNullOrWhiteSpace(dto.Website))
        {
            var website = dto.Website.Trim();
            if (!Uri.TryCreate(website, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException("آدرس وب‌سایت باید با http:// یا https:// شروع شود.");
            }
        }

        if (!string.IsNullOrWhiteSpace(dto.AvatarUrl))
        {
            var avatar = dto.AvatarUrl.Trim();
            var isSafeHttpUrl = Uri.TryCreate(avatar, UriKind.Absolute, out var avatarUri) &&
                                (avatarUri.Scheme == Uri.UriSchemeHttp || avatarUri.Scheme == Uri.UriSchemeHttps);
            var isSafeRelative = avatar.StartsWith("/", StringComparison.Ordinal) ||
                                 avatar.StartsWith("images/", StringComparison.OrdinalIgnoreCase);
            var isSafeDataImage = SafeDataImageRegex.IsMatch(avatar);

            if (!isSafeHttpUrl && !isSafeRelative && !isSafeDataImage)
                throw new ArgumentException("فرمت تصویر پروفایل معتبر نیست.");
        }

        if (dto.Preferences != null && (dto.Preferences.ItemsPerPage < 1 || dto.Preferences.ItemsPerPage > 200))
            throw new ArgumentException("تعداد آیتم در هر صفحه باید بین ۱ تا ۲۰۰ باشد.");
    }

    private static void ValidateMaxLength(string? value, int maxLength, string fieldName)
    {
        if (value != null && value.Trim().Length > maxLength)
            throw new ArgumentException($"طول فیلد '{fieldName}' نباید بیشتر از {maxLength} کاراکتر باشد.");
    }

    private static string? NormalizeOptional(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return value.Trim();
    }

    private static bool IsFieldModified(string? incoming, string? current)
    {
        if (incoming == null)
            return false;

        return !string.Equals(incoming.Trim(), (current ?? string.Empty).Trim(), StringComparison.Ordinal);
    }

    private static bool HasAnyRole(HashSet<string> userRoles, HashSet<string> allowedRoles) =>
        userRoles.Any(allowedRoles.Contains);

    private static bool HasAnyPermissionPrefix(IEnumerable<string> permissions, string[] prefixes) =>
        permissions.Any(p => prefixes.Any(prefix => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));

    private static bool IsValidEmail(string email)
    {
        try
        {
            var addr = new MailAddress(email);
            return string.Equals(addr.Address, email, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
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

    public async Task<string?> FindUserIdByPhoneNumberAsync(string phoneNumber)
    {
        if (string.IsNullOrWhiteSpace(phoneNumber))
            return null;

        var user = await _unitOfWork.Users.GetByAsync(u => u.PhoneNumber == phoneNumber.Trim());
        return user?.Id;
    }

    public async Task<AuthResult> AuthenticateAsync(LoginDto dto)
    {
        var identifier = !string.IsNullOrWhiteSpace(dto?.PhoneNumber)
            ? dto!.PhoneNumber
            : !string.IsNullOrWhiteSpace(dto?.Username)
                ? dto!.Username
                : dto?.Identifier;

        if (dto == null || string.IsNullOrWhiteSpace(identifier) || string.IsNullOrEmpty(dto.Password))
        {
            return AuthResult.Failure("Invalid credentials");
        }

        var user = await _unitOfWork.Users.GetByPhonenumberWithRolesAsync(identifier);
        if (user == null || user.IsDeleted || !user.IsActive ||
            string.IsNullOrEmpty(user.PasswordHash) ||
            !_passwordHasher.VerifyPassword(dto.Password, user.PasswordHash))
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