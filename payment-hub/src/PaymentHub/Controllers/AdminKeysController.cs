using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PaymentHub.Contracts;
using PaymentHub.Data;
using PaymentHub.Domain;
using PaymentHub.Services;

namespace PaymentHub.Controllers;

// Key management API. Admin only. No endpoint ever returns a stored key:
// plain Hub keys are returned once at creation, bank keys never leave the server.
[ApiController]
[Route("api/admin/keys")]
[Authorize(Policy = "AdminOnly")]
public class AdminKeysController(HubDbContext db, KeyManagementService keys, MasterKeyCipher cipher) : ControllerBase
{
    private string Actor => User.Identity?.Name ?? "unknown";
    private string? Ip => HttpContext.Connection.RemoteIpAddress?.ToString();

    // GET /api/admin/keys/status  -> is the master key set, and which banks exist
    [HttpGet("status")]
    public async Task<KeyStatusDto> Status()
    {
        var banks = await db.BankProviders.AsNoTracking()
            .Where(b => b.IsActive).OrderBy(b => b.Code)
            .Select(b => new BankOptionDto(b.Code, b.Name))
            .ToListAsync();
        return new KeyStatusDto(cipher.IsConfigured, banks);
    }

    // ---------------- Hub keys (Bank -> Hub) ----------------

    [HttpGet("hub")]
    public async Task<IEnumerable<HubKeyDto>> ListHubKeys()
    {
        var rows = await db.HubApiKeys.AsNoTracking()
            .OrderByDescending(k => k.CreatedAt)
            .Select(k => new
            {
                k.Id, BankCode = k.BankProvider!.Code, k.Label, k.KeyPrefix, k.Status,
                k.CreatedAt, k.CreatedBy, k.ExpiresAt, k.RevokedAt, k.LastUsedAt
            })
            .ToListAsync();

        var now = DateTime.UtcNow;
        return rows.Select(r => new HubKeyDto(
            r.Id, r.BankCode, r.Label, r.KeyPrefix,
            r.Status == KeyStatus.Revoked ? "REVOKED"
                : r.ExpiresAt is null ? "ACTIVE"
                : r.ExpiresAt > now ? "EXPIRING"
                : "EXPIRED",
            r.CreatedAt, r.CreatedBy, r.ExpiresAt, r.RevokedAt, r.LastUsedAt));
    }

    [HttpPost("hub")]
    public async Task<IActionResult> IssueHubKey([FromBody] IssueHubKeyRequest req)
    {
        var bank = await FindBankAsync(req.BankCode);
        if (bank is null) return NotFound(new { message = "Unknown bank code." });

        var label = req.Label?.Trim();
        if (label is { Length: > 100 }) return BadRequest(new { message = "Label is too long (max 100)." });

        var (key, plain) = await keys.IssueHubKeyAsync(bank, label, Actor, Ip);
        return Ok(new IssuedKeyResponse(key.Id, bank.Code, key.KeyPrefix, plain, null));
    }

    [HttpPost("hub/{id:int}/rotate")]
    public async Task<IActionResult> RotateHubKey(int id, [FromBody] RotateHubKeyRequest? req)
    {
        var result = await keys.RotateHubKeyAsync(id, req?.GraceHours ?? 24, Actor, Ip);
        if (result is null) return NotFound(new { message = "Key not found, revoked or already expired." });

        var bankCode = await db.BankProviders.Where(b => b.Id == result.NewKey.BankProviderId)
            .Select(b => b.Code).FirstAsync();
        return Ok(new IssuedKeyResponse(result.NewKey.Id, bankCode, result.NewKey.KeyPrefix,
            result.PlainKey, result.OldKeyExpiresAt));
    }

    [HttpPost("hub/{id:int}/revoke")]
    public async Task<IActionResult> RevokeHubKey(int id) =>
        await keys.RevokeHubKeyAsync(id, Actor, Ip) ? (IActionResult)Ok() : NotFound(new { message = "Key not found or already revoked." });

    // ---------------- Bank keys (Hub -> Bank) ----------------

    [HttpGet("bank")]
    public async Task<IEnumerable<BankKeyDto>> ListBankKeys() =>
        await db.BankApiKeys.AsNoTracking()
            .OrderByDescending(k => k.CreatedAt)
            .Select(k => new BankKeyDto(
                k.Id, k.BankProvider!.Code, k.KeyHint, k.Status,
                k.CreatedAt, k.CreatedBy, k.RetiredAt, k.LastUsedAt))
            .ToListAsync();

    [HttpPost("bank")]
    public async Task<IActionResult> SetBankKey([FromBody] SetBankKeyRequest req)
    {
        var bank = await FindBankAsync(req.BankCode);
        if (bank is null) return NotFound(new { message = "Unknown bank code." });

        if (!cipher.IsConfigured)
            return BadRequest(new { message = "Kms:MasterKey is not configured on the server, so the key cannot be encrypted." });

        var apiKey = req.ApiKey?.Trim() ?? "";
        // The key goes into an HTTP header, so only visible ASCII is accepted.
        if (apiKey.Length < 8 || apiKey.Length > 256 || !apiKey.All(c => c > 32 && c < 127))
            return BadRequest(new { message = "API key must be 8-256 visible ASCII characters without spaces." });

        var saved = await keys.SetBankKeyAsync(bank, apiKey, Actor, Ip);
        return Ok(new { id = saved.Id, hint = saved.KeyHint });
    }

    [HttpPost("bank/{id:int}/revoke")]
    public async Task<IActionResult> RevokeBankKey(int id) =>
        await keys.RevokeBankKeyAsync(id, Actor, Ip) ? (IActionResult)Ok() : NotFound(new { message = "Key not found or already revoked." });

    // ---------------- Audit log ----------------

    [HttpGet("audit")]
    public async Task<PagedResult<KeyAuditDto>> Audit([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var total = await db.KeyAuditLogs.CountAsync();
        var items = await db.KeyAuditLogs.AsNoTracking()
            .OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(a => new KeyAuditDto(
                a.Id, a.OccurredAt, a.Actor, a.Action, a.KeyType, a.KeyId,
                a.BankProvider != null ? a.BankProvider.Code : null, a.Details, a.IpAddress))
            .ToListAsync();

        return new PagedResult<KeyAuditDto>(total, page, pageSize, items);
    }

    private Task<BankProvider?> FindBankAsync(string? code) =>
        db.BankProviders.FirstOrDefaultAsync(b => b.Code == (code ?? "") && b.IsActive);
}
