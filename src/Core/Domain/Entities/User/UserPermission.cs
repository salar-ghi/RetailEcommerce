namespace Domain.Entities;

/// <summary>
/// Persisted direct catalog permission grant (module.feature.action) attached to a User.
/// </summary>
public class UserPermission
{
    public string UserId { get; set; } = string.Empty;
    public User User { get; set; } = null!;
    public string PermissionKey { get; set; } = string.Empty;
    public DateTime GrantedAtUtc { get; set; } = DateTime.UtcNow;
    public string? GrantedBy { get; set; }
}
