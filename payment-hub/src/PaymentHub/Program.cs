using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using PaymentHub.Background;
using PaymentHub.Data;
using PaymentHub.Services;

var builder = WebApplication.CreateBuilder(args);

// ---- Database (local PostgreSQL, tables created in pgAdmin) ----
builder.Services.AddDbContext<HubDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("HubDb"))
           .UseSnakeCaseNamingConvention());

// ---- Bank client: timeout is controlled per bank (bank_providers.timeout_seconds) ----
builder.Services.AddHttpClient<BankClient>(c => c.Timeout = Timeout.InfiniteTimeSpan);

builder.Services.AddScoped<PaymentService>();
builder.Services.AddSingleton<MasterKeyCipher>();        // AES-GCM, master key from configuration
builder.Services.AddScoped<KeyManagementService>();      // key issue / rotate / revoke / audit
builder.Services.AddScoped<BankBalanceService>();
builder.Services.Configure<ReconcilerOptions>(builder.Configuration.GetSection("Reconciler"));
builder.Services.AddHostedService<PendingTransactionReconciler>();

// ---- Admin authentication: cookie session ----
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "PaymentHub.Admin";
        o.Cookie.HttpOnly = true;                              // not readable by JavaScript
        o.Cookie.SameSite = SameSiteMode.Strict;               // not sent on cross-site requests (CSRF)
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromMinutes(30);
        o.SlidingExpiration = true;

        // This is a JSON API: answer 401/403 instead of redirecting to a login page.
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
    });

builder.Services.AddAuthorization(o =>
    o.AddPolicy("AdminOnly", p => p.RequireRole("Admin")));

// ---- Brute-force protection for the login endpoint: 5 attempts / minute / IP ----
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
});

builder.Services.AddControllers();

var app = builder.Build();

app.UseDefaultFiles();   // serves wwwroot/index.html at "/"
app.UseStaticFiles();

// Result pages on clean URLs (the same files are also reachable as /success.html and /failed.html).
//   /payment/success?id=<payment id>      /payment/failed?id=<payment id>
//   /payment/success  and  /payment/failed  (no id) show a preview with sample data.
app.MapGet("/payment/success", (IWebHostEnvironment env) =>
    Results.File(env.WebRootFileProvider.GetFileInfo("success.html").CreateReadStream(), "text/html; charset=utf-8"));
app.MapGet("/payment/failed", (IWebHostEnvironment env) =>
    Results.File(env.WebRootFileProvider.GetFileInfo("failed.html").CreateReadStream(), "text/html; charset=utf-8"));

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

_ = app.Services.GetRequiredService<MasterKeyCipher>();   // logs a warning at startup if the master key is missing

await AdminSeeder.SeedAsync(app.Services);   // creates the first admin if none exists

app.Run();
