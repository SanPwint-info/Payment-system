using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PaymentHub.Domain;

namespace PaymentHub.Data;

// Creates the first admin account at startup, so no password hash has to be pasted into SQL.
public static class AdminSeeder
{
    public static async Task SeedAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("AdminSeeder");

        try
        {
            if (await db.AdminUsers.AnyAsync()) return;   // already have an admin

            var username = config["AdminSeed:Username"]?.Trim().ToLowerInvariant();
            var password = config["AdminSeed:Password"];

            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            {
                logger.LogWarning("No admin exists and AdminSeed:Password is not set. " +
                                  "Run: dotnet user-secrets set \"AdminSeed:Password\" \"<strong password>\"");
                return;
            }
            if (password.Length < 8)
            {
                logger.LogWarning("AdminSeed:Password must be at least 8 characters. Admin was NOT created.");
                return;
            }

            var admin = new AdminUser { Username = username, IsActive = true, CreatedAt = DateTime.UtcNow };
            admin.PasswordHash = new PasswordHasher<AdminUser>().HashPassword(admin, password);
            db.AdminUsers.Add(admin);
            await db.SaveChangesAsync();
            logger.LogInformation("Created initial admin user '{User}'", username);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Admin seeding failed. Did you run db/pgadmin-setup.sql in pgAdmin and set ConnectionStrings:HubDb?");
        }
    }
}
