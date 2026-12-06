namespace Application.DTOs;

public class UserPreferencesDto
{
    public string PreferredLandingPage { get; set; } = "/";
    public int ItemsPerPage { get; set; } = 10;
    public bool CompactMode { get; set; }
    public bool EmailNotifications { get; set; } = true;
    public bool SmsNotifications { get; set; }
    public bool DesktopNotifications { get; set; } = true;
    public string DefaultAnalyticsRange { get; set; } = "7d";
    public string DefaultBranchName { get; set; } = string.Empty;
    public string DefaultWarehouseName { get; set; } = string.Empty;
}

public class UserProfileDto
{
    public string Id { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string JobTitle { get; set; } = string.Empty;
    public string Department { get; set; } = string.Empty;
    public string BranchName { get; set; } = string.Empty;
    public string EmployeeCode { get; set; } = string.Empty;
    public string NationalCode { get; set; } = string.Empty;
    public string BirthDate { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string EmergencyContact { get; set; } = string.Empty;
    public string Website { get; set; } = string.Empty;
    public string AvatarUrl { get; set; } = string.Empty;
    public List<string> Roles { get; set; } = new();
    public List<string> Permissions { get; set; } = new();
    public bool IsAdmin { get; set; }
    public UserPreferencesDto Preferences { get; set; } = new();
}

/// <summary>
/// Self-service profile update payload. Intentionally omits roles, roleIds,
/// isAdmin, and permissions so privilege fields can never be modified here.
/// </summary>
public class UpdateUserProfileDto
{
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? DisplayName { get; set; }
    public string? Username { get; set; }
    public string? Email { get; set; }
    public string? PhoneNumber { get; set; }
    public string? Description { get; set; }
    public string? JobTitle { get; set; }
    public string? Department { get; set; }
    public string? BranchName { get; set; }
    public string? EmployeeCode { get; set; }
    public string? NationalCode { get; set; }
    public string? BirthDate { get; set; }
    public string? City { get; set; }
    public string? Address { get; set; }
    public string? EmergencyContact { get; set; }
    public string? Website { get; set; }
    public string? AvatarUrl { get; set; }
    public UserPreferencesDto? Preferences { get; set; }
}
