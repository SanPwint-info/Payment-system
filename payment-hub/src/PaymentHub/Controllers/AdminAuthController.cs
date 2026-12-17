using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using PaymentHub.Contracts;
using PaymentHub.Data;
using PaymentHub.Domain;


namespace PaymentHub.Controllers;

[ApiController]
[Route("api/admin")]
public class AdminAuthController(HubDbContext db) : ControllerBase
{
    private static readonly PasswordHasher<AdminUser> Hasher = new();

    // Verified when the username does not exist, so "unknown user" and "wrong password"
    // take about the same time and cannot be told apart.
    private static readonly string DummyHash = Hasher.HashPassword(new AdminUser(), "dummy-password-for-timing");

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]   // 5 attempts per minute per IP (see Program.cs)
    public async Task<IActionResult> Login([FromBody] LoginRequest req)
    {
        var username = req.Username?.Trim().ToLowerInvariant() ?? "";
        var password = req.Password ?? "";

        var user = await db.AdminUsers.FirstOrDefaultAsync(u => u.Username == username && u.IsActive);

        var result = user is null
            ? Hasher.VerifyHashedPassword(new AdminUser(), DummyHash, password)
            : Hasher.VerifyHashedPassword(user, user.PasswordHash, password);

        if (user is null || result == PasswordVerificationResult.Failed)
            return Unauthorized(new { message = "Invalid username or password." });

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = Hasher.HashPassword(user, password);

        user.LastLoginAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Role, "Admin")
        };
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));

        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
        return Ok(new { username = user.Username });
    }

    [HttpPost("logout")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Ok();
    }

    // Used by admin.html to check that the session is still valid.
    [HttpGet("me")]
    [Authorize(Policy = "AdminOnly")]
    public IActionResult Me() => Ok(new { username = User.Identity?.Name });
}
