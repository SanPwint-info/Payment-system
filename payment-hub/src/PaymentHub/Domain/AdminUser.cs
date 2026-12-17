namespace PaymentHub.Domain;

public class AdminUser
{
    public int Id { get; set; }
    public string Username { get; set; } = "";       // stored lower-case
    public string PasswordHash { get; set; } = "";   // ASP.NET Core PasswordHasher (PBKDF2), never plain text
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }
}
