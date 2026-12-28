namespace Application.Helper;

public class JwtTokenGenerator : IJwtTokenGenerator
{
    private readonly JwtSettings _jwtSettings;
    public JwtTokenGenerator(IOptions<JwtSettings> settings)
    {
        _jwtSettings = settings.Value ?? throw new ArgumentNullException(nameof(settings));
    }
    //private readonly IConfiguration;

    public string GenerateJwtToken(User user)
    {
        var claims = new List<Claim>
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(JwtRegisteredClaimNames.Sub, user.Id),
            new Claim(ClaimTypes.Name, user.PhoneNumber ?? user.Username ?? string.Empty),
            new Claim("isAdmin", user.IsAdmin ? "true" : "false", ClaimValueTypes.Boolean),
        };

        var activeRoleNames = new List<string>();
        if (user.UserRoles != null)
        {
            foreach (var userRole in user.UserRoles)
            {
                if (userRole != null && !userRole.IsDeleted && userRole.Role != null && !userRole.Role.IsDeleted && !string.IsNullOrEmpty(userRole.Role.Name))
                {
                    var roleName = userRole.Role.Name.Trim();
                    activeRoleNames.Add(roleName);
                    claims.Add(new Claim(ClaimTypes.Role, roleName));
                }
            }
        }

        if (user.IsAdmin && !AdminPanelRoles.HasAdminPanelAccess(activeRoleNames))
        {
            claims.Add(new Claim(ClaimTypes.Role, "Admin"));
        }

        foreach (var permission in PermissionCatalog.ResolveEffectivePermissions(user))
        {
            claims.Add(new Claim("permission", permission));
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwtSettings.Key));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _jwtSettings.Issuer,
            audience: _jwtSettings.Audience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(_jwtSettings.ExpirationMinutes),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
