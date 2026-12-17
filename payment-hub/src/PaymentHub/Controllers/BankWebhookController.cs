using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PaymentHub.Contracts;
using PaymentHub.Data;
using PaymentHub.Services;

namespace PaymentHub.Controllers;

// Optional async callback: the bank POSTs its 0210 result here with X-Hub-Api-Key.
// The key must be an ACTIVE, non-expired key issued under Admin > API Keys > Hub keys.
[ApiController]
[Route("api/v1/webhooks/bank")]
public class BankWebhookController(
    HubDbContext db,
    PaymentService payments,
    KeyManagementService keys,
    ILogger<BankWebhookController> logger) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Receive(
        [FromBody] BankProcessResponse body,
        [FromHeader(Name = "X-Hub-Api-Key")] string? hubApiKey)
    {
        if (string.IsNullOrWhiteSpace(hubApiKey))
            return Unauthorized(new BankErrorResponse("ERROR", "UNAUTHORIZED", "Missing X-Hub-Api-Key"));

        var key = await keys.ValidateHubKeyAsync(hubApiKey);
        var tx = key is null ? null : await payments.FindByKeyAsync(body.IdempotencyKey);

        // The key must belong to the same bank as the transaction. One 401 for every failure
        // (bad key, expired key, unknown transaction, other bank's key) so callers cannot probe.
        if (key is null || tx is null || tx.BankProviderId != key.BankProviderId)
        {
            logger.LogWarning("Rejected webhook for transaction key {Key}", body.IdempotencyKey);
            return Unauthorized(new BankErrorResponse("ERROR", "UNAUTHORIZED", "Invalid X-Hub-Api-Key"));
        }

        payments.ApplyBankResponse(tx, body);   // no-op if already final (idempotent)
        tx.UpdatedAt = DateTime.UtcNow;
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { /* another worker already finalized it */ }

        return Ok(new { received = true, hubReference = tx.HubReference, status = tx.Status });
    }
}
