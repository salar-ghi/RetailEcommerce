using System.Text.Json.Serialization;

namespace Application.DTOs;

public class UserDto
{
    private List<string> _permissions = new List<string>();

    public string Id { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public bool IsAdmin { get; set; }

    public List<string> Roles { get; set; } = new List<string>();

    [JsonIgnore]
    public bool HasExplicitPermissions { get; private set; }

    public List<string> Permissions
    {
        get => _permissions;
        set
        {
            _permissions = value ?? new List<string>();
            HasExplicitPermissions = true;
        }
    }

    [JsonPropertyName("roleIds")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public List<int>? RoleIds { get; set; }

    [JsonPropertyName("directPermissions")]
    public List<string>? DirectPermissions { get; set; }
}

public class AddUserDto
{
    private List<string> _permissions = new();

    //public string Id { get; set; } = null!;

    [JsonPropertyName("firstName")]
    public string FirstName { get; set; } = null!;
    
    [JsonPropertyName("lastName")]
    public string LastName { get; set; } = null!;

    [JsonPropertyName("username")]
    public string? UserName { get; set; }

    [JsonPropertyName("email")]
    public string Email { get; set; } = null!;
    
    [JsonPropertyName("phoneNumber")]
    public string PhoneNumber { get; set; } = null!;
    
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("address")]
    public string? Address { get; set; }

    [JsonPropertyName("latitude")]
    public double? Latitude { get; set; }

    [JsonPropertyName("longitude")]
    public double? Longitude { get; set; }

    [JsonPropertyName("coordinates")]
    public LocationCoordinatesDto? Coordinates { get; set; }

    //[JsonPropertyName("roles")]
    //public List<string> Roles { get; set; } = new();

    [JsonPropertyName("roleIds")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public List<int> RoleIds { get; set; } = new();

    [JsonPropertyName("isAdmin")]
    public bool IsAdmin { get; set; }

    [JsonIgnore]
    public bool HasExplicitPermissions { get; private set; }

    [JsonPropertyName("permissions")]
    public List<string> Permissions
    {
        get => _permissions;
        set
        {
            _permissions = value ?? new();
            HasExplicitPermissions = true;
        }
    }

    [JsonPropertyName("directPermissions")]
    public List<string>? DirectPermissions { get; set; }
}