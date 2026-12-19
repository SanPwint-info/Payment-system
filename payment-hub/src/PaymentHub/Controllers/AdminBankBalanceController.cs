using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PaymentHub.Data;
using PaymentHub.Services;

namespace PaymentHub.Controllers;

[ApiController]
[Route("api/admin")]
[Authorize(Policy = "AdminOnly")]
public class AdminBankBalanceController(
    HubDbContext db,
    BankBalanceService balances,
    IConfiguration config) : ControllerBase
{
    // GET /api/admin/bank-balances -> live balance of each account in Reporting:BankAccounts
    [HttpGet("bank-balances")]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var bank = await db.BankProviders.AsNoTracking()
            .FirstOrDefaultAsync(b => b.Code == "CBANK" && b.IsActive, ct);

        if (bank is null)
            return NotFound(new { message = "CBANK is not configured." });

        var accounts = config.GetSection("Reporting:BankAccounts").Get<string[]>() ?? [];

        var results = new List<BankBalanceResult>();
        foreach (var account in accounts)
            results.Add(await balances.GetBalanceAsync(bank, account, ct));

        return Ok(results);
    }
}