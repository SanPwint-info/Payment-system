namespace PaymentHub.Domain;

// Maps to table success_transactions: one row per payment the bank APPROVED.
// Written in the same database transaction that flips temp_transactions.status to SUCCESS.
public class SuccessTransaction
{
    public Guid Id { get; set; }
    public Guid TransactionId { get; set; }          // FK -> temp_transactions.id (unique)
    public Guid IdempotencyKey { get; set; }
    public string HubReference { get; set; } = "";
    public int BankProviderId { get; set; }

    public string PayerAccount { get; set; } = "";
    public string PayerName { get; set; } = "";
    public string PayeeAccount { get; set; } = "";
    public string PayeeName { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "";
    public string? Purpose { get; set; }

    public string? BankReference { get; set; }
    public string ResponseCode { get; set; } = "";
    public string? ResponseMessage { get; set; }
    public DateTime? BankProcessedAt { get; set; }

    public DateTime TransactionCreatedAt { get; set; }   // when the payment was created
    public DateTime SuccessAt { get; set; }              // when the status became SUCCESS
    public DateTime RecordedAt { get; set; }             // when this row was written
}
