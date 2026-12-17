using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PaymentHub.Contracts;
using PaymentHub.Data;
using PaymentHub.Services;

namespace PaymentHub.Controllers;

// Customer-facing API. Customers can create a payment and poll ONE payment by its id.
// Listing transactions is NOT available here; only admins can do that (AdminTransactionsController).
[ApiController]
[Route("api/payments")]
public class PaymentsController(PaymentService payments, HubDbContext db) : ControllerBase
{
    // POST /api/payments   (optional header X-Idempotency-Key so a UI retry is safe)
    [HttpPost]
    public async Task<ActionResult<PaymentResponse>> Create(
        [FromBody] CreatePaymentRequest request,
        [FromHeader(Name = "X-Idempotency-Key")] Guid? idempotencyKey)
    {
        try
        {
            var tx = await payments.CreateAndProcessAsync(request, idempotencyKey ?? Guid.NewGuid());
            return Ok(PaymentResponse.From(tx));
        }
        catch (PaymentValidationException ex)
        {
            return BadRequest(new { error = "VALIDATION_ERROR", message = ex.Message });
        }
    }

    // GET /api/payments/{id}   (the pay page polls this while status is PENDING/UNKNOWN)
    // The id is a random GUID, so it cannot be guessed.
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<PaymentResponse>> Get(Guid id)
    {
        var tx = await db.Transactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id);
        return tx is null ? NotFound() : Ok(PaymentResponse.From(tx));
    }
}
