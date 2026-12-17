using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using PaymentHub.Background;
using PaymentHub.Contracts;
using PaymentHub.Data;
using PaymentHub.Domain;

namespace PaymentHub.Services;

public class PaymentValidationException(string message) : Exception(message);

public class PaymentService(
    HubDbContext db,
    BankClient bank,
    KeyManagementService keys,
    IOptions<ReconcilerOptions> options,
    ILogger<PaymentService> logger)
{
    private readonly ReconcilerOptions _opt = options.Value;

    // ---------- Step 1: create (PENDING) + Step 2: send to bank ----------
    public async Task<PaymentTransaction> CreateAndProcessAsync(CreatePaymentRequest req, Guid idempotencyKey)
    {
        // Hub-level idempotency: a double-click / browser retry returns the same transaction.
        var existing = await FindByKeyAsync(idempotencyKey);
        if (existing is not null) return existing;

        // Core Bank rules: MMK only, whole numbers only
        if (req.Currency != "MMK")
            throw new PaymentValidationException("Core Bank currently accepts MMK only.");
        if (req.Amount != decimal.Truncate(req.Amount))
            throw new PaymentValidationException("MMK amount must be a whole number.");
        if (req.PayerAccount.Trim() == req.PayeeAccount.Trim())
            throw new PaymentValidationException("Payer and payee accounts must be different.");

        var provider = await db.BankProviders.FirstOrDefaultAsync(b => b.Code == req.BankCode && b.IsActive)
            ?? throw new PaymentValidationException($"Unknown or inactive bank '{req.BankCode}'.");

        var now = DateTime.UtcNow;
        var tx = new PaymentTransaction
        {
            Id = Guid.NewGuid(),
            IdempotencyKey = idempotencyKey,
            HubReference = NewHubReference(now),
            BankProviderId = provider.Id,
            BankProvider = provider,
            PayerAccount = req.PayerAccount.Trim(),
            PayerName = req.PayerName.Trim(),
            PayeeAccount = req.PayeeAccount.Trim(),
            PayeeName = req.PayeeName.Trim(),
            Amount = req.Amount,
            Currency = req.Currency,
            Purpose = req.Purpose,
            Status = TransactionStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.Transactions.Add(tx);
        try
        {
            // Saved as PENDING BEFORE calling the bank: if the Hub crashes mid-call,
            // the reconciler still finds this row and verifies it with the bank.
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Two identical requests raced; the other one won. Return its row.
            db.ChangeTracker.Clear();
            return (await FindByKeyAsync(idempotencyKey))!;
        }

        await SendToBankAsync(tx);
        return tx;
    }

    public async Task<PaymentTransaction?> FindByKeyAsync(Guid idempotencyKey) =>
        await db.Transactions.Include(t => t.BankProvider)
            .FirstOrDefaultAsync(t => t.IdempotencyKey == idempotencyKey);

    // Uses the SAME idempotency key on every attempt -> the bank never debits twice.
    public async Task SendToBankAsync(PaymentTransaction tx)
    {
        tx.AttemptCount++;
        tx.LastAttemptAt = tx.UpdatedAt = DateTime.UtcNow;
        if (!await TrySaveAsync(tx)) return; // someone else is already handling it

        var apiKey = await keys.GetBankApiKeyAsync(tx.BankProvider!);
        if (apiKey is null)
        {
            if (tx.AttemptCount == 1)
            {
                // First attempt and nothing was sent: failing is safe.
                MarkFailed(tx, "HKEY", "No usable bank API key. An admin must set one under API Keys.");
            }
            else
            {
                // An earlier attempt may have reached the bank: do NOT fail, keep verifying later.
                tx.Status = TransactionStatus.Unknown;
                tx.ResponseMessage = "No usable bank API key; cannot verify with the bank yet.";
            }
            tx.UpdatedAt = DateTime.UtcNow;
            await TrySaveAsync(tx);
            return;
        }

        var result = await bank.ProcessAsync(tx.BankProvider!, BuildBankRequest(tx), tx.IdempotencyKey, apiKey, CancellationToken.None);

        switch (result.Outcome)
        {
            case BankCallOutcome.Responded:
                ApplyBankResponse(tx, result.Response!);
                break;

            case BankCallOutcome.Unauthorized:
                // 401 happens BEFORE the bank touches any account -> safe to fail.
                MarkFailed(tx, "H401", "Bank rejected Payment Hub credentials (X-Bank-Api-Key).");
                logger.LogError("Bank {Bank} returned 401 for {Ref}. Check BankKeys config.", tx.BankProvider!.Code, tx.HubReference);
                break;

            case BankCallOutcome.Rejected:
            case BankCallOutcome.NotFound:
                MarkFailed(tx, $"H{result.HttpStatus}", result.Error ?? "Bank rejected the request.");
                break;

            case BankCallOutcome.Unknown:
                // NEVER mark FAILED here: the bank may have debited the account.
                tx.Status = TransactionStatus.Unknown;
                tx.ResponseMessage = $"No final answer from bank ({result.Error}). Verifying again shortly.";
                break;
        }

        tx.UpdatedAt = DateTime.UtcNow;
        await TrySaveAsync(tx);
    }

    // ---------- Step 3 (recovery): re-check UNKNOWN / stuck PENDING transactions ----------
    public async Task ReconcileAsync(PaymentTransaction tx, CancellationToken ct)
    {
        if (TransactionStatus.IsFinal(tx.Status)) return;

        var apiKey = await keys.GetBankApiKeyAsync(tx.BankProvider!);
        if (apiKey is null)
        {
            logger.LogWarning("Cannot reconcile {Ref}: no usable bank API key for {Bank}", tx.HubReference, tx.BankProvider!.Code);
            return;
        }

        var result = await bank.GetStatusAsync(tx.BankProvider!, tx.IdempotencyKey, apiKey, ct);

        switch (result.Outcome)
        {
            case BankCallOutcome.Responded:
                ApplyBankResponse(tx, result.Response!);
                tx.UpdatedAt = DateTime.UtcNow;
                await TrySaveAsync(tx);
                logger.LogInformation("Reconciled {Ref} -> {Status}", tx.HubReference, tx.Status);
                break;

            case BankCallOutcome.NotFound:
                // Either the bank never received it, or the bank has no status endpoint yet.
                // Both cases: resending with the SAME key is safe, because the bank replays
                // its first answer for a key it already knows.
                if (tx.AttemptCount < _opt.MaxSendAttempts)
                {
                    logger.LogInformation("No status for {Ref}; resending (attempt {N})", tx.HubReference, tx.AttemptCount + 1);
                    await SendToBankAsync(tx);
                }
                else
                {
                    // Never auto-fail: an earlier attempt may have debited the payer.
                    // Leave it UNKNOWN for manual review.
                    logger.LogError("{Ref} still unresolved after {N} attempts - needs manual review",
                        tx.HubReference, tx.AttemptCount);
                }
                break;

            default:
                // 401 / timeout / 5xx on the check: still unsure -> keep UNKNOWN, try next cycle.
                logger.LogWarning("Status check for {Ref} inconclusive: {Outcome} {Error}",
                    tx.HubReference, result.Outcome, result.Error);
                break;
        }
    }

    // ---------- Shared: map the bank's 0210 message to our status ----------
    public void ApplyBankResponse(PaymentTransaction tx, BankProcessResponse r)
    {
        if (TransactionStatus.IsFinal(tx.Status)) return; // final states never change

        if (r.IdempotencyKey != tx.IdempotencyKey)
        {
            logger.LogError("Bank response key {Got} does not match {Expected}", r.IdempotencyKey, tx.IdempotencyKey);
            tx.Status = TransactionStatus.Unknown;
            return;
        }

        tx.Mti = r.MessageType;
        tx.ResponseCode = r.ResponseCode;
        tx.ResponseMessage = r.ResponseMessage;
        tx.BankReference = r.BankReference;
        tx.BankProcessedAt = r.ProcessedAt?.UtcDateTime;

        if (r.Status == "APPROVED" && r.ResponseCode == "00")
        {
            MarkSuccess(tx);
        }
        else if (r.Status == "DECLINED")
        {
            tx.Status = TransactionStatus.Failed;   // 51, 12, 14 ...
            tx.CompletedAt = DateTime.UtcNow;
        }
        else
        {
            tx.Status = TransactionStatus.Unknown;  // unexpected combination -> verify later
        }
    }

    // Flips the transaction to SUCCESS and copies it into success_transactions.
    // Both rows are saved by the same SaveChanges, i.e. in ONE database transaction.
    private void MarkSuccess(PaymentTransaction tx)
    {
        var now = DateTime.UtcNow;
        tx.Status = TransactionStatus.Success;
        tx.CompletedAt = now;
        tx.UpdatedAt = now;

        db.SuccessTransactions.Add(new SuccessTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = tx.Id,
            IdempotencyKey = tx.IdempotencyKey,
            HubReference = tx.HubReference,
            BankProviderId = tx.BankProviderId,
            PayerAccount = tx.PayerAccount,
            PayerName = tx.PayerName,
            PayeeAccount = tx.PayeeAccount,
            PayeeName = tx.PayeeName,
            Amount = tx.Amount,
            Currency = tx.Currency,
            Purpose = tx.Purpose,
            BankReference = tx.BankReference,
            ResponseCode = tx.ResponseCode ?? "00",
            ResponseMessage = tx.ResponseMessage,
            BankProcessedAt = tx.BankProcessedAt,
            TransactionCreatedAt = tx.CreatedAt,
            SuccessAt = now,
            RecordedAt = now
        });
    }

    private static void MarkFailed(PaymentTransaction tx, string code, string message)
    {
        tx.Status = TransactionStatus.Failed;
        tx.ResponseCode = code;
        tx.ResponseMessage = message;
        tx.CompletedAt = DateTime.UtcNow;
    }

    // Returns false if another worker changed the row first (xmin concurrency check).
    private async Task<bool> TrySaveAsync(PaymentTransaction tx)
    {
        try
        {
            await db.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            logger.LogWarning("Concurrent update on {Ref}; reloading current state.", tx.HubReference);

            // Drop the success row that was queued by this failed attempt, otherwise the next
            // SaveChanges would try to insert it again.
            foreach (var entry in db.ChangeTracker.Entries<SuccessTransaction>()
                         .Where(e => e.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }

            await db.Entry(tx).ReloadAsync();
            return false;
        }
    }

    // Builds the 0200 request in the Core Bank's contract format (see its api-contract.md).
    private static BankProcessRequest BuildBankRequest(PaymentTransaction tx) => new(
        MessageType: "0200",
        HubReference: tx.HubReference,
        Payer: new BankParty(tx.PayerAccount, tx.PayerName),
        Payee: new BankParty(tx.PayeeAccount, tx.PayeeName),
        Amount: new BankAmount(
            tx.Amount.ToString("0", System.Globalization.CultureInfo.InvariantCulture), tx.Currency));

    private static string NewHubReference(DateTime now) =>
        $"PH{now:yyyyMMddHHmmss}{RandomNumberGenerator.GetInt32(0, 1_000_000):D6}";
}
