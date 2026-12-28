namespace Application.DTOs;

public class AuthDto
{

}


public class SignupDto
{
    public string Username { get; set; }
    public string PhoneNumber { get; set; }
    public string Password { get; set; }
    public string? AnonymousId { get; set; }
}

public class LoginDto
{
    public string? PhoneNumber { get; set; }
    public string? Username { get; set; }
    public string? Identifier { get; set; }
    public string Password { get; set; } = string.Empty;
    public string? AnonymousId { get; set; }
}

public class ChangePasswordDto
{
    public string CurrentPassword { get; set; } = string.Empty;
    public string NewPassword { get; set; } = string.Empty;
}