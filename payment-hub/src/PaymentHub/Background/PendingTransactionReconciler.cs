using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PaymentHub.Data;
using PaymentHub.Domain;
using PaymentHub.Services;

namespace PaymentHub.Background;

public class ReconcilerOptions
{
    public int IntervalSeconds { get; set; } = 30;
    public int StaleAfterSeconds { get; set; } = 120;  // PENDING older than this = stuck (e.g. Hub crashed)
    public int MaxSendAttempts { get; set; } = 3;
    public int BatchSize { get; set; } = 50;
}

// Timeout recovery: periodically asks the bank "what happened to this idempotency key?"
public class PendingTransactionReconciler(
    IServiceScopeFactory scopeFactory,
    IOptions<ReconcilerOptions> options,
    ILogger<PendingTransactionReconciler> logger) : BackgroundService
{
    private readonly ReconcilerOptions _opt = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_opt.IntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Reconciler cycle failed");
            }
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HubDbContext>();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentService>();

        var staleBefore = DateTime.UtcNow.AddSeconds(-_opt.StaleAfterSeconds);

        var candidates = await db.Transactions
            .Include(t => t.BankProvider)
            .Where(t => t.Status == TransactionStatus.Unknown
                     || (t.Status == TransactionStatus.Pending && (t.LastAttemptAt ?? t.CreatedAt) < staleBefore))
            .OrderBy(t => t.CreatedAt)
            .Take(_opt.BatchSize)
            .ToListAsync(ct);

        foreach (var tx in candidates)
        {
            await payments.ReconcileAsync(tx, ct);
        }
    }
}
