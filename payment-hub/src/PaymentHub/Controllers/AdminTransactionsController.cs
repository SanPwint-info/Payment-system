using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PaymentHub.Contracts;
using PaymentHub.Data;
using PaymentHub.Domain;

namespace PaymentHub.Controllers;

// Every endpoint here requires a logged-in admin (cookie). Anonymous callers get 401.
[ApiController]
[Route("api/admin")]
[Authorize(Policy = "AdminOnly")]
public class AdminTransactionsController(HubDbContext db) : ControllerBase
{
    // GET /api/admin/transactions  -> all rows of temp_transactions
    [HttpGet("transactions")]
    public async Task<PagedResult<AdminTransactionDto>> ListAll([FromQuery] AdminTransactionQuery q)
    {
        var page = Math.Max(q.Page, 1);
        var size = Math.Clamp(q.PageSize, 1, 100);

        var query = db.Transactions.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(q.Status))
        {
            var status = q.Status.Trim().ToUpperInvariant();
            query = query.Where(t => t.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var like = $"%{q.Search.Trim()}%";
            query = query.Where(t =>
                EF.Functions.ILike(t.HubReference, like) ||
                EF.Functions.ILike(t.BankReference!, like) ||
                EF.Functions.ILike(t.PayerAccount, like) ||
                EF.Functions.ILike(t.PayeeAccount, like));
        }

        if (q.FromUtc is { } fromValue)
        {
            var fromUtc = fromValue.UtcDateTime;
            query = query.Where(t => t.CreatedAt >= fromUtc);
        }
        if (q.ToUtc is { } toValue)
        {
            var toUtc = toValue.UtcDateTime;
            query = query.Where(t => t.CreatedAt < toUtc);
        }

        var total = await query.CountAsync();

        var items = await query
            .OrderByDescending(t => t.CreatedAt)
            .Skip((page - 1) * size)
            .Take(size)
            .Select(t => new AdminTransactionDto(
                t.Id, t.HubReference, t.BankReference, t.BankProvider!.Code,
                t.PayerAccount, t.PayerName, t.PayeeAccount, t.PayeeName,
                t.Amount, t.Currency, t.Purpose, t.Status, t.ResponseCode, t.ResponseMessage,
                t.AttemptCount, t.CreatedAt, t.UpdatedAt, t.CompletedAt, t.BankProcessedAt))
            .ToListAsync();

        return new PagedResult<AdminTransactionDto>(total, page, size, items);
    }

    // GET /api/admin/success-transactions  -> all rows of success_transactions
    [HttpGet("success-transactions")]
    public async Task<PagedResult<AdminSuccessDto>> ListSuccess([FromQuery] AdminTransactionQuery q)
    {
        var page = Math.Max(q.Page, 1);
        var size = Math.Clamp(q.PageSize, 1, 100);

        var query = db.SuccessTransactions.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var like = $"%{q.Search.Trim()}%";
            query = query.Where(t =>
                EF.Functions.ILike(t.HubReference, like) ||
                EF.Functions.ILike(t.BankReference!, like) ||
                EF.Functions.ILike(t.PayerAccount, like) ||
                EF.Functions.ILike(t.PayeeAccount, like));
        }

        if (q.FromUtc is { } fromValue)
        {
            var fromUtc = fromValue.UtcDateTime;
            query = query.Where(t => t.SuccessAt >= fromUtc);
        }
        if (q.ToUtc is { } toValue)
        {
            var toUtc = toValue.UtcDateTime;
            query = query.Where(t => t.SuccessAt < toUtc);
        }

        var total = await query.CountAsync();

        var items = await query
            .OrderByDescending(t => t.SuccessAt)
            .Skip((page - 1) * size)
            .Take(size)
            .Select(t => new AdminSuccessDto(
                t.Id, t.TransactionId, t.HubReference, t.BankReference,
                t.PayerAccount, t.PayerName, t.PayeeAccount, t.PayeeName,
                t.Amount, t.Currency, t.ResponseCode,
                t.TransactionCreatedAt, t.SuccessAt, t.BankProcessedAt))
            .ToListAsync();

        return new PagedResult<AdminSuccessDto>(total, page, size, items);
    }

    // GET /api/admin/summary  -> counters for the dashboard cards
    [HttpGet("summary")]
    public async Task<AdminSummaryDto> Summary()
    {
        var counts = await db.Transactions.AsNoTracking()
            .GroupBy(t => t.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync();

        int CountOf(string status) => counts.Where(c => c.Status == status).Select(c => c.Count).FirstOrDefault();

        var successRows = await db.SuccessTransactions.CountAsync();
        var successAmount = await db.SuccessTransactions.SumAsync(s => s.Amount);

        return new AdminSummaryDto(
            counts.Sum(c => c.Count),
            CountOf(TransactionStatus.Pending),
            CountOf(TransactionStatus.Unknown),
            CountOf(TransactionStatus.Success),
            CountOf(TransactionStatus.Failed),
            successRows,
            successAmount);
    }
}
