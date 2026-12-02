namespace Domain.Entities;

/// <summary>
/// Persisted catalog permission grant (module.feature.action) attached to a Role.
/// </summary>
public class RolePermission
{
    public int RoleId { get; set; }
    public Role Role { get; set; } = null!;
    public string PermissionKey { get; set; } = string.Empty;
    public DateTime GrantedAtUtc { get; set; } = DateTime.UtcNow;
    public string? GrantedBy { get; set; }
}
