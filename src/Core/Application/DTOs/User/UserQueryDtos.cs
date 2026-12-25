using System.Text.Json.Serialization;

namespace Application.DTOs;

public sealed class UserQueryParams
{
    public string? Search { get; set; }
    public string? Role { get; set; }
    public int? Page { get; set; }
    public int? PageIndex { get; set; }
    public int? PageSize { get; set; }

    [JsonIgnore]
    public int ResolvedPage => Page is > 0 ? Page.Value : (PageIndex is > 0 ? PageIndex.Value : 1);

    [JsonIgnore]
    public int ResolvedPageSize => PageSize is > 0 ? Math.Clamp(PageSize.Value, 1, 100) : 20;

    [JsonIgnore]
    public bool HasQueryParameters =>
        !string.IsNullOrWhiteSpace(Search) ||
        !string.IsNullOrWhiteSpace(Role) ||
        Page.HasValue ||
        PageIndex.HasValue ||
        PageSize.HasValue;
}

public sealed class UserListItemDto
{
    public string Id { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public bool IsAdmin { get; set; }
    public List<string> Roles { get; set; } = new();
    public List<int> RoleIds { get; set; } = new();
    public DateTime CreatedTime { get; set; }
}
