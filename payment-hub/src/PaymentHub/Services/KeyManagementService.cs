using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using PaymentHub.Data;
using PaymentHub.Domain;

namespace PaymentHub.Services;

public record RotationResult(HubApiKey NewKey, string PlainKey, DateTime OldKeyExpiresAt);

// Key lifecycle for both directions:
//   Hub keys  (Bank -> Hub): generate, store hash only, rotate with a grace period, revoke, validate.
//   Bank keys (Hub -> Bank): store encrypted, replace (old one is retired), revoke, decrypt when sending.
// Every change writes a row to key_audit_logs in the same database transaction.
public class KeyManagementService(
    HubDbContext db,
    MasterKeyCipher cipher,
    IConfiguration config,
    ILogger<KeyManagementService> logger)
{
    public const int MaxGraceHours = 168;   // one week

    public static bool IsUsable(HubApiKey key, DateTime nowUtc) =>
        key.Status == KeyStatus.Active && (key.ExpiresAt is null || key.ExpiresAt > nowUtc);

    // =====================================================================
    //  Hub keys (Bank -> Hub)
    // =====================================================================

    // Creates a key. The caller must show PlainKey to the admin ONCE; it is not recoverable afterwards.
    public async Task<(HubApiKey Key, string PlainKey)> IssueHubKeyAsync(
        BankProvider bank, string? label, string actor, string? ip)
    {
        var plain = ApiKeyHasher.GenerateHubKey();
        var key = NewHubKey(bank.Id, label, plain, actor);

        await using var tx = await db.Database.BeginTransactionAsync();
        db.HubApiKeys.Add(key);
        await db.SaveChangesAsync();   // assigns key.Id
        db.KeyAuditLogs.Add(Audit(KeyAuditActions.HubKeyIssued, KeyTypes.Hub, key.Id, bank.Id,
            $"prefix={key.KeyPrefix}; label={label}", actor, ip));
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return (key, plain);
    }

    // Issues a replacement key and lets the old one keep working until the grace period ends,
    // so the bank can switch over without downtime.
    public async Task<RotationResult?> RotateHubKeyAsync(int oldKeyId, int graceHours, string actor, string? ip)
    {
        var old = await db.HubApiKeys.FirstOrDefaultAsync(k => k.Id == oldKeyId);
        var now = DateTime.UtcNow;
        if (old is null || !IsUsable(old, now)) return null;   // only a usable key can be rotated

        graceHours = Math.Clamp(graceHours, 0, MaxGraceHours);
        var graceEnd = now.AddHours(graceHours);

        var plain = ApiKeyHasher.GenerateHubKey();
        var fresh = NewHubKey(old.BankProviderId, old.Label, plain, actor);

        await using var tx = await db.Database.BeginTransactionAsync();
        db.HubApiKeys.Add(fresh);
        await db.SaveChangesAsync();   // assigns fresh.Id

        if (old.ExpiresAt is null || old.ExpiresAt > graceEnd) old.ExpiresAt = graceEnd;
        old.ReplacedByKeyId = fresh.Id;

        db.KeyAuditLogs.Add(Audit(KeyAuditActions.HubKeyIssued, KeyTypes.Hub, fresh.Id, fresh.BankProviderId,
            $"prefix={fresh.KeyPrefix}; created by rotation of key {old.Id}", actor, ip));
        db.KeyAuditLogs.Add(Audit(KeyAuditActions.HubKeyRotated, KeyTypes.Hub, old.Id, old.BankProviderId,
            $"replaced by key {fresh.Id}; old key valid until {old.ExpiresAt:u}", actor, ip));
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return new RotationResult(fresh, plain, old.ExpiresAt!.Value);
    }

    public async Task<bool> RevokeHubKeyAsync(int id, string actor, string? ip)
    {
        var key = await db.HubApiKeys.FirstOrDefaultAsync(k => k.Id == id);
        if (key is null || key.Status == KeyStatus.Revoked) return false;

        key.Status = KeyStatus.Revoked;
        key.RevokedAt = DateTime.UtcNow;
        key.RevokedBy = actor;
        db.KeyAuditLogs.Add(Audit(KeyAuditActions.HubKeyRevoked, KeyTypes.Hub, key.Id, key.BankProviderId,
            $"prefix={key.KeyPrefix}", actor, ip));
        await db.SaveChangesAsync();   // key change + audit row = one transaction
        return true;
    }

    // Used by the webhook: returns the key if it is ACTIVE and not expired, otherwise null.
    public async Task<HubApiKey?> ValidateHubKeyAsync(string plainKey)
    {
        var hash = ApiKeyHasher.Hash(plainKey);
        var now = DateTime.UtcNow;

        var key = await db.HubApiKeys.AsNoTracking().FirstOrDefaultAsync(k =>
            k.KeyHash == hash &&
            k.Status == KeyStatus.Active &&
            (k.ExpiresAt == null || k.ExpiresAt > now));
        if (key is null) return null;

        // Direct UPDATE: does not touch any other entity tracked by this DbContext.
        await db.HubApiKeys.Where(k => k.Id == key.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAt, now));
        return key;
    }

    // =====================================================================
    //  Bank keys (Hub -> Bank)
    // =====================================================================

    // Stores a new bank key (encrypted) and retires the previous active one.
    public async Task<BankApiKey> SetBankKeyAsync(BankProvider bank, string plainKey, string actor, string? ip)
    {
        if (!cipher.IsConfigured)
            throw new InvalidOperationException("Kms:MasterKey is not configured, so keys cannot be encrypted.");

        var now = DateTime.UtcNow;

        await using var tx = await db.Database.BeginTransactionAsync();

        var previous = await db.BankApiKeys
            .Where(k => k.BankProviderId == bank.Id && k.Status == KeyStatus.Active)
            .ToListAsync();
        foreach (var p in previous)
        {
            p.Status = KeyStatus.Retired;
            p.RetiredAt = now;
        }
        // Saved first: the database allows only ONE active key per bank.
        await db.SaveChangesAsync();

        var fresh = new BankApiKey
        {
            BankProviderId = bank.Id,
            KeyCiphertext = cipher.Encrypt(plainKey, CipherContext(bank.Id)),
            KeyHint = "****" + plainKey[^4..],
            Status = KeyStatus.Active,
            CreatedAt = now,
            CreatedBy = actor
        };
        db.BankApiKeys.Add(fresh);
        await db.SaveChangesAsync();   // assigns fresh.Id

        db.KeyAuditLogs.Add(Audit(KeyAuditActions.BankKeySet, KeyTypes.Bank, fresh.Id, bank.Id,
            $"hint={fresh.KeyHint}; previous keys retired: {previous.Count}", actor, ip));
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return fresh;
    }

    public async Task<bool> RevokeBankKeyAsync(int id, string actor, string? ip)
    {
        var key = await db.BankApiKeys.FirstOrDefaultAsync(k => k.Id == id);
        if (key is null || key.Status == KeyStatus.Revoked) return false;

        key.Status = KeyStatus.Revoked;
        key.RetiredAt ??= DateTime.UtcNow;
        db.KeyAuditLogs.Add(Audit(KeyAuditActions.BankKeyRevoked, KeyTypes.Bank, key.Id, key.BankProviderId,
            $"hint={key.KeyHint}", actor, ip));
        await db.SaveChangesAsync();
        return true;
    }

    // Returns the plain X-Bank-Api-Key to send, or null if there is no usable key.
    //  1. an ACTIVE encrypted key from the database wins;
    //  2. only if this bank has NEVER had a managed key, fall back to configuration (user-secrets);
    //  3. if managed keys exist but none is active (all revoked), return null. No silent fallback.
    public async Task<string?> GetBankApiKeyAsync(BankProvider bank)
    {
        var active = await db.BankApiKeys.AsNoTracking()
            .FirstOrDefaultAsync(k => k.BankProviderId == bank.Id && k.Status == KeyStatus.Active);

        if (active is not null)
        {
            try
            {
                var plain = cipher.Decrypt(active.KeyCiphertext, CipherContext(bank.Id));
                var now = DateTime.UtcNow;
                await db.BankApiKeys.Where(k => k.Id == active.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAt, now));
                return plain;
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidOperationException)
            {
                logger.LogError(ex, "Cannot decrypt the bank key for {Bank}. Is Kms:MasterKey the same one used to encrypt it?", bank.Code);
                return null;
            }
        }

        var everManaged = await db.BankApiKeys.AnyAsync(k => k.BankProviderId == bank.Id);
        if (everManaged) return null;

        var fallback = config[bank.OutboundApiKeyConfigName];
        return string.IsNullOrWhiteSpace(fallback) ? null : fallback;
    }

    // =====================================================================
    //  Helpers
    // =====================================================================

    private static string CipherContext(int bankProviderId) => $"bank-api-key:{bankProviderId}";

    private static HubApiKey NewHubKey(int bankProviderId, string? label, string plain, string actor) => new()
    {
        BankProviderId = bankProviderId,
        Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim(),
        KeyPrefix = plain[..10],
        KeyHash = ApiKeyHasher.Hash(plain),
        Status = KeyStatus.Active,
        CreatedAt = DateTime.UtcNow,
        CreatedBy = actor
    };

    private static KeyAuditLog Audit(
        string action, string keyType, int? keyId, int? bankProviderId, string? details, string actor, string? ip) => new()
    {
        OccurredAt = DateTime.UtcNow,
        Actor = actor,
        Action = action,
        KeyType = keyType,
        KeyId = keyId,
        BankProviderId = bankProviderId,
        Details = details,
        IpAddress = ip
    };
}
