namespace PaymentHub.Domain;

// Maps to table temp_transactions: EVERY payment the Hub handles, whatever its status.
public class PaymentTransaction
{
    public Guid Id { get; set; }
    public Guid IdempotencyKey { get; set; }
    public string HubReference { get; set; } = "";

    public int BankProviderId { get; set; }
    public BankProvider? BankProvider { get; set; }

    public string PayerAccount { get; set; } = "";
    public string PayerName { get; set; } = "";
    public string PayeeAccount { get; set; } = "";
    public string PayeeName { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "";
    public string? Purpose { get; set; }

    public string Status { get; set; } = TransactionStatus.Pending;
    public string? Mti { get; set; }                 // bank messageType, e.g. "0210"
    public string? ResponseCode { get; set; }
    public string? ResponseMessage { get; set; }
    public string? BankReference { get; set; }
    public DateTime? BankProcessedAt { get; set; }   // processedAt reported by the bank

    public int AttemptCount { get; set; }
    public DateTime? LastAttemptAt { get; set; }
    public DateTime CreatedAt { get; set; }          // when the transaction was created
    public DateTime UpdatedAt { get; set; }          // last change of any kind
    public DateTime? CompletedAt { get; set; }       // when it became SUCCESS or FAILED

    // Mapped to PostgreSQL's xmin system column: optimistic concurrency, so the API request
    // and the background reconciler can never overwrite each other's update.
    public uint Version { get; set; }
}
