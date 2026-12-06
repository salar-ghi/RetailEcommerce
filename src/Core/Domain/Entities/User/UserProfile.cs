namespace Domain.Entities;

/// <summary>
/// Self-service profile and personal preferences attached 1-to-1 to a User,
/// stored strictly separate from Role/Permission tables.
/// </summary>
public class UserProfile
{
    public string UserId { get; set; } = string.Empty;
    public User User { get; set; } = null!;

    public string? DisplayName { get; set; }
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
    public string? Description { get; set; }
    public string? PreferencesJson { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
